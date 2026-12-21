using System;
using System.IO;
using System.Linq;
using TinyBCSharp;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;

namespace OpenLock;

/// <summary>
/// Recolors a hero texture to one color while keeping its light and dark detail: each pixel becomes the
/// chosen color at the brightness the original pixel had (darkest parts at <see cref="Floor"/>, the
/// brightest at the full color). The result is a smaller copy (at most 512 px) in the game's own format.
/// </summary>
public static class Recolor
{
	public const int MaxSize = 512;

	/// <summary>How bright the darkest parts stay, as a share of the chosen color. The preview uses the same number.</summary>
	public const double Floor = 0.5;

	/// <summary>The roughness every recolored hero gets (0 shiny, 255 matte): what the game itself uses for most of its matte parts.</summary>
	public const byte MatteLevel = 240;

	private static readonly int[] Weights4 = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

	private static readonly int[] Weights2 = [0, 21, 43, 64];

	private static readonly BlockDecoder Bc7 = BlockDecoder.Create(BlockFormat.BC7);

	/// <summary>
	/// The recolored vtex_c, or null when this texture isn't one OpenLock can recolor this way (not BC7,
	/// or no stored size at or under 512 px); the caller then uses a solid color for it.
	/// </summary>
	public static byte[]? Texture(byte[] vtexC, string name, Formats.Rgba color)
	{
		double scale = 0;
		return Rebuild(vtexC, name, rgba =>
		{
			scale = BrightScale(rgba);
			Apply(rgba, color, scale);
			return true;
		}, fallback => RecolorBc3(fallback, color, scale), Bc7Block);
	}

	/// <summary>
	/// A copy of a normal + roughness texture (red and green hold the surface direction, blue the roughness) with the
	/// same matte roughness everywhere, so shiny prints such as Calico's dress don't show through the hero color. Folds
	/// and creases stay. Null when the file is already matte or stored in a way OpenLock doesn't know: keep the game's file.
	/// </summary>
	public static byte[]? Matte(byte[] vtexC, string name)
	{
		static bool Flatten(byte[] rgba)
		{
			int shiny = 0;
			for (int i = 2; i < rgba.Length; i += 4)
			{
				shiny += rgba[i] < MatteLevel - 15 ? 1 : 0;
				rgba[i] = MatteLevel;
			}
			return shiny > rgba.Length / 4 / 100;
		}
		return Rebuild(vtexC, name, Flatten, MatteBc3, SurfaceBlock) ?? MattePlaceholder(vtexC, name, Flatten);
	}

	/// <summary>The game stores a part with one roughness all over as a single 4x4 block; that block is replaced in place.</summary>
	private static byte[]? MattePlaceholder(byte[] vtexC, string name, Func<byte[], bool> flatten)
	{
		using Resource resource = Formats.Load(vtexC, name);
		if (resource.DataBlock is not Texture texture || texture.Format != VTexFormat.BC7 || texture.Width != 4 || texture.Height != 4
			|| vtexC.Length - (int)resource.FileSize != 16 || !texture.ExtraData.TryGetValue(VTexExtraData.FALLBACK_BITS, out byte[]? fallback) || fallback.Length % 16 != 0)
		{
			return null;
		}
		byte[] rgba = new byte[64];
		Bc7.Decode(vtexC.AsSpan(vtexC.Length - 16), 4, 4, rgba);
		int data = (int)texture.Offset;
		int fallbackAt = vtexC.AsSpan(data, vtexC.Length - 16 - data).IndexOf(fallback);
		if (!flatten(rgba) || fallbackAt < 0)
		{
			return null;
		}
		byte[] output = (byte[])vtexC.Clone();
		SurfaceBlock(rgba, output.AsSpan(output.Length - 16));
		MatteBc3(fallback);
		fallback.CopyTo(output, data + fallbackAt);
		return output;
	}

	private delegate void BlockEncoder(ReadOnlySpan<byte> px, Span<byte> dest);

