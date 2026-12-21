using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using SkiaSharp;
using ValveKeyValue;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;

namespace OpenLock;

/// <summary>
/// Real hero previews made from the player's own game files: each hero model as glTF with its
/// textures. They are exported on first use into cache/previews/&lt;build id&gt;/ and served to the
/// page from there, so nothing from Valve ships with OpenLock.
/// </summary>
public static class Previews
{
	public sealed record Hero(string Id, string Name);

	/// <summary>
	/// Tint: the materials the hero color recolors, each with its brightness scale for the detailed look (0 = solid color).
	/// Format: which export made it; a cached one with another number is made again.
	/// </summary>
	public sealed record HeroModel(string Url, Dictionary<string, double> Tint, bool Animated, int Format = 0);

	// Raise when the export changes. 2: only the parts the game shows by default.
	private const int ExportFormat = 2;

	/// <summary>Served under previews/ next to the page.</summary>
	public const string UrlPrefix = "previews/";

	// Plenty for a preview a few hundred pixels tall, and it keeps a hero around 15-20 MB on disk.
	private const int MaxTexture = 512;

	// Calm standing poses, tried in this order; a hero without any of them shows its bind pose.
	private static readonly string[] IdleClips = { "out_of_combat_stand_idle", "hideout_stand_idle", "weapon_stand_idle", "primary_stand_idle" };

	// GltfModelExporter can't run twice at once, and two requests for one hero must not race on its folder.
	private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

	private static readonly Dictionary<string, (List<(Hero Hero, string Model)> Heroes, HashSet<string> Tinted)> Known = new Dictionary<string, (List<(Hero, string)>, HashSet<string>)>();

	public static string Root(string cacheDir)
	{
		return Path.Combine(cacheDir, "previews");
	}

	/// <summary>Released heroes with their in-game English names, sorted by name.</summary>
	public static IEnumerable<Hero> Heroes(string gameDir)
	{
		Gate.Wait();
		try
		{
			return Load(gameDir).Heroes.Select(h => h.Hero).ToList();
		}
		finally
		{
			Gate.Release();
		}
	}

	public static HeroModel ExportHero(string gameDir, string cacheDir, string heroId)
	{
		Gate.Wait();
		try
		{
			(List<(Hero Hero, string Model)> heroes, HashSet<string> tinted) = Load(gameDir);
			string model = heroes.FirstOrDefault(h => h.Hero.Id == heroId).Model ?? throw new ArgumentException("Unknown hero: " + heroId);
			string dir = Path.Combine(BuildDir(gameDir, cacheDir), heroId);
			string meta = Path.Combine(dir, "meta.json");
			string glb = Path.Combine(dir, "model.glb");
			string url = UrlPrefix + Game.BuildId(gameDir) + "/" + heroId + "/model.glb";
			// A cache entry only counts if the model it describes is still there.
			if (File.Exists(meta) && File.Exists(glb))
			{
				try
				{
					if (JsonSerializer.Deserialize<HeroModel>(File.ReadAllText(meta)) is HeroModel cached && cached.Tint != null && cached.Format == ExportFormat)
					{
						return cached;
					}
				}
				catch (JsonException)
				{
					// Made by an older OpenLock: export again below.
				}
			}
			if (Directory.Exists(dir))
			{
				Directory.Delete(dir, recursive: true);
			}
			Directory.CreateDirectory(dir);
			using Package pak = OpenPak(gameDir);
			PakLoader loader = new PakLoader(pak);
			bool animated = false;
			foreach (string? clip in IdleClips.Append(null))
			{
				GltfModelExporter exporter = new GltfModelExporter(loader)
				{
					ProgressReporter = new Progress<string>(_ => { }),
					ExportAnimations = clip != null,
					ExportMaterials = true,
					AdaptTextures = true,
					SatelliteImages = true,
				};
				if (clip != null)
				{
					exporter.AnimationFilter.Add(clip);
				}
				using Resource resource = loader.LoadFile(model + "_c") ?? throw new FileNotFoundException("Can't find " + model + " in the game files.");
				exporter.MeshFilter.UnionWith(DefaultMeshes((Model)resource.DataBlock!));
				exporter.Export(resource, glb, CancellationToken.None);
				if (clip == null || Animations(glb) > 0)
				{
					animated = clip != null;
					break;
				}
			}
			// The exporter also writes the collision mesh; the preview doesn't need it.
			foreach (string extra in Directory.GetFiles(dir, "*.glb").Where(f => f != glb))
			{
				File.Delete(extra);
			}
			foreach (string png in Directory.GetFiles(dir, "*.png"))
			{
				Shrink(png);
			}
			HeroModel result = new HeroModel(url, TintedMaterials(glb, pak, tinted), animated, ExportFormat);
			// Last, and through a temp file: meta.json only exists once the rest of the folder is complete.
			string metaTmp = meta + ".tmp";
			File.WriteAllText(metaTmp, JsonSerializer.Serialize(result));
			File.Move(metaTmp, meta, overwrite: true);
			return result;
		}
		finally
		{
			Gate.Release();
		}
	}

