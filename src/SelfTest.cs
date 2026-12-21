using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TinyBCSharp;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;

namespace OpenLock;

internal static class SelfTest
{
	private static int failures;

	private static void Check(bool ok, string what)
	{
		Console.WriteLine("  " + (ok ? "ok  " : "FAIL") + " " + what);
		if (!ok)
		{
			failures++;
		}
	}

	public static async Task<int> Run(string[] args)
	{
		bool flag = args.Contains("--net");
		string gameDir = args.FirstOrDefault((string a) => !a.StartsWith("--")) ?? Game.Find();
		Console.WriteLine();
		if (gameDir == null || !Game.IsGameDir(gameDir))
		{
			Console.WriteLine("Deadlock not found; pass its folder.");
			return 2;
		}
		Console.WriteLine($"Game: {gameDir} (build {Game.BuildId(gameDir)})");
		string scratch = Path.Combine(Path.GetTempPath(), "openlock-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
		Directory.CreateDirectory(scratch);
		try
		{
			failures += GameSelfTest.Run();
			failures += await UpdaterSelfTest.Run(scratch);
			Blocks();
			GameInfo(Unpatched(File.ReadAllText(Game.GameInfo(gameDir))));
			using HttpClient http = new HttpClient();
			http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenLock-selftest/0.1");
			using BuildContext ctx = new BuildContext(gameDir, Path.Combine(scratch, "cache"), http, (string _) =>
			{
			});
			Generated(ctx, scratch);
			PreviewFiles(gameDir, Path.Combine(scratch, "cache"));
			if (flag)
			{
				await Downloads(ctx);
			}
			await InstallerFlow(gameDir, scratch, http);
		}
		catch (Exception value)
		{
			Console.WriteLine($"  FAIL crashed: {value}");
			failures++;
		}
		finally
		{
			try
			{
				Directory.Delete(scratch, recursive: true);
			}
			catch
			{
			}
		}
		Console.WriteLine((failures == 0) ? "ALL PASSED" : $"{failures} FAILED");
		return (failures != 0) ? 1 : 0;
	}

	private static string Unpatched(string text)
	{
		return Regex.Replace(text, "^[ \\t]*(Game[ \\t]+citadel/addons|Mod[ \\t]+citadel|Write[ \\t]+citadel)[ \\t]*\\r?\\n", "", RegexOptions.Multiline);
	}

	private static void Blocks()
	{
		Console.WriteLine("Blocks");
		Check(((ReadOnlySpan<byte>)Formats.Bc3Solid(new Formats.Rgba(byte.MaxValue, byte.MaxValue, byte.MaxValue)).AsSpan(8, 2)).SequenceEqual((ReadOnlySpan<byte>)new byte[2] { 255, 255 }), "BC3 white is 0xFFFF");
		Check(Formats.Bc3Solid(new Formats.Rgba(0, 0, 0, 7))[0] == 7, "BC3 keeps alpha");
		Check(Formats.Bc7Solid(new Formats.Rgba(0, 0, 0, 0))[0] == 64, "BC7 mode 6 header bits");
	}

	private static void GameInfo(string original)
	{
		Console.WriteLine("gameinfo.gi");
		string text = Game.EnableAddons(original);
		string text2 = Game.EnableAddons(text);
		Check(Game.AddonsEnabled(text), "addons line added");
		Check(text == text2, "patching twice changes nothing");
		Match match = Regex.Match(text, "^[ \\t]*Game[ \\t]+citadel[ \\t]*\\r?$", RegexOptions.Multiline);
		Check(match.Success && text.IndexOf("citadel/addons", StringComparison.Ordinal) < match.Index, "addons comes before citadel");
		Check(text.Length > original.Length && text.Replace("citadel/addons", "").Length < text.Length, "original lines kept");
	}

	private static (byte R, byte G, byte B) Pixel(byte[] vtexC, bool fallback = false)
	{
		using Resource resource = Formats.Load(vtexC, "t.vtex_c");
		byte[] array = new byte[64];
		if (fallback)
		{
			BlockDecoder.Create(BlockFormat.BC3).Decode(vtexC.AsSpan(new Formats.SolidTexture(vtexC).FallbackOffset, 16), 4, 4, array);
		}
		else
		{
			BlockDecoder.Create(BlockFormat.BC7).Decode(vtexC.AsSpan((int)resource.FileSize, 16), 4, 4, array);
		}
		return (R: array[20], G: array[21], B: array[22]);
	}

	private static bool Near((byte R, byte G, byte B) p, Formats.Rgba c)
	{
		if (Math.Abs(p.R - c.R) <= 2 && Math.Abs(p.G - c.G) <= 2)
		{
			return Math.Abs(p.B - c.B) <= 2;
		}
		return false;
	}

	private static Dictionary<string, byte[]> Files(byte[] vpk)
	{
		using Package package = new Package();
		package.SetFileName("check_dir.vpk");
		package.Read(new MemoryStream(vpk));
		Dictionary<string, byte[]> dictionary = new Dictionary<string, byte[]>();
		foreach (List<PackageEntry> value in package.Entries.Values)
		{
			foreach (PackageEntry item in value)
			{
				package.ReadEntry(item, out byte[] output);
				dictionary[item.GetFullPath()] = output;
			}
		}
		return dictionary;
	}

	private static void Generated(BuildContext ctx, string scratch)
	{
		Console.WriteLine("Generated mods");
		Stopwatch stopwatch = Stopwatch.StartNew();
		Formats.Rgba rgba = new Formats.Rgba(0, 229, byte.MaxValue);
		Dictionary<string, byte[]> dictionary = Files(Mods.HeroColor(ctx, rgba, "off", detail: false));
		Mods.HeroTargets targets = Mods.HeroColorTargets(ctx.Pak);
		Check(dictionary.Count > 300 && targets.Materials.All(dictionary.ContainsKey) && !targets.Masks.Any((string m) => dictionary.ContainsKey(m + "_c")),
			$"flat hero color without glow: {targets.Textures.Count} colors, {dictionary.Keys.Count((string k) => targets.Surfaces.Contains(k[..^2]))} surfaces, {targets.Materials.Count} materials, glow masks left alone, in {stopwatch.ElapsedMilliseconds} ms");
		HeroSurfaces(ctx, targets, dictionary);
		HeroGlow(ctx, rgba, targets);
		HeroDetail(ctx, rgba, targets, dictionary);
		KeyValuePair<string, byte[]> keyValuePair = dictionary.First((KeyValuePair<string, byte[]> f) => targets.Textures.Contains(f.Key[..^2]));
		(byte, byte, byte) tuple = Pixel(keyValuePair.Value);
		Check(Near(tuple, rgba), $"hero texture decodes to {tuple} (want {rgba.Hex}) - {keyValuePair.Key}");
		Check(Near(Pixel(keyValuePair.Value, fallback: true), new Formats.Rgba((byte)(rgba.R & 0xF8), (byte)(rgba.G & 0xFC), (byte)(rgba.B & 0xF8))) || Near(Pixel(keyValuePair.Value, fallback: true), rgba), $"fallback decodes to {Pixel(keyValuePair.Value, fallback: true)}");
		Formats.Rgba[] array = new Formats.Rgba[3]
		{
			new Formats.Rgba(byte.MaxValue, 43, 214),
			new Formats.Rgba(1, 2, 3),
			new Formats.Rgba(254, byte.MaxValue, 128)
		};
		int i;
		for (i = 0; i < array.Length; i++)
		{
			Formats.Rgba rgba2 = array[i];
			byte[] vpk = Mods.SoulOrbs(ctx, rgba2, rgba2);
			Check(Near(Pixel(Files(vpk).First().Value), rgba2), "solid texture round-trips " + rgba2.Hex);
		}
		Dictionary<string, byte[]> dictionary2 = Files(Mods.SoulOrbs(ctx, new Formats.Rgba(byte.MaxValue, 0, byte.MaxValue), new Formats.Rgba(byte.MaxValue, 128, 0)));
		Check(dictionary2.Count == 2, "soul orbs: " + string.Join(", ", dictionary2.Keys));
		Check(dictionary2.Any((KeyValuePair<string, byte[]> f) => Near(Pixel(f.Value), new Formats.Rgba(byte.MaxValue, 128, 0))) && dictionary2.Any((KeyValuePair<string, byte[]> f) => Near(Pixel(f.Value), new Formats.Rgba(byte.MaxValue, 0, byte.MaxValue))), "ally and enemy orb colors");
		byte[] vcssC = ctx.Read("panorama/styles/unit_status_v2.vcss_c");
		string text = Formats.StyleText(Files(Mods.HealthBars(ctx, new Formats.Rgba(60, byte.MaxValue, 107), new Formats.Rgba(18, 52, 86)))["panorama/styles/unit_status_v2.vcss_c"]);
		Check(text.Contains("TeamFriendColor: #3CFF6B;") || text.Contains("TeamFriendColor:#3CFF6B;"), "ally health bar color written");
		Check(text.Contains("#123456;"), "enemy health bar color written");
		i = text.Length - Formats.StyleText(vcssC).Length;
		Check(i > -10 && i < 10, "rest of stylesheet unchanged");
		stopwatch.Restart();
		Dictionary<string, byte[]> source = Files(Mods.Sounds(ctx, ("clink", "normal", ["sounds/hit_indicators/damage_send_default_01.vsnd_c"])));
		short[] array2 = Synth.Get("clink").Render(0.5);
		using (Resource resource = Formats.Load(source.Single().Value, "s.vsnd_c"))
		{
			Sound sound = (Sound)resource.DataBlock;
			Check(sound.SampleCount == array2.Length && sound.Channels == 1 && sound.SampleRate == 44100 && sound.Bits == 16, $"sound header: {sound.SampleCount} samples, {sound.Channels} ch, {sound.SampleRate} Hz, {sound.Bits} bit");
			byte[] sound2 = sound.GetSound();
			Check(sound2.Length == 44 + array2.Length * 2 && Encoding.ASCII.GetString(sound2, 0, 4) == "RIFF", $"sound data reads back as {sound2.Length}-byte WAV");
			Check(BitConverter.ToInt16(sound2, 244) == array2[100], "sound samples match");
		}
		static int Peak(byte[] vsndC)
		{
			using Resource resource = Formats.Load(vsndC, "s.vsnd_c");
			byte[] wav = ((Sound)resource.DataBlock).GetSound();
			return Enumerable.Range(0, (wav.Length - 44) / 2).Max((int n) => Math.Abs((int)BitConverter.ToInt16(wav, 44 + n * 2)));
		}
		int[] peaks = [.. new[] { "quiet", "normal", "loud" }.Select((string v) => Peak(Files(Mods.Sounds(ctx, ("pop", v, ["sounds/player/wall_jump_01.vsnd_c"]))).Single().Value))];
		Check(Math.Abs(peaks[0] - 8192) < 3 && Math.Abs(peaks[1] - 16384) < 3 && peaks[2] == 32767, $"quiet, normal and loud double each time (peaks {string.Join(", ", peaks)})");
		ModDef hits = Mods.Def("hit_sounds");
		Dictionary<string, byte[]> same = Files(Mods.Build("hit_sounds", Mods.Normalize(hits, new Dictionary<string, string> { ["body"] = "tick", ["head"] = "tick", ["headVolume"] = "loud" }), ctx).GetAwaiter().GetResult());
		Check(same.Count == 12 && Peak(same["sounds/hit_indicators/damage_send_default_01.vsnd_c"]) < 16400 && Peak(same["sounds/hit_indicators/damage_send_crit_01.vsnd_c"]) == 32767, "one sound for body and head still replaces both, each at its own volume");
		foreach (ModDef item in Mods.Catalog.Where((ModDef d) => d.Source == "generated" && d.Options.Any((Option o) => o.Kind == "sound")))
		{
			byte[] result = Mods.Build(item.Id, Mods.Normalize(item, null), ctx).GetAwaiter().GetResult();
			Check(Files(result).Count > 0, $"{item.Id}: {Files(result).Count} sounds");
		}
		Console.WriteLine($"  (sounds built in {stopwatch.ElapsedMilliseconds} ms)");
	}

	private static async Task Downloads(BuildContext ctx)
	{
		Console.WriteLine("GameBanana downloads");
		string[] array = new string[2] { "no_shake", "vindicta_scope" };
		foreach (string id in array)
		{
			ModDef def = Mods.Def(id);
			byte[] array2 = await Mods.Build(id, Mods.Normalize(def, null), ctx);
			Check(Files(array2).Count > 0, $"{id}: {Files(array2).Count} files, {array2.Length} bytes");
		}
	}

	private static float[] Vector(Material mat, string name)
	{
		return mat.VectorParams.TryGetValue(name, out System.Numerics.Vector4 v) ? [v.X, v.Y, v.Z] : [];
	}

	private static void HeroGlow(BuildContext ctx, Formats.Rgba rgba, Mods.HeroTargets targets)
	{
		Dictionary<string, byte[]> files = Files(Mods.HeroColor(ctx, rgba, "strong", detail: false));
		int good = 0;
		int allLit = 0;
		foreach (string m in targets.Materials)
		{
			using Resource resource = Formats.Load(files[m], m);
			if (resource.DataBlock is not Material mat)
			{
				continue;
			}
			if (mat.IntParams.TryGetValue("F_SELF_ILLUM", out long on) && on == 1
				&& mat.FloatParams.TryGetValue("g_flSelfIllumScale1", out float scale) && Math.Abs(scale - Mods.GlowScale("strong")) < 0.001
				&& Vector(mat, "g_vAlbedoContrastSaturationBrightness1").SequenceEqual([1f, 1f, 1f]) && Vector(mat, "g_vColorTint1").SequenceEqual([1f, 1f, 1f])
				&& mat.TextureParams.ContainsKey("g_tColor"))
			{
				good++;
			}
			string mask = mat.TextureParams.GetValueOrDefault("g_tSelfIllumMask", "");
			allLit += mask == targets.WhiteMask || targets.Masks.Contains(mask) ? 1 : 0;
		}
		Check(good == targets.Materials.Count, $"{good} of {targets.Materials.Count} glowing materials read back with self-illumination on at {Mods.GlowScale("strong")} and neutral color settings");
		byte[] white = ctx.Read(targets.WhiteMask + "_c");
		using (Resource resource = Formats.Load(white, targets.WhiteMask))
		{
			Texture mask = (Texture)resource.DataBlock;
			byte[] block = new byte[64];
			BlockDecoder.Create(BlockFormat.BC4U).Decode(white.AsSpan((int)resource.FileSize, 8), 4, 4, block);
			Check(mask.Format == VTexFormat.ATI1N && block[0] == 255, $"the game's default glow mask is all white ({targets.WhiteMask})");
		}
		Check(targets.Masks.Count > 100 && targets.Masks.All((string m) => files[m + "_c"].AsSpan().SequenceEqual(white)), $"all {targets.Masks.Count} hero glow masks replaced by it");
		Check(allLit > targets.Materials.Count * 97 / 100, $"{allLit} of {targets.Materials.Count} hero materials can glow all over");
		string sample = targets.Materials.First((string m) => m.Contains("abrams_coat"));
		using Resource before = Formats.Load(ctx.Read(sample), sample);
		using Resource after = Formats.Load(files[sample], sample);
		Material a = (Material)before.DataBlock;
		Material b = (Material)after.DataBlock;
		Check(a.ShaderName == b.ShaderName && a.TextureParams.Count == b.TextureParams.Count && a.IntParams.Where((KeyValuePair<string, long> kv) => kv.Key != "F_SELF_ILLUM").All((KeyValuePair<string, long> kv) => b.IntParams.TryGetValue(kv.Key, out long v) && v == kv.Value),
			"the rest of " + Path.GetFileName(sample) + " is unchanged");
	}

	/// <summary>The shiny flower print on Calico's dress is the known case: gone from the roughness, folds kept on heroes that have them.</summary>
	private static void HeroSurfaces(BuildContext ctx, Mods.HeroTargets targets, Dictionary<string, byte[]> files)
	{
		int rewritten = 0;
		int stillShiny = 0;
		long bytes = 0;
		double worst = 0;
		double total = 0;
		int images = 0;
		string worstName = "";
		foreach (string path in targets.Surfaces)
		{
			byte[]? made = files.GetValueOrDefault(path + "_c");
			if (made == null)
			{
				continue;
			}
			rewritten++;
			bytes += made.Length;
			byte[] original = ctx.Read(path + "_c");
			using Resource before = Formats.Load(original, path);
			using Resource after = Formats.Load(made, path);
			Texture a = (Texture)before.DataBlock;
			Texture b = (Texture)after.DataBlock;
			byte[] p1 = DecodeMip(made, after, b, 0);
			for (int i = 2; i < p1.Length; i += 4)
			{
				if (Math.Abs(p1[i] - Recolor.MatteLevel) > 6)
				{
					stillShiny++;
					break;
				}
			}
			if (b.Width < 8)
			{
				continue;
			}
			byte[] p0 = DecodeMip(original, before, a, a.NumMipLevels - b.NumMipLevels);
			double error = 0;
			for (int i = 0; i < p1.Length; i += 4)
			{
				error += Math.Abs(p1[i] - p0[i]) + Math.Abs(p1[i + 1] - p0[i + 1]);
			}
			error /= p1.Length / 4 * 2;
			images++;
			total += error;
			if (error > worst)
			{
				(worst, worstName) = (error, Path.GetFileName(path));
			}
		}
		Check(files.ContainsKey(targets.Surfaces.Single((string t) => t.Contains("nanov2_body_rough")) + "_c") && rewritten > 100 && stillShiny == 0,
			$"{rewritten} of {targets.Surfaces.Count} hero surfaces made evenly matte ({bytes / 1000000} MB), Calico's dress among them, {stillShiny} still shiny");
		Check(images > 100 && total / images < 1.5 && worst < 6, $"folds and creases kept: {total / images:F2} of 255 off on average over {images} images, worst {worst:F2} ({worstName})");
	}

	private static void HeroDetail(BuildContext ctx, Formats.Rgba rgba, Mods.HeroTargets targets, Dictionary<string, byte[]> flat)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		byte[] vpk = Mods.HeroColor(ctx, rgba, "off", detail: true);
		Dictionary<string, byte[]> files = Files(vpk);
		int recolored = targets.Textures.Count((string t) => files[t + "_c"].Length != flat[t + "_c"].Length);
		// The game also ships tiny one-color placeholders (a few KB); a solid color is already right for those.
		int images = targets.Textures.Count((string t) => ctx.Pak.FindEntry(t + "_c") is PackageEntry e && e.TotalLength > 8192);
		Check(files.Keys.OrderBy((string k) => k).SequenceEqual(flat.Keys.OrderBy((string k) => k)) && recolored > images * 98 / 100,
			$"detailed hero color: {recolored} of {images} hero images recolored with detail (the other {targets.Textures.Count - recolored} are one-color or missing and stay solid), {vpk.Length / 1000000} MB, in {stopwatch.ElapsedMilliseconds} ms");
		string sample = targets.Textures.First((string t) => t.Contains("abrams_coat")) + "_c";
		byte[] original = ctx.Read(sample);
		using Resource before = Formats.Load(original, sample);
		using Resource after = Formats.Load(files[sample], sample);
		Texture a = (Texture)before.DataBlock;
		Texture b = (Texture)after.DataBlock;
		int top = 0;
		while ((a.Width >> top) > Recolor.MaxSize)
		{
			top++;
		}
		Check(b.Format == VTexFormat.BC7 && b.Width == a.Width >> top && b.Height == a.Height >> top && b.NumMipLevels == a.NumMipLevels - top && after.FileSize == before.FileSize,
			$"{Path.GetFileName(sample)}: {a.Width}x{a.Height} -> {b.Width}x{b.Height}, {b.NumMipLevels} sizes, same header size");
		byte[] p0 = DecodeMip(original, before, a, top);
		byte[] p1 = DecodeMip(files[sample], after, b, 0);
		int pixels = p1.Length / 4;
		int offHue = 0;
		double alphaError = 0;
		double sum = 0;
		double sumSq = 0;
		for (int i = 0; i < pixels; i++)
		{
			double f = p1[i * 4 + 2] / (double)rgba.B;
			sum += f;
			sumSq += f * f;
			if (f < Recolor.Floor - 0.03 || f > 1.01 || Math.Abs(p1[i * 4] - rgba.R * f) > 4 || Math.Abs(p1[i * 4 + 1] - rgba.G * f) > 4)
			{
				offHue++;
			}
			alphaError += Math.Abs(p1[i * 4 + 3] - p0[i * 4 + 3]);
		}
		double mean = sum / pixels;
		double spread = Math.Sqrt(Math.Max(0, sumSq / pixels - mean * mean));
		Check(offHue < pixels / 1000, $"every pixel is the chosen color at some brightness ({offHue} off)");
		Check(spread > 0.02, $"the light and dark detail is kept (brightness spread {spread:F3})");
		Check(alphaError / pixels < 2, $"alpha is kept (mean difference {alphaError / pixels:F2})");
		byte[] smallest = DecodeMip(files[sample], after, b, b.NumMipLevels - 1);
		Check(Math.Abs(smallest[0] - rgba.R * smallest[2] / (double)rgba.B) <= 4 && smallest[2] >= rgba.B * (Recolor.Floor - 0.03), $"the smallest size is recolored too ({smallest[0]}, {smallest[1]}, {smallest[2]})");
		byte[] fallback = b.ExtraData[VTexExtraData.FALLBACK_BITS];
		byte[] decoded = new byte[64];
		BlockDecoder.Create(BlockFormat.BC3).Decode(fallback.AsSpan(0, 16), 4, 4, decoded);
		(byte R, byte G, byte B) fb = (decoded[20], decoded[21], decoded[22]);
		double ff = fb.B / (double)rgba.B;
		Check(ff >= Recolor.Floor - 0.05 && Math.Abs(fb.R - rgba.R * ff) <= 10 && Math.Abs(fb.G - rgba.G * ff) <= 10, $"fallback image recolored too ({fb})");
	}