	/// <summary>
	/// A smaller copy (at most <see cref="MaxSize"/>) of a BC7 texture with <paramref name="edit"/> applied to its pixels, or
	/// null when the file isn't stored in a way this code knows or the edit says there is nothing to change.
	/// </summary>
	private static byte[]? Rebuild(byte[] vtexC, string name, Func<byte[], bool> edit, Action<byte[]> editFallback, BlockEncoder encoder)
	{
		using Resource resource = Formats.Load(vtexC, name);
		if (resource.DataBlock is not Texture texture || Top(texture, resource, vtexC) is not (int top, byte[] rgba)
			|| !texture.ExtraData.TryGetValue(VTexExtraData.FALLBACK_BITS, out byte[]? fallback) || fallback.Length % 16 != 0)
		{
			return null;
		}
		int header = (int)resource.FileSize;
		int width = Math.Max(1, texture.Width >> top);
		int height = Math.Max(1, texture.Height >> top);
		int mips = texture.NumMipLevels - top;
		if (!edit(rgba))
		{
			return null;
		}
		double[] linear = new double[3];
		for (int i = 0; i < rgba.Length; i += 4)
		{
			for (int c = 0; c < 3; c++)
			{
				linear[c] += SrgbToLinear(rgba[i + c]) / (width * height);
			}
		}
		// The smaller sizes are halved from the edited image, so they match it exactly.
		byte[][] levels = new byte[mips][];
		int w = width;
		int h = height;
		for (int m = 0; m < mips; m++)
		{
			if (m > 0)
			{
				(rgba, w, h) = Half(rgba, w, h);
			}
			levels[m] = EncodeBc7(rgba, w, h, encoder);
		}

		byte[] output = new byte[header + levels.Sum(l => l.Length)];
		vtexC.AsSpan(0, header).CopyTo(output);
		// Texture header fields (VTEX data block): reflectivity at +4, width +20, height +22, mips +27.
		int data = (int)texture.Offset;
		for (int c = 0; c < 3; c++)
		{
			BitConverter.TryWriteBytes(output.AsSpan(data + 4 + 4 * c), (float)linear[c]);
		}
		BitConverter.TryWriteBytes(output.AsSpan(data + 20), (ushort)width);
		BitConverter.TryWriteBytes(output.AsSpan(data + 22), (ushort)height);
		output[data + 27] = (byte)mips;
		int fallbackAt = output.AsSpan(data, header - data).IndexOf(fallback);
		if (fallbackAt < 0)
		{
			return null;
		}
		editFallback(fallback);
		fallback.CopyTo(output, data + fallbackAt);
		int at = header;
		for (int m = mips - 1; m >= 0; m--)
		{
			levels[m].CopyTo(output, at);
			at += levels[m].Length;
		}
		return output;
	}

	/// <summary>The brightness scale <see cref="Texture"/> uses for this texture (the preview needs it), or null when it gets a solid color.</summary>
	public static double? BrightScaleOf(byte[] vtexC, string name)
	{
		using Resource resource = Formats.Load(vtexC, name);
		return resource.DataBlock is Texture texture && Top(texture, resource, vtexC) is (_, byte[] rgba) ? BrightScale(rgba) : null;
	}

	/// <summary>
	/// The first stored size at or under <see cref="MaxSize"/>, decoded to RGBA straight from the file's
	/// BC7 blocks, or null if this texture can't be recolored this way (other format, compressed sizes,
	/// or a one-color placeholder that says 4x4 but shows 1x1).
	/// </summary>
	private static (int Top, byte[] Rgba)? Top(Texture texture, Resource resource, byte[] vtexC)
	{
		if (texture.Format != VTexFormat.BC7 || texture.Depth > 1 || texture.Flags != 0 || texture.Width < 8 || texture.Height < 8
			|| texture.ActualWidth != texture.Width || texture.ActualHeight != texture.Height)
		{
			return null;
		}
		int top = 0;
		while (top < texture.NumMipLevels && ((texture.Width >> top) > MaxSize || (texture.Height >> top) > MaxSize))
		{
			top++;
		}
		if (top >= texture.NumMipLevels)
		{
			return null;
		}
		// Sizes are stored smallest first, uncompressed; anything else isn't the layout this code knows.
		int header = (int)resource.FileSize;
		int total = 0;
		int before = 0;
		for (int m = texture.NumMipLevels - 1; m >= 0; m--)
		{
			int size = Bc7Size(texture.Width >> m, texture.Height >> m);
			if (m > top)
			{
				before += size;
			}
			total += size;
		}
		int width = texture.Width >> top;
		int height = texture.Height >> top;
		if (vtexC.Length - header != total || width % 4 != 0 || height % 4 != 0)
		{
			return null;
		}
		byte[] rgba = new byte[width * height * 4];
		Bc7.Decode(vtexC.AsSpan(header + before, Bc7Size(width, height)), width, height, rgba);
		return (top, rgba);
	}

