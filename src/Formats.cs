using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ValveKeyValue;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;

namespace OpenLock;

public static class Formats
{
	public readonly record struct Rgba(byte R, byte G, byte B, byte A = byte.MaxValue)
	{
		public string Hex => $"#{R:X2}{G:X2}{B:X2}";

		public static Rgba Parse(string hex)
		{
			string text = hex.Trim().TrimStart('#');
			if (!Regex.IsMatch(text, "^[0-9a-fA-F]{6}$"))
			{
				throw new FormatException("Not a color: " + hex + ". Use a hex color such as #00E5FF.");
			}
			return new Rgba(Convert.ToByte(text.Substring(0, 2), 16), Convert.ToByte(text.Substring(2, 2), 16), Convert.ToByte(text.Substring(4, 2), 16));
		}
	}

	public sealed class SolidTexture
	{
		private readonly byte[] template;

		private readonly int reflectivityOffset;

		private readonly int fallbackOffset;

		private readonly int fallbackSize;

		private readonly int pixelOffset;

		public int FallbackOffset => fallbackOffset;

		public SolidTexture(byte[] vtexC)
		{
			using Resource resource = Load(vtexC, "template.vtex_c");
			Texture texture = (resource.DataBlock as Texture) ?? throw new InvalidDataException("OpenLock can't read the game's default texture. The game changed and OpenLock needs an update.");
			if (texture.Width != 4 || texture.Height != 4 || texture.NumMipLevels != 1 || texture.Format != VTexFormat.BC7)
			{
				throw new InvalidDataException($"The game's default texture has an unexpected format ({texture.Width}x{texture.Height} {texture.Format}, {texture.NumMipLevels} mips). The game changed and OpenLock needs an update.");
			}
			template = vtexC;
			pixelOffset = (int)resource.FileSize;
			if (vtexC.Length - pixelOffset != 16)
			{
				throw new InvalidDataException("The game's default texture has an unexpected pixel size. The game changed and OpenLock needs an update.");
			}
			int offset = (int)texture.Offset;
			reflectivityOffset = offset + 4;
			int num = offset + 32;
			int num2 = num + BitConverter.ToInt32(vtexC, num);
			int num3 = BitConverter.ToInt32(vtexC, num + 4);
			int num4 = 0;
			while (num4 < num3)
			{
				if (BitConverter.ToInt32(vtexC, num2) == 1)
				{
					fallbackOffset = num2 + 4 + BitConverter.ToInt32(vtexC, num2 + 4);
					fallbackSize = BitConverter.ToInt32(vtexC, num2 + 8);
				}
				num4++;
				num2 += 12;
			}
			if (fallbackSize % 16 != 0)
			{
				throw new InvalidDataException("The game's default texture has unexpected fallback data. The game changed and OpenLock needs an update.");
			}
		}

		public byte[] Make(Rgba c)
		{
			byte[] array = (byte[])template.Clone();
			float[] array2 = new float[4]
			{
				SrgbToLinear(c.R),
				SrgbToLinear(c.G),
				SrgbToLinear(c.B),
				(float)(int)c.A / 255f
			};
			for (int i = 0; i < 4; i++)
			{
				BitConverter.TryWriteBytes(array.AsSpan(reflectivityOffset + 4 * i), array2[i]);
			}
			byte[] array3 = Bc3Solid(c);
			for (int j = 0; j < fallbackSize; j += 16)
			{
				array3.CopyTo(array, fallbackOffset + j);
			}
			Bc7Solid(c).CopyTo(array, pixelOffset);
			return array;
		}

		private static float SrgbToLinear(byte v)
		{
			double num = (double)(int)v / 255.0;
			return (float)((num <= 0.04045) ? (num / 12.92) : Math.Pow((num + 0.055) / 1.055, 2.4));
		}
	}

	public static Resource Load(byte[] data, string name)
	{
		Resource resource = new Resource();
		resource.FileName = name;
		resource.Read(new MemoryStream(data));
		return resource;
	}