	/// <summary>
	/// The meshes the game shows by default. Models also hold parts that only appear during an ability or in a menu
	/// (Calico's shadow form, Viscous' ball, other faces), which would cover the hero. Empty means all of them.
	/// </summary>
	private static HashSet<string> DefaultMeshes(Model model)
	{
		KVObject data = model.Data;
		if (!data.TryGetValue("m_refMeshGroupMasks", out KVObject? masks) || !masks.IsArray || !data.TryGetValue("m_nDefaultMeshGroupMask", out KVObject? shown))
		{
			return new HashSet<string>();
		}
		ulong defaults = (ulong)shown;
		ulong[] groups = masks.Children.Select(m => (ulong)m.Value).ToArray();
		return model.GetEmbeddedMeshesAndLoD().Select(m => (m.MeshIndex, m.Name))
			.Concat(model.GetReferenceMeshNamesAndLoD().Select(m => (m.MeshIndex, Name: m.MeshName)))
			.Where(m => m.MeshIndex >= groups.Length || (groups[m.MeshIndex] & defaults) != 0)
			.Select(m => m.Name).ToHashSet();
	}

	/// <summary>Maps a served URL path ("previews/...") to its file, or null if it points anywhere else.</summary>
	public static string? ServedFile(string cacheDir, string urlPath)
	{
		if (!urlPath.StartsWith(UrlPrefix, StringComparison.Ordinal))
		{
			return null;
		}
		string root = Path.GetFullPath(Root(cacheDir)) + Path.DirectorySeparatorChar;
		string full = Path.GetFullPath(Path.Combine(root, urlPath.Substring(UrlPrefix.Length)));
		return full.StartsWith(root, StringComparison.Ordinal) && File.Exists(full) ? full : null;
	}

	private static (List<(Hero Hero, string Model)> Heroes, HashSet<string> Tinted) Load(string gameDir)
	{
		string key = gameDir + "|" + Game.BuildId(gameDir);
		if (Known.TryGetValue(key, out var known))
		{
			return known;
		}
		using Package pak = OpenPak(gameDir);
		Dictionary<string, string> names = HeroNames(gameDir);
		const string vdata = "scripts/heroes.vdata_c";
		using Resource resource = Formats.Load(Read(pak, vdata), vdata);
		KVObject root = (resource.DataBlock as BinaryKV3 ?? throw new InvalidDataException(vdata + " has no data; the game changed and OpenLock needs an update.")).Data.Root;
		List<(Hero, string)> heroes = new List<(Hero, string)>();
		foreach (string id in root.Keys)
		{
			KVObject hero = root[id];
			if (!id.StartsWith("hero_", StringComparison.Ordinal) || !hero.IsCollection || Flag(hero, "m_bDisabled") || Flag(hero, "m_bInDevelopment")
				|| !hero.TryGetValue("m_strModelName", out KVObject? modelValue))
			{
				continue;
			}
			// Without the English names file, fall back to the internal name (hero_forge -> Forge).
			string name = names.Count == 0 ? char.ToUpperInvariant(id[5]) + id.Substring(6).Replace('_', ' ') : names.GetValueOrDefault(id) ?? "";
			if (name.Length == 0)
			{
				continue;
			}
			string model = modelValue.ToString() ?? "";
			// gen_man is the stand-in body for heroes that don't have their own model yet.
			if (model.Length == 0 || model.Contains("/gen_man/", StringComparison.Ordinal) || pak.FindEntry(model + "_c") == null)
			{
				continue;
			}
			heroes.Add((new Hero(id, name), model));
		}
		if (heroes.Count == 0)
		{
			throw new InvalidDataException("Found no heroes in scripts/heroes.vdata; the game changed and OpenLock needs an update.");
		}
		heroes.Sort((a, b) => string.Compare(a.Item1.Name, b.Item1.Name, StringComparison.OrdinalIgnoreCase));
		var result = (heroes, Mods.HeroColorTargets(pak).Textures);
		Known[key] = result;
		return result;
	}

	private static bool Flag(KVObject o, string key)
	{
		return o.TryGetValue(key, out KVObject? v) && v.ToString() is "1" or "True" or "true";
	}

	private static Dictionary<string, string> HeroNames(string gameDir)
	{
		string file = Game.Citadel(gameDir, "resource", "localization", "citadel_gc_hero_names", "citadel_gc_hero_names_english.txt");
		Dictionary<string, string> names = new Dictionary<string, string>();
		if (File.Exists(file))
		{
			foreach (Match m in Regex.Matches(File.ReadAllText(file), "\"(hero_[a-z0-9_]+):n\"\\s+\"([^\"]+)\""))
			{
				names.TryAdd(m.Groups[1].Value, m.Groups[2].Value);
			}
		}
		return names;
	}