	private static int Bc7Size(int width, int height)
	{
		return (Math.Max(1, width) + 3) / 4 * ((Math.Max(1, height) + 3) / 4) * 16;
	}

	/// <summary>The image at half size (2x2 average), for the next smaller stored size.</summary>
	private static (byte[] Rgba, int Width, int Height) Half(byte[] rgba, int width, int height)
	{
		int w = Math.Max(1, width / 2);
		int h = Math.Max(1, height / 2);
		byte[] output = new byte[w * h * 4];
		for (int y = 0; y < h; y++)
		{
			for (int x = 0; x < w; x++)
			{
				for (int c = 0; c < 4; c++)
				{
					int sum = 0;
					for (int dy = 0; dy < 2; dy++)
					{
						for (int dx = 0; dx < 2; dx++)
						{
							int sx = Math.Min(x * 2 + dx, width - 1);
							int sy = Math.Min(y * 2 + dy, height - 1);
							sum += rgba[(sy * width + sx) * 4 + c];
						}
					}
					output[(y * w + x) * 4 + c] = (byte)((sum + 2) / 4);
				}
			}
		}
		return (output, w, h);
	}

	/// <summary>1 / the brightness most of the texture stays under (95th percentile), so its bright parts reach the full color.</summary>
	private static double BrightScale(byte[] rgba)
	{
		int[] histogram = new int[256];
		for (int i = 0; i < rgba.Length; i += 4)
		{
			histogram[Luma(rgba[i], rgba[i + 1], rgba[i + 2])]++;
		}
		int want = (int)(rgba.Length / 4 * 0.95);
		int seen = 0;
		int level = 255;
		for (int v = 0; v < 256; v++)
		{
			seen += histogram[v];
			if (seen >= want)
			{
				level = v;
				break;
			}
		}
		return 255.0 / Math.Max(level, 12);
	}

	private static int Luma(byte r, byte g, byte b)
	{
		return (int)Math.Round(0.2126 * r + 0.7152 * g + 0.0722 * b);
	}

	/// <summary>The chosen color at the pixel's brightness; alpha is kept.</summary>
	private static void Apply(byte[] rgba, Formats.Rgba color, double scale)
	{
		for (int i = 0; i < rgba.Length; i += 4)
		{
			double f = Shade(Luma(rgba[i], rgba[i + 1], rgba[i + 2]), scale);
			rgba[i] = (byte)Math.Round(color.R * f);
			rgba[i + 1] = (byte)Math.Round(color.G * f);
			rgba[i + 2] = (byte)Math.Round(color.B * f);
		}
	}

	private static double Shade(int luma, double scale)
	{
		return Floor + (1 - Floor) * Math.Min(1.0, luma * scale / 255.0);
	}

	private static double SrgbToLinear(byte v)
	{
		double x = v / 255.0;
		return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
	}

	// ------------------------------------------------------------------ BC7 (block compression the game uses)