	/// <summary>One stored size of a BC7 texture as RGBA, read straight from its blocks (smallest size first in the file).</summary>
	private static byte[] DecodeMip(byte[] vtexC, Resource resource, Texture texture, int mip)
	{
		static int Size(int w, int h) => (Math.Max(1, w) + 3) / 4 * ((Math.Max(1, h) + 3) / 4) * 16;
		int at = (int)resource.FileSize;
		for (int m = texture.NumMipLevels - 1; m > mip; m--)
		{
			at += Size(texture.Width >> m, texture.Height >> m);
		}
		int w = Math.Max(1, texture.Width >> mip);
		int h = Math.Max(1, texture.Height >> mip);
		int bw = (w + 3) / 4 * 4;
		int bh = (h + 3) / 4 * 4;
		byte[] rgba = new byte[bw * bh * 4];
		BlockDecoder.Create(BlockFormat.BC7).Decode(vtexC.AsSpan(at, Size(w, h)), bw, bh, rgba);
		return rgba;
	}

	private static void PreviewFiles(string gameDir, string cacheDir)
	{
		List<Previews.Hero> heroes = Previews.Heroes(gameDir).ToList();
		Check(heroes.Count >= 20 && heroes.Any((Previews.Hero h) => h.Id == "hero_atlas" && h.Name == "Abrams"), $"hero list has {heroes.Count} heroes, Abrams among them");
		Previews.HeroModel model = Previews.ExportHero(gameDir, cacheDir, "hero_atlas");
		string? glb = Previews.ServedFile(cacheDir, model.Url);
		Check(glb != null && new FileInfo(glb).Length > 100000, "Abrams exported as glTF (" + (glb == null ? "missing" : new FileInfo(glb).Length / 1000 + " KB") + ")");
		Check(model.Animated, "Abrams has an idle pose");
		Check(model.Tint.Count > 0 && model.Tint.Values.Count((double v) => v > 0) * 2 > model.Tint.Count, $"{model.Tint.Count} Abrams materials marked for the hero color, {model.Tint.Values.Count((double v) => v > 0)} with a detail scale");
		Check(Previews.ServedFile(cacheDir, "previews/../state.json") == null, "preview files can't reach outside their folder");
		// Calico's model also holds her shadow form, a dark second body the game only shows during an ability.
		Previews.HeroModel calico = Previews.ExportHero(gameDir, cacheDir, "hero_nano");
		string calicoGlb = Previews.ServedFile(cacheDir, calico.Url)!;
		string calicoJson = Encoding.UTF8.GetString(File.ReadAllBytes(calicoGlb));
		Check(calicoJson.Contains("nano_cat", StringComparison.Ordinal) && !calicoJson.Contains("shadow_form", StringComparison.Ordinal), "Calico's preview leaves out her hidden shadow form");
		string calicoMeta = Path.Combine(Path.GetDirectoryName(calicoGlb)!, "meta.json");
		File.WriteAllText(calicoMeta, System.Text.Json.JsonSerializer.Serialize(calico with { Format = 0 }));
		Check(Previews.ExportHero(gameDir, cacheDir, "hero_nano").Format == calico.Format && calico.Format > 0, "a preview made by an older OpenLock is made again");
	}