	/// <summary>Names (as glTF material extras carry them) of the model's materials the hero color mod recolors.</summary>
	private static Dictionary<string, double> TintedMaterials(string glb, Package pak, HashSet<string> tintedTextures)
	{
		Dictionary<string, double> result = new Dictionary<string, double>();
		using JsonDocument doc = JsonDocument.Parse(GlbJson(glb));
		if (!doc.RootElement.TryGetProperty("materials", out JsonElement materials))
		{
			return result;
		}
		foreach (JsonElement m in materials.EnumerateArray())
		{
			if (!m.TryGetProperty("extras", out JsonElement extras) || !extras.TryGetProperty("vmat", out JsonElement vmat)
				|| !vmat.TryGetProperty("Name", out JsonElement nameEl) || nameEl.GetString() is not string name)
			{
				continue;
			}
			PackageEntry? entry = pak.FindEntry(name + "_c");
			if (entry == null)
			{
				continue;
			}
			pak.ReadEntry(entry, out byte[] data);
			using Resource resource = Formats.Load(data, name);
			if (resource.DataBlock is Material mat && mat.TextureParams.TryGetValue("g_tColor", out string? color)
				&& tintedTextures.Contains(color = color.Replace("resource:", "").Trim('"')) && !result.ContainsKey(name))
			{
				double scale = 0;
				if (pak.FindEntry(color + "_c") is PackageEntry texture)
				{
					pak.ReadEntry(texture, out byte[] vtex);
					scale = Recolor.BrightScaleOf(vtex, color + "_c") ?? 0;
				}
				result[name] = Math.Round(scale, 4);
			}
		}
		return result;
	}

	private static int Animations(string glb)
	{
		using JsonDocument doc = JsonDocument.Parse(GlbJson(glb));
		return doc.RootElement.TryGetProperty("animations", out JsonElement a) ? a.GetArrayLength() : 0;
	}

	private static byte[] GlbJson(string glb)
	{
		using FileStream fs = File.OpenRead(glb);
		using BinaryReader r = new BinaryReader(fs);
		fs.Position = 12;
		int length = r.ReadInt32();
		r.ReadInt32();
		return r.ReadBytes(length);
	}

	/// <summary>cache/previews/&lt;build id&gt;; folders of older game builds are deleted.</summary>
	private static string BuildDir(string gameDir, string cacheDir)
	{
		string root = Root(cacheDir);
		string build = Game.BuildId(gameDir);
		if (Directory.Exists(root))
		{
			foreach (string old in Directory.GetDirectories(root).Where(d => Path.GetFileName(d) != build))
			{
				try
				{
					Directory.Delete(old, recursive: true);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					// Something (the web view, a virus scanner) still holds a file in it. Old previews are only clutter: try again next time.
				}
			}
		}
		string dir = Path.Combine(root, build);
		Directory.CreateDirectory(dir);
		return dir;
	}

	private static Package OpenPak(string gameDir)
	{
		Package pak = new Package();
		pak.Read(Game.MainPak(gameDir));
		return pak;
	}

	private static byte[] Read(Package pak, string path)
	{
		PackageEntry entry = pak.FindEntry(path) ?? throw new FileNotFoundException("Can't find " + path + " in this Deadlock version. OpenLock needs an update for it.");
		pak.ReadEntry(entry, out byte[] data);
		return data;
	}

	private static void Shrink(string png)
	{
		using SKBitmap? bitmap = SKBitmap.Decode(png);
		if (bitmap == null || Math.Max(bitmap.Width, bitmap.Height) <= MaxTexture)
		{
			return;
		}
		float scale = (float)MaxTexture / Math.Max(bitmap.Width, bitmap.Height);
		SKImageInfo size = new SKImageInfo(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale)));
		using SKBitmap small = bitmap.Resize(size, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
		WritePng(small, png);
	}

	private static void WritePng(SKBitmap bitmap, string path)
	{
		using SKImage image = SKImage.FromBitmap(bitmap);
		using SKData data = image.Encode(SKEncodedImageFormat.Png, 90);
		File.WriteAllBytes(path, data.ToArray());
	}

	/// <summary>Lets VRF's exporter read from OpenLock's ValvePak (VRF itself was built against an older ValvePak).</summary>
	private sealed class PakLoader(Package pak) : IFileLoader
	{
		public Resource? LoadFile(string file)
		{
			PackageEntry? entry = pak.FindEntry(file);
			if (entry == null)
			{
				return null;
			}
			pak.ReadEntry(entry, out byte[] data);
			return Formats.Load(data, file);
		}

		public Resource? LoadFileCompiled(string file)
		{
			return LoadFile(file + "_c");
		}

		public ShaderCollection? LoadShader(string shaderName)
		{
			return null;
		}

		public Stream? GetFileStream(string file)
		{
			PackageEntry? entry = pak.FindEntry(file);
			if (entry == null)
			{
				return null;
			}
			pak.ReadEntry(entry, out byte[] data);
			return new MemoryStream(data);
		}
	}
}