	public static byte[] RebuildResource(byte[] original, Resource res, IReadOnlyDictionary<string, byte[]> replace, ReadOnlySpan<byte> trailing)
	{
		List<(string, byte[])> list = res.Blocks.Select((Block b) =>
		{
			string text = b.Type.ToString();
			byte[] value;
			return (Type: text, Data: replace.TryGetValue(text, out value) ? value : original.AsSpan((int)b.Offset, (int)b.Size).ToArray());
		}).ToList();
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(0u);
		binaryWriter.Write(res.HeaderVersion);
		binaryWriter.Write(res.Version);
		binaryWriter.Write(8u);
		binaryWriter.Write((uint)list.Count);
		long position = memoryStream.Position;
		binaryWriter.Write(new byte[12 * list.Count]);
		long[] array = new long[list.Count];
		for (int num = 0; num < list.Count; num++)
		{
			if (list[num].Item2.Length != 0)
			{
				while (memoryStream.Position % 16 != 0L)
				{
					binaryWriter.Write((byte)0);
				}
			}
			array[num] = memoryStream.Position;
			binaryWriter.Write(list[num].Item2);
		}
		long position2 = memoryStream.Position;
		for (int num2 = 0; num2 < list.Count; num2++)
		{
			long num3 = (memoryStream.Position = position + 12 * num2);
			binaryWriter.Write(Encoding.ASCII.GetBytes(list[num2].Item1));
			binaryWriter.Write((uint)(array[num2] - (num3 + 4)));
			binaryWriter.Write((uint)list[num2].Item2.Length);
		}
		memoryStream.Position = 0L;
		binaryWriter.Write((uint)position2);
		memoryStream.Position = position2;
		binaryWriter.Write(trailing);
		return memoryStream.ToArray();
	}

	public static byte[] Bc7Solid(Rgba c)
	{
		byte[] ch = new byte[4] { c.R, c.G, c.B, c.A };
		int num = Enumerable.Range(0, 2).MinBy((int pb) => ch.Sum((byte b) => Math.Abs(((Q(b, pb) << 1) | pb) - b)));
		UInt128 bits = (byte)0;
		int pos = 0;
		Put(64, 7);
		byte[] array = ch;
		foreach (byte v in array)
		{
			Put(Q(v, num), 7);
			Put(Q(v, num), 7);
		}
		Put(num, 1);
		Put(num, 1);
		byte[] array2 = new byte[16];
		for (int num3 = 0; num3 < 16; num3++)
		{
			array2[num3] = (byte)(bits >> 8 * num3);
		}
		return array2;
		void Put(int value, int count)
		{
			bits |= (UInt128)(uint)value << pos;
			pos += count;
		}
		static int Q(int num4, int pbit)
		{
			return Math.Clamp((int)Math.Round((double)(num4 - pbit) / 2.0), 0, 127);
		}
	}

	public static byte[] Bc3Solid(Rgba c)
	{
		ushort num = (ushort)(((c.R * 31 + 127) / 255 << 11) | ((c.G * 63 + 127) / 255 << 5) | ((c.B * 31 + 127) / 255));
		byte b = (byte)num;
		byte b2 = (byte)(num >> 8);
		return new byte[16]
		{
			c.A, c.A, 0, 0, 0, 0, 0, 0, b, b2,
			b, b2, 0, 0, 0, 0
		};
	}

	public static byte[] MakeSound(byte[] templateVsndC, short[] pcm, int sampleRate)
	{
		using Resource resource = Load(templateVsndC, "template.vsnd_c");
		BinaryKV3 binaryKV = (resource.GetBlockByType(BlockType.CTRL) as BinaryKV3) ?? throw new InvalidDataException("This sound file has a format OpenLock can't read (no CTRL block). The game changed and OpenLock needs an update.");
		if (!binaryKV.Data.Root.TryGetValue("m_vSound", out KVObject child))
		{
			throw new InvalidDataException("This sound file has no m_vSound block. The game changed and OpenLock needs an update.");
		}
		SetNumber(child, "m_nRate", sampleRate);
		child["m_nFormat"] = new KVObject("PCM16");
		SetNumber(child, "m_nChannels", 1.0);
		SetNumber(child, "m_nSampleCount", pcm.Length);
		SetNumber(child, "m_flDuration", (double)pcm.Length / (double)sampleRate);
		SetNumber(child, "m_nStreamingSize", pcm.Length * 2);
		SetNumber(child, "m_nLoopStart", -1.0);
		SetNumber(child, "m_nLoopEnd", 0.0);
		if (child.ContainsKey("m_nSeekTable"))
		{
			child["m_nSeekTable"] = KVObject.Array();
		}
		if (child.ContainsKey("m_encodedHeader"))
		{
			child["m_encodedHeader"] = KVObject.Blob(Array.Empty<byte>());
		}
		using MemoryStream memoryStream = new MemoryStream();
		binaryKV.Serialize(memoryStream);
		byte[] array = new byte[pcm.Length * 2];
		Buffer.BlockCopy(pcm, 0, array, 0, array.Length);
		return RebuildResource(templateVsndC, resource, new Dictionary<string, byte[]> { ["CTRL"] = memoryStream.ToArray() }, array);
	}