	private static Dictionary<string, string> AddonHashes(string game)
	{
		return Directory.GetFiles(Game.Addons(game), "*.vpk").OrderBy((string f) => f, StringComparer.Ordinal).ToDictionary((string f) => Path.GetFileName(f), Installer.Sha256);
	}

	/// <summary>A damaged state.json is set aside and never makes OpenLock claim, change or delete a file that isn't its own.</summary>
	private static void StateRecovery(Installer inst, string game, string data, HttpClient http)
	{
		string statePath = Path.Combine(data, "state.json");
		Check(!Directory.GetFiles(data, "*.tmp").Any() && File.Exists(statePath + ".prev"), "saving leaves no temp file behind and keeps the previous copy");
		Dictionary<string, string> files = AddonHashes(game);
		Installer.TakeNotice();
		HashSet<string> good = JsonSerializer.Deserialize<State>(File.ReadAllText(statePath + ".prev"))!.Mods.Keys.ToHashSet();
		File.WriteAllText(statePath, "{ \"Mods\": { \"hero_color\": { \"File\": \"pak5");
		State back = inst.Load();
		Check(back.Mods.Keys.ToHashSet().SetEquals(good) && File.ReadAllText(statePath + ".bad").StartsWith("{ \"Mods\"") && Installer.TakeNotice() != null,
			$"damaged state.json: kept as state.json.bad, last good copy used ({back.Mods.Count} mods), player told");
		Check(inst.Load().Mods.Count == back.Mods.Count && Installer.TakeNotice() == null, "state.json was rewritten whole, the next load is quiet");
		File.Delete(statePath + ".prev");
		File.WriteAllText(statePath, "");
		Check(inst.Load().Mods.Count == 0 && Installer.TakeNotice() != null, "damaged state.json with no earlier copy: starts empty and says so");
		// The files OpenLock wrote before are now just other mods: nothing touches them, new mods go to free slots.
		List<PlanStep> plan = inst.Plan(Config());
		Check(plan.Count(p => p.Action == "install") == 2, "after losing state both mods plan as new installs");
		inst.Apply(Config(), http, _ =>
		{
		}).GetAwaiter().GetResult();
		Check(files.All(f => AddonHashes(game).TryGetValue(f.Key, out string? h) && h == f.Value), "old mod files untouched by the new install");
		inst.RemoveAll(_ =>
		{
		});
		Check(AddonHashes(game).SequenceEqual(files), "remove all took out only the new files");
		static Dictionary<string, Wanted> Config()
		{
			return new Dictionary<string, Wanted>
			{
				["hero_color"] = new Wanted { On = true, Options = new Dictionary<string, string> { ["color"] = "#0000FF" } },
				["hit_sounds"] = new Wanted { On = true, Options = new Dictionary<string, string> { ["body"] = "tick", ["head"] = "bell" } }
			};
		}
	}