	private static byte[] EncodeBc7(byte[] rgba, int width, int height, BlockEncoder encoder)
	{
		int bw = (width + 3) / 4;
		int bh = (height + 3) / 4;
		byte[] output = new byte[bw * bh * 16];
		byte[] block = new byte[64];
		for (int by = 0; by < bh; by++)
		{
			for (int bx = 0; bx < bw; bx++)
			{
				for (int i = 0; i < 16; i++)
				{
					int x = Math.Min(bx * 4 + i % 4, width - 1);
					int y = Math.Min(by * 4 + i / 4, height - 1);
					Array.Copy(rgba, (y * width + x) * 4, block, i * 4, 4);
				}
				encoder(block, output.AsSpan((by * bw + bx) * 16, 16));
			}
		}
		return output;
	}

	/// <summary>
	/// One 4x4 block as BC7: mode 6 (16 shades) when the block's alpha is even, else mode 5 (separate
	/// alpha). Both draw the colors on a line between two end colors, which fits a single-hue image well.
	/// </summary>
	public static void Bc7Block(ReadOnlySpan<byte> px, Span<byte> dest)
	{
		bool evenAlpha = true;
		for (int i = 1; i < 16; i++)
		{
			evenAlpha &= px[i * 4 + 3] == px[3];
		}
		Encode(px, dest, evenAlpha, 0);
	}

	/// <summary>
	/// One 4x4 block of a surface texture. Its red and green change independently, which one line of colors fits badly,
	/// so this also tries mode 5 with red in the separately stored channel and keeps whichever is closer.
	/// </summary>
	private static void SurfaceBlock(ReadOnlySpan<byte> px, Span<byte> dest)
	{
		Span<byte> swapped = stackalloc byte[64];
		for (int i = 0; i < 64; i += 4)
		{
			(swapped[i], swapped[i + 1], swapped[i + 2], swapped[i + 3]) = (px[i + 3], px[i + 1], px[i + 2], px[i]);
		}
		Span<byte> other = stackalloc byte[16];
		Encode(px, dest, line: true, 0);
		Encode(swapped, other, line: false, 1);
		if (Error(px, other) < Error(px, dest))
		{
			other.CopyTo(dest);
		}
	}

	private static int Error(ReadOnlySpan<byte> px, ReadOnlySpan<byte> block)
	{
		Span<byte> decoded = stackalloc byte[64];
		Bc7.Decode(block, 4, 4, decoded);
		int error = 0;
		for (int i = 0; i < 64; i++)
		{
			error += (px[i] - decoded[i]) * (px[i] - decoded[i]);
		}
		return error;
	}