	private static void SetNumber(KVObject parent, string key, double value)
	{
		string type = parent.TryGetValue(key, out KVObject child) ? child.ValueType.ToString() : "FloatingPoint";
		parent[key] = type switch
		{
			"FloatingPoint" => new KVObject((float)value),
			"Int16" => new KVObject((short)value),
			"Int32" => new KVObject((int)value),
			"Int64" => new KVObject((long)value),
			"UInt16" => new KVObject((ushort)value),
			"UInt32" => new KVObject((uint)value),
			"UInt64" => new KVObject((ulong)value),
			_ => new KVObject(value),
		};
	}

	/// <summary>
	/// Sets material parameters in a compiled material (vmat_c): int params such as F_ combos,
	/// float params and 4-number vector params. Missing ones are added, existing ones overwritten.
	/// </summary>
	public static byte[] SetMaterialParams(byte[] vmatC, string name, IReadOnlyDictionary<string, long> ints, IReadOnlyDictionary<string, double> floats, IReadOnlyDictionary<string, double[]> vectors)
	{
		using Resource resource = Load(vmatC, name);
		Material material = (resource.DataBlock as Material) ?? throw new InvalidDataException(name + " is not a material. The game changed and OpenLock needs an update.");
		KVObject root = material.Data;
		PutParams(root, "m_intParams", "m_nValue", ints, (long v) => new KVObject(v));
		PutParams(root, "m_floatParams", "m_flValue", floats, (double v) => new KVObject(v));
		PutParams(root, "m_vectorParams", "m_value", vectors, (double[] v) => KVObject.Array(v.Select((double x) => new KVObject(x))));
		using MemoryStream memoryStream = new MemoryStream();
		material.Serialize(memoryStream);
		return RebuildResource(vmatC, resource, new Dictionary<string, byte[]> { ["DATA"] = memoryStream.ToArray() }, vmatC.AsSpan((int)resource.FileSize));
	}

	private static void PutParams<T>(KVObject root, string list, string field, IReadOnlyDictionary<string, T> values, Func<T, KVObject> make)
	{
		if (!root.TryGetValue(list, out KVObject? array) || !array.IsArray)
		{
			throw new InvalidDataException("Material has no " + list + ". The game changed and OpenLock needs an update.");
		}
		foreach (KeyValuePair<string, T> pair in values)
		{
			KVObject? entry = null;
			for (int i = 0; i < array.Count; i++)
			{
				if (array[i].TryGetValue("m_name", out KVObject? n) && n.ToString() == pair.Key)
				{
					entry = array[i];
					break;
				}
			}
			if (entry == null)
			{
				entry = KVObject.Collection();
				entry.Add("m_name", new KVObject(pair.Key));
				entry.Add(field, make(pair.Value));
				array.Add(entry);
			}
			else
			{
				entry[field] = make(pair.Value);
			}
		}
	}

	public static byte[] SetStyleDefines(byte[] vcssC, IReadOnlyDictionary<string, string> defines)
	{
		using Resource resource = Load(vcssC, "style.vcss_c");
		Panorama panorama = (resource.DataBlock as Panorama) ?? throw new InvalidDataException("This game file isn't a Panorama stylesheet any more. The game changed and OpenLock needs an update.");
		string text = Encoding.UTF8.GetString(panorama.Data);
		foreach (KeyValuePair<string, string> define in defines)
		{
			var (text4, value) = define;
			Regex regex = new Regex("(@define\\s+" + Regex.Escape(text4) + "\\s*:\\s*)[^;]+;");
			if (!regex.IsMatch(text))
			{
				throw new InvalidDataException("The game's stylesheet has no @define " + text4 + ". The game changed and OpenLock needs an update.");
			}
			text = regex.Replace(text, (Match m) => m.Groups[1].Value + value + ";", 1);
		}
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		using MemoryStream memoryStream = new MemoryStream();
		using (BinaryWriter binaryWriter = new BinaryWriter(memoryStream, Encoding.UTF8, leaveOpen: true))
		{
			binaryWriter.Write(Crc32.HashToUInt32(bytes));
			binaryWriter.Write((ushort)panorama.Images.Count);
			foreach (Panorama.ImageEntry image in panorama.Images)
			{
				binaryWriter.Write(Encoding.UTF8.GetBytes(image.Name));
				binaryWriter.Write((byte)0);
				binaryWriter.Write(image.Width);
				binaryWriter.Write(image.Height);
				if (resource.Version >= 3)
				{
					binaryWriter.Write(image.CRC32);
				}
			}
			binaryWriter.Write(bytes);
		}
		Span<byte> span = vcssC.AsSpan((int)resource.FileSize);
		return RebuildResource(vcssC, resource, new Dictionary<string, byte[]> { ["DATA"] = memoryStream.ToArray() }, span);
	}

	public static string StyleText(byte[] vcssC)
	{
		using Resource resource = Load(vcssC, "style.vcss_c");
		return Encoding.UTF8.GetString(((Panorama)resource.DataBlock).Data);
	}
}