	private static async Task InstallerFlow(string realGame, string scratch, HttpClient http)
	{
		Console.WriteLine("Installer (scratch game folder)");
		string fake = Path.Combine(scratch, "Deadlock");
		Directory.CreateDirectory(Game.Addons(fake));
		File.WriteAllText(Game.GameInfo(fake), Unpatched(File.ReadAllText(Game.GameInfo(realGame))));
		File.WriteAllBytes(Path.Combine(Game.Addons(fake), "pak50_dir.vpk"), "someone else's mod"u8.ToArray());
		Installer inst = new Installer(fake, Path.Combine(scratch, "data"))
		{
			SourceDir = realGame
		};
		List<PlanStep> source = inst.Plan(Config("#FF0000"));
		Check(Enumerable.Count(source, (PlanStep p) => p.Action == "install") == 2 && source.Any((PlanStep p) => p.Action == "patch"), "first plan: " + string.Join(", ", source.Select((PlanStep p) => p.Action + " " + p.Title)));
		await inst.Apply(Config("#FF0000"), http, (string _) =>
		{
		});
		State state = inst.Load();
		Check(state.Mods.Count == 2 && state.Mods.Values.All((Installed m) => m.File != "pak50_dir.vpk"), "installed into " + string.Join(", ", state.Mods.Values.Select((Installed m) => m.File)) + ", foreign pak50 skipped");
		Check(File.ReadAllText(Path.Combine(Game.Addons(fake), "pak50_dir.vpk")) == "someone else's mod", "foreign mod untouched");
		Check(inst.AddonsEnabled() && File.Exists(Game.GameInfo(fake) + ".openlock-backup"), "gameinfo.gi patched with backup");
		Check(inst.Plan(Config("#FF0000")).Count == 0, "same config plans nothing");
		// Steam's "Verify integrity" resets gameinfo.gi and leaves the mods alone: the plan must still offer the patch, and Apply must run it.
		Dictionary<string, string> modFiles = AddonHashes(fake);
		File.WriteAllText(Game.GameInfo(fake), Unpatched(File.ReadAllText(Game.GameInfo(fake))));
		List<PlanStep> fix = inst.Plan(Config("#FF0000"));
		Check(!inst.AddonsEnabled() && fix.Count == 1 && fix[0].Action == "patch", "gameinfo.gi reset with mods up to date plans just the patch: " + string.Join(", ", fix.Select((PlanStep p) => p.Action)));
		await inst.Apply(Config("#FF0000"), http, (string _) =>
		{
		});
		Check(inst.AddonsEnabled() && inst.Plan(Config("#FF0000")).Count == 0 && AddonHashes(fake).SequenceEqual(modFiles), "a patch-only Apply switches the addons folder back on and leaves every mod file alone");
		File.WriteAllText(Game.GameInfo(fake), Unpatched(File.ReadAllText(Game.GameInfo(fake))));
		Check(inst.Plan(new Dictionary<string, Wanted>()).All((PlanStep p) => p.Action == "remove"), "switching every mod off plans only removals, no patch");
		await inst.Apply(Config("#FF0000"), http, (string _) =>
		{
		});
		Check(inst.AddonsEnabled(), "patched again before the next steps");
		string redHash = state.Mods["hero_color"].Sha256;
		string heroFile = state.Mods["hero_color"].File;
		Check(inst.Plan(Config("#00FF00")).Single().Action == "update", "color change plans one update");
		await inst.Apply(Config("#00FF00", hits: false), http, (string _) =>
		{
		});
		state = inst.Load();
		Check(state.Mods.Count == 1 && state.Mods["hero_color"].File == heroFile && state.Mods["hero_color"].Sha256 != redHash, "update reused its slot, hit sounds removed");
		inst.Undo((string _) =>
		{
		});
		state = inst.Load();
		Check(state.Mods.Count == 2 && Installer.Sha256(Path.Combine(Game.Addons(fake), heroFile)) == redHash, "undo restored the red version and hit sounds");
		inst.RemoveAll((string _) =>
		{
		});
		List<string> list = Directory.GetFiles(Game.Addons(fake)).Select(Path.GetFileName).ToList();
		Check(list.SequenceEqual(["pak50_dir.vpk"]), "remove all left only the foreign mod (" + string.Join(", ", list) + ")");
		inst.Undo((string _) =>
		{
		});
		Check(inst.Load().Mods.Count == 2, "undo after remove all brings both back");
		StateRecovery(inst, fake, Path.Combine(scratch, "data"), http);
		static Dictionary<string, Wanted> Config(string heroColor, bool hits = true)
		{
			return new Dictionary<string, Wanted>
			{
				["hero_color"] = new Wanted
				{
					On = true,
					Options = new Dictionary<string, string> { ["color"] = heroColor }
				},
				["hit_sounds"] = new Wanted
				{
					On = hits,
					Options = new Dictionary<string, string>
					{
						["body"] = "tick",
						["head"] = "bell"
					}
				}
			};
		}
	}
}