	/// <summary>Writes mode 6 (<paramref name="line"/>) or mode 5; rotation 1 tells the game red and alpha are swapped.</summary>
	private static void Encode(ReadOnlySpan<byte> px, Span<byte> dest, bool line, int rotation)
	{
		(int lo, int hi) = Extremes(px);
		Bits bits = default;
		if (line)
		{
			int[] e0 = new int[4];
			int[] e1 = new int[4];
			int[] q0 = new int[4];
			int[] q1 = new int[4];
			int p0 = PBit(px.Slice(lo * 4, 4), q0, e0);
			int p1 = PBit(px.Slice(hi * 4, 4), q1, e1);
			int[] idx = Indices(px, e0, e1, 4, Weights4);
			if (idx[0] >= 8)
			{
				(q0, q1) = (q1, q0);
				(p0, p1) = (p1, p0);
				for (int i = 0; i < 16; i++)
				{
					idx[i] = 15 - idx[i];
				}
			}
			bits.Put(64, 7);
			for (int c = 0; c < 4; c++)
			{
				bits.Put(q0[c], 7);
				bits.Put(q1[c], 7);
			}
			bits.Put(p0, 1);
			bits.Put(p1, 1);
			for (int i = 0; i < 16; i++)
			{
				bits.Put(idx[i], i == 0 ? 3 : 4);
			}
		}
		else
		{
			int[] q0 = new int[3];
			int[] q1 = new int[3];
			int[] e0 = new int[4];
			int[] e1 = new int[4];
			for (int c = 0; c < 3; c++)
			{
				q0[c] = (int)Math.Round(px[lo * 4 + c] * 127 / 255.0);
				q1[c] = (int)Math.Round(px[hi * 4 + c] * 127 / 255.0);
				e0[c] = (q0[c] << 1) | (q0[c] >> 6);
				e1[c] = (q1[c] << 1) | (q1[c] >> 6);
			}
			int a0 = 255;
			int a1 = 0;
			for (int i = 0; i < 16; i++)
			{
				a0 = Math.Min(a0, px[i * 4 + 3]);
				a1 = Math.Max(a1, px[i * 4 + 3]);
			}
			int[] cIdx = Indices(px, e0, e1, 3, Weights2);
			int[] aIdx = new int[16];
			for (int i = 0; i < 16; i++)
			{
				aIdx[i] = Nearest((px[i * 4 + 3] - a0) * 64.0 / Math.Max(1, a1 - a0), Weights2);
			}
			if (cIdx[0] >= 2)
			{
				(q0, q1) = (q1, q0);
				for (int i = 0; i < 16; i++)
				{
					cIdx[i] = 3 - cIdx[i];
				}
			}
			if (aIdx[0] >= 2)
			{
				(a0, a1) = (a1, a0);
				for (int i = 0; i < 16; i++)
				{
					aIdx[i] = 3 - aIdx[i];
				}
			}
			bits.Put(32, 6);
			bits.Put(rotation, 2);
			for (int c = 0; c < 3; c++)
			{
				bits.Put(q0[c], 7);
				bits.Put(q1[c], 7);
			}
			bits.Put(a0, 8);
			bits.Put(a1, 8);
			for (int i = 0; i < 16; i++)
			{
				bits.Put(cIdx[i], i == 0 ? 1 : 2);
			}
			for (int i = 0; i < 16; i++)
			{
				bits.Put(aIdx[i], i == 0 ? 1 : 2);
			}
		}
		bits.CopyTo(dest);
	}

	/// <summary>The darkest and brightest pixel along the block's main color direction.</summary>
	private static (int Lo, int Hi) Extremes(ReadOnlySpan<byte> px)
	{
		int[] min = [255, 255, 255];
		int[] max = [0, 0, 0];
		for (int i = 0; i < 16; i++)
		{
			for (int c = 0; c < 3; c++)
			{
				min[c] = Math.Min(min[c], px[i * 4 + c]);
				max[c] = Math.Max(max[c], px[i * 4 + c]);
			}
		}
		int lo = 0;
		int hi = 0;
		double loDot = double.MaxValue;
		double hiDot = double.MinValue;
		for (int i = 0; i < 16; i++)
		{
			double dot = 0;
			for (int c = 0; c < 3; c++)
			{
				dot += px[i * 4 + c] * (max[c] - min[c] + 1e-3);
			}
			if (dot < loDot)
			{
				loDot = dot;
				lo = i;
			}
			if (dot > hiDot)
			{
				hiDot = dot;
				hi = i;
			}
		}
		return (lo, hi);
	}

	/// <summary>Mode 6 end color: 7 bits per channel plus one shared low bit, picked for the smallest error.</summary>
	private static int PBit(ReadOnlySpan<byte> color, int[] q, int[] e)
	{
		int best = 0;
		int bestError = int.MaxValue;
		for (int p = 0; p < 2; p++)
		{
			int error = 0;
			for (int c = 0; c < 4; c++)
			{
				int v = Math.Clamp((int)Math.Round((color[c] - p) / 2.0), 0, 127);
				error += Math.Abs(((v << 1) | p) - color[c]);
			}
			if (error < bestError)
			{
				bestError = error;
				best = p;
			}
		}
		for (int c = 0; c < 4; c++)
		{
			q[c] = Math.Clamp((int)Math.Round((color[c] - best) / 2.0), 0, 127);
			e[c] = (q[c] << 1) | best;
		}
		return best;
	}

	private static int[] Indices(ReadOnlySpan<byte> px, int[] e0, int[] e1, int channels, int[] weights)
	{
		double length = 0;
		for (int c = 0; c < channels; c++)
		{
			length += (e1[c] - e0[c]) * (double)(e1[c] - e0[c]);
		}
		int[] idx = new int[16];
		if (length == 0)
		{
			return idx;
		}
		for (int i = 0; i < 16; i++)
		{
			double t = 0;
			for (int c = 0; c < channels; c++)
			{
				t += (px[i * 4 + c] - e0[c]) * (double)(e1[c] - e0[c]);
			}
			idx[i] = Nearest(t / length * 64, weights);
		}
		return idx;
	}

	private static int Nearest(double w, int[] weights)
	{
		int best = 0;
		for (int i = 1; i < weights.Length; i++)
		{
			if (Math.Abs(weights[i] - w) < Math.Abs(weights[best] - w))
			{
				best = i;
			}
		}
		return best;
	}

	private struct Bits
	{
		private UInt128 value;

		private int position;

		public void Put(int v, int count)
		{
			value |= (UInt128)(uint)v << position;
			position += count;
		}

		public readonly void CopyTo(Span<byte> dest)
		{
			for (int i = 0; i < 16; i++)
			{
				dest[i] = (byte)(value >> (8 * i));
			}
		}
	}

	// ------------------------------------------------------------------ fallback thumbnail (BC3 blocks)

	/// <summary>Recolors the low-detail fallback image the game keeps in the texture header, block by block. Alpha stays.</summary>
	private static void RecolorBc3(Span<byte> blocks, Formats.Rgba color, double scale)
	{
		for (int at = 0; at < blocks.Length; at += 16)
		{
			Span<byte> b = blocks.Slice(at + 8, 8);
			int[][] palette = new int[4][];
			palette[0] = From565(BitConverter.ToUInt16(b));
			palette[1] = From565(BitConverter.ToUInt16(b[2..]));
			palette[2] = [.. Enumerable.Range(0, 3).Select(c => (2 * palette[0][c] + palette[1][c]) / 3)];
			palette[3] = [.. Enumerable.Range(0, 3).Select(c => (palette[0][c] + 2 * palette[1][c]) / 3)];
			uint indices = BitConverter.ToUInt32(b[4..]);
			double[] shade = new double[16];
			double lo = 1;
			double hi = 0;
			for (int i = 0; i < 16; i++)
			{
				int[] p = palette[(indices >> (2 * i)) & 3];
				shade[i] = Shade(Luma((byte)p[0], (byte)p[1], (byte)p[2]), scale);
				lo = Math.Min(lo, shade[i]);
				hi = Math.Max(hi, shade[i]);
			}
			BitConverter.TryWriteBytes(b, To565(color, hi));
			BitConverter.TryWriteBytes(b[2..], To565(color, lo));
			uint newIndices = 0;
			for (int i = 0; i < 16; i++)
			{
				double t = hi > lo ? (shade[i] - lo) / (hi - lo) : 1;
				uint index = t >= 5 / 6.0 ? 0u : t >= 0.5 ? 2u : t >= 1 / 6.0 ? 3u : 1u;
				newIndices |= index << (2 * i);
			}
			BitConverter.TryWriteBytes(b[4..], newIndices);
		}
	}

	/// <summary>Sets the roughness (blue) of the low-detail fallback image of a surface texture.</summary>
	private static void MatteBc3(byte[] blocks)
	{
		for (int at = 8; at < blocks.Length; at += 16)
		{
			blocks[at] = (byte)((blocks[at] & ~31) | (MatteLevel * 31 / 255));
			blocks[at + 2] = (byte)((blocks[at + 2] & ~31) | (MatteLevel * 31 / 255));
		}
	}

	private static int[] From565(ushort v)
	{
		return [(v >> 11) * 255 / 31, ((v >> 5) & 63) * 255 / 63, (v & 31) * 255 / 31];
	}

	private static ushort To565(Formats.Rgba color, double f)
	{
		int r = (int)Math.Round(color.R * f * 31 / 255);
		int g = (int)Math.Round(color.G * f * 63 / 255);
		int b = (int)Math.Round(color.B * f * 31 / 255);
		return (ushort)((r << 11) | (g << 5) | b);
	}
}
