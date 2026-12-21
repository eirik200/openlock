using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;

namespace OpenLock;

public static class Mods
{
	private sealed record GbFile(int _idRow, string _sFile, long _nFilesize, long _tsDateAdded, string? _sDescription, string _sDownloadUrl);

	private sealed record GbMod(GbFile[]? _aFiles);

	public static readonly ModDef[] Catalog = new ModDef[13]
	{
		new ModDef("hero_color", "Hero color", "Colors", "One color on every hero model, so heroes stand out from the map.", "generated", new Option[3]
		{
			Color("color", "Color", "#00E5FF"),
			new Option("look", "Look", "choice", "detail", new Choice[2]
			{
				new Choice("detail", "Keep the model's detail"),
				new Choice("flat", "One flat color")
			}),
			new Option("glow", "Glow", "choice", "soft", new Choice[3]
			{
				new Choice("off", "None, lit by the map"),
				new Choice("soft", "Soft"),
				new Choice("strong", "Strong")
			})
		}, null, null, "Hair, glass and other see-through parts keep their normal look."),
		new ModDef("soul_orbs", "Soul orbs", "Colors", "Soul orbs in one color, or one color per team.", "generated", new Option[3]
		{
			Color("color", "Orb color", "#FF2BD6"),
			new Option("perTeam", "Different color for enemy orbs", "toggle", "false"),
			Color("enemy", "Enemy orb color", "#FF8A00", "perTeam")
		}, null, null, "Changes the orb itself; its glow trail keeps the game's colors."),
		new ModDef("health_bars", "Health bars", "Colors", "Your colors for ally and enemy health bars above their heads.", "generated", new Option[2]
		{
			Color("ally", "Ally", "#3CFF6B"),
			Color("enemy", "Enemy", "#FF3B3B")
		}),
		new ModDef("map_textures", "Map textures", "Visuals", "Simple, flat surfaces with less visual noise. Also helps FPS.", "gamebanana", new Option[1]
		{
			new Option("variant", "Style", "choice", "classic", new Choice[2]
			{
				new Choice("classic", "Classic colors"),
				new Choice("vibrant", "Vibrant colors")
			})
		}, "Potato Lock by abuzitin2000", "https://gamebanana.com/mods/692484"),
		new ModDef("sky", "Night sky", "Visuals", "A starry aurora sky over the city.", "gamebanana", new Option[1]
		{
			new Option("variant", "Version", "choice", "animated", new Choice[2]
			{
				new Choice("animated", "Animated (150 MB download)"),
				new Choice("static", "Still (9 MB, older)")
			})
		}, "Aurora Night Sky by credible0844", "https://gamebanana.com/mods/708938"),
		new ModDef("vindicta_scope", "Vindicta scope", "Visuals", "A plain thin cross instead of the spike, curves and smudged edge.", "gamebanana", new Option[1]
		{
			new Option("variant", "Parts", "choice", "scope", new Choice[3]
			{
				new Choice("scope", "Clean scope"),
				new Choice("circle_scope", "Clean scope, charge circle bottom left"),
				new Choice("all", "Clean scope, circle bottom left, louder sound")
			})
		}, "Cleaner Vindicta Scope by NickyNoo", "https://gamebanana.com/mods/672151"),
		new ModDef("no_shake", "No screen shake", "Visuals", "Removes camera shake from abilities, ultimates and boss deaths.", "gamebanana", Array.Empty<Option>(), "NoCameraShake by Null .", "https://gamebanana.com/mods/735742"),
		new ModDef("hit_sounds", "Hit sounds", "Sounds", "Your hits play these. Getting hit doesn't.", "generated", [.. Sound("body", "Body shot", "clink"), .. Sound("head", "Headshot", "glass")]),
		new ModDef("level_up", "Level up", "Sounds", "Plays when you get an ability point.", "generated", Sound("sound", "Sound", "chime")),
		new ModDef("wall_jump", "Wall jump", "Sounds", "Plays on every wall jump.", "generated", Sound("sound", "Sound", "pop", "loud")),
		new ModDef("wood_crates", "Wooden crates", "Sounds", "Plays when a wooden crate breaks.", "generated", Sound("sound", "Sound", "wood")),
		new ModDef("heavy_crates", "Heavy crates", "Sounds", "Plays when a charged melee breaks a heavy crate.", "generated", Sound("sound", "Sound", "thud")),
		new ModDef("golden_statues", "Golden statues", "Sounds", "Plays when you break a golden statue.", "generated", Sound("sound", "Sound", "coin"))
	};

	private static readonly string[] SeeThroughFlags = new string[5] { "F_ALPHA_TEST", "F_TRANSLUCENT", "F_ADDITIVE_BLEND", "F_GLASS", "F_ADVANCED_TRANSLUCENCY" };

	public const string UnitStatusStyle = "panorama/styles/unit_status_v2.vcss_c";

	private static Option Color(string key, string label, string def, string? showIf = null)
	{
		return new Option(key, label, "color", def, null, showIf);
	}

	/// <summary>A sound picker and how loud that sound is in the game (key + "Volume").</summary>
	private static Option[] Sound(string key, string label, string def, string volume = "normal")
	{
		return
		[
			new Option(key, label, "sound", def),
			new Option(key + "Volume", label + " volume in the game", "choice", volume, [new Choice("quiet", "Quiet"), new Choice("normal", "Normal"), new Choice("loud", "Loud")])
		];
	}

	public static ModDef Def(string id)
	{
		return Catalog.FirstOrDefault((ModDef m) => m.Id == id) ?? throw new ArgumentException("Unknown mod: " + id);
	}

	public static SortedDictionary<string, string> Normalize(ModDef def, IReadOnlyDictionary<string, string>? opts)
	{
		SortedDictionary<string, string> sortedDictionary = new SortedDictionary<string, string>();
		Option[] options = def.Options;
		foreach (Option option in options)
		{
			string v = ((opts != null && opts.TryGetValue(option.Key, out string value)) ? value : option.Default);
			SortedDictionary<string, string> sortedDictionary2 = sortedDictionary;
			string key = option.Key;
			sortedDictionary2[key] = option.Kind switch
			{
				"color" => Formats.Rgba.Parse(v).Hex, 
				"sound" => Synth.Get(v).Id, 
				"toggle" => (v == "true") ? "true" : "false", 
				"choice" => option.Choices.Any((Choice c) => c.Id == v) ? v : option.Default, 
				_ => v, 
			};
		}
		return sortedDictionary;
	}

	public static Task<byte[]> Build(string id, IReadOnlyDictionary<string, string> o, BuildContext ctx)
	{
		switch (id)
		{
		case "hero_color":
			return Task.Run(() => HeroColor(ctx, Formats.Rgba.Parse(o["color"]), o["glow"], o["look"] != "flat"));
		case "soul_orbs":
			return Task.Run(() => SoulOrbs(ctx, Formats.Rgba.Parse(o["color"]), Formats.Rgba.Parse((o["perTeam"] == "true") ? o["enemy"] : o["color"])));
		case "health_bars":
			return Task.Run(() => HealthBars(ctx, Formats.Rgba.Parse(o["ally"]), Formats.Rgba.Parse(o["enemy"])));
		case "hit_sounds":
			return Task.Run(() => Sounds(ctx,
				(o["body"], o["bodyVolume"], Numbered("sounds/hit_indicators/damage_send_default_{0:00}.vsnd_c", 6)),
				(o["head"], o["headVolume"], Numbered("sounds/hit_indicators/damage_send_crit_{0:00}.vsnd_c", 6))));
		case "level_up":
			return Task.Run(() => Sounds(ctx, (o["sound"], o["soundVolume"], Numbered("sounds/ui/ui_hud_upgrade_ability_{0:00}.vsnd_c", 4))));
		case "wall_jump":
			return Task.Run(() => Sounds(ctx, (o["sound"], o["soundVolume"], Numbered("sounds/player/wall_jump_{0:00}.vsnd_c", 6))));
		case "wood_crates":
			return Task.Run(() => Sounds(ctx, (o["sound"], o["soundVolume"], Numbered("sounds/world/breakables/wood/wood_crate_break_{0:00}.vsnd_c", 6))));
		case "heavy_crates":
			return Task.Run(() => Sounds(ctx, (o["sound"], o["soundVolume"], Numbered("sounds/world/breakables/tough_crate/tough_crate_break_{0:00}.vsnd_c", 3))));
		case "golden_statues":
			return Task.Run(() => Sounds(ctx, (o["sound"], o["soundVolume"],
			[
				.. Numbered("sounds/world/breakables/pottery/ceramic_satue_break_{0:00}.vsnd_c", 6),
				.. Numbered("sounds/world/breakables/pottery/powerup_statue_paper_burst_{0:00}.vsnd_c", 6)
			])));
		case "map_textures":
			return GameBanana(ctx, 692484, (o["variant"] == "vibrant") ? "Vibrant Colors" : "Classic Colors");
		case "sky":
			return GameBanana(ctx, 708938, (o["variant"] == "animated") ? "^Animated" : "Static");
		case "vindicta_scope":
			return GameBanana(ctx, 672151, o["variant"] switch
			{
				"circle_scope" => "^Circle and Scope$",
				"all" => "^Scope, Sound, and Circle$",
				_ => "^Scope only$",
			});
		case "no_shake":
			return GameBanana(ctx, 735742, ".*");
		default:
			throw new ArgumentException("Unknown mod: " + id);
		}
	}

	private static string[] Numbered(string pattern, int count)
	{
		return (from i in Enumerable.Range(1, count)
			select string.Format(pattern, i)).ToArray();
	}

	private static byte[] Pack(IEnumerable<(string Path, byte[] Data)> files)
	{
		using Package package = new Package();
		foreach (var (filePath, fileData) in files)
		{
			package.AddFile(filePath, fileData);
		}
		using MemoryStream memoryStream = new MemoryStream();
		package.Write(memoryStream);
		return memoryStream.ToArray();
	}

	private static Formats.SolidTexture Template(BuildContext ctx)
	{
		return new Formats.SolidTexture(ctx.Read(ResolveTexture(ctx, "materials/default/default_color", "materials/default/default_color_tga_")));
	}

	private static string ResolveTexture(BuildContext ctx, string what, string prefix)
	{
		return ((from x in ctx.Pak.Entries["vtex_c"]
			where x.GetFullPath().StartsWith(prefix, StringComparison.Ordinal)
			orderby x.TotalLength
			select x).FirstOrDefault() ?? throw new FileNotFoundException("Can't find " + what + " in the game files. The game changed and OpenLock needs an update.")).GetFullPath();
	}

	/// <summary>How strongly a recolored hero lights itself (self-illumination), so it reads in dark spots too.</summary>
	public static double GlowScale(string glow)
	{
		return glow switch
		{
			"soft" => 0.4,
			"strong" => 0.85,
			_ => 0.0,
		};
	}

	/// <summary>
	/// Goes up when OpenLock builds a mod differently from before, so an installed copy from an older OpenLock is
	/// offered a rebuild. 1 for mods that never changed.
	/// </summary>
	public static int Recipe(string id)
	{
		return id == "hero_color" ? 2 : 1;
	}

	public static byte[] HeroColor(BuildContext ctx, Formats.Rgba color, string glow, bool detail)
	{
		ctx.Progress("Reading hero materials");
		HeroTargets targets = HeroColorTargets(ctx.Pak);
		byte[] solid = Template(ctx).Make(color);
		List<(string, byte[])> files = new List<(string, byte[])>();
		if (detail)
		{
			// Recolor each texture keeping its light and dark detail; any the game stores in another way get the solid color.
			files.AddRange(Convert(ctx, targets.Textures, "Coloring hero textures", (data, path) => Recolor.Texture(data, path, color) ?? solid, solid));
		}
		else
		{
			ctx.Progress($"Coloring {targets.Textures.Count} hero textures");
			files.AddRange(targets.Textures.Order().Select((string t) => (t + "_c", solid)));
		}
		// Shiny prints would show on top of the color; a file that is already matte stays the game's own.
		files.AddRange(Convert(ctx, targets.Surfaces, "Evening out shiny parts", Recolor.Matte, null));

		ctx.Progress($"Setting up {targets.Materials.Count} hero materials");
		// The game turns some parts paler, darker or another tint; neutral values let the chosen color through as it is.
		Dictionary<string, long> ints = new Dictionary<string, long>();
		Dictionary<string, double> floats = new Dictionary<string, double>();
		Dictionary<string, double[]> vectors = new Dictionary<string, double[]>
		{
			["g_vAlbedoContrastSaturationBrightness1"] = [1.0, 1.0, 1.0, 0.0],
			["g_vColorTint1"] = [1.0, 1.0, 1.0, 0.0]
		};
		double scale = GlowScale(glow);
		if (scale > 0)
		{
			ints["F_SELF_ILLUM"] = 1;
			floats["g_flSelfIllumScale1"] = scale;
			floats["g_flSelfIllumAlbedoFactor1"] = 1.0;
			vectors["g_vSelfIllumTint1"] = [1.0, 1.0, 1.0, 0.0];
			vectors["g_vSelfIllumFresnelMaskTint1"] = [1.0, 1.0, 1.0, 0.0];
			// A part's own mask limits which spots may glow (1% of Calico's body); the game's all-white one lets all of it glow.
			byte[] white = ctx.Read(targets.WhiteMask + "_c");
			files.AddRange(targets.Masks.Order().Select((string m) => (m + "_c", white)));
		}
		foreach (string m in targets.Materials.Order())
		{
			files.Add((m, Formats.SetMaterialParams(ctx.Read(m), m, ints, floats, vectors)));
		}
		return Pack(files);
	}

	/// <summary>Runs <paramref name="make"/> over game files in parallel. A file the game doesn't ship becomes <paramref name="missing"/>; a null result is left out.</summary>
	private static IEnumerable<(string, byte[])> Convert(BuildContext ctx, IEnumerable<string> textures, string what, Func<byte[], string, byte[]?> make, byte[]? missing)
	{
		string[] paths = textures.Order().Select((string t) => t + "_c").ToArray();
		byte[]?[] made = new byte[paths.Length][];
		object read = new object();
		int done = 0;
		Parallel.For(0, paths.Length, i =>
		{
			byte[]? original = null;
			lock (read)
			{
				if (ctx.Pak.FindEntry(paths[i]) != null)
				{
					original = ctx.Read(paths[i]);
				}
			}
			made[i] = original == null ? missing : make(original, paths[i]);
			int n = Interlocked.Increment(ref done);
			if (n % 25 == 0 || n == paths.Length)
			{
				lock (read)
				{
					ctx.Progress($"{what} ({n} of {paths.Length})");
				}
			}
		});
		return paths.Zip(made).Where(p => p.Second != null).Select(p => (p.First, p.Second!));
	}

	/// <summary>
	/// What the hero color mod changes. Textures, Masks and Surfaces are paths without "_c": color textures, glow masks, and
	/// normal + roughness textures. Materials are vmat_c paths. WhiteMask is the game's own all-white mask.
	/// </summary>
	public sealed record HeroTargets(HashSet<string> Textures, List<string> Materials, HashSet<string> Masks, HashSet<string> Surfaces, string WhiteMask);

	/// <summary>
	/// Every g_tColor texture of a hero material, minus textures that any see-through material (hair, glass) also uses,
	/// and the hero materials that use one of those textures. Their glow masks and surface textures come along unless a
	/// material outside that list uses the same file.
	/// </summary>
	public static HeroTargets HeroColorTargets(Package pak)
	{
		HashSet<string> solid = new HashSet<string>();
		HashSet<string> seeThrough = new HashSet<string>();
		List<(string Material, Dictionary<string, string> Textures, bool SeeThrough)> all = new List<(string, Dictionary<string, string>, bool)>();
		foreach (PackageEntry item in pak.Entries["vmat_c"])
		{
			string fullPath = item.GetFullPath();
			if (!fullPath.StartsWith("models/", StringComparison.Ordinal))
			{
				continue;
			}
			pak.ReadEntry(item, out byte[] output);
			using Resource resource = Formats.Load(output, fullPath);
			if (resource.DataBlock is not Material mat)
			{
				continue;
			}
			Dictionary<string, string> used = mat.TextureParams.ToDictionary(p => p.Key, p => p.Value.Replace("resource:", "").Trim('"'));
			bool clear = SeeThroughFlags.Any((string f) => mat.IntParams.TryGetValue(f, out var value) && value != 0);
			all.Add((fullPath, used, clear));
			if (fullPath.StartsWith("models/heroes", StringComparison.Ordinal) && used.TryGetValue("g_tColor", out string? color) && color.StartsWith("models/heroes", StringComparison.Ordinal))
			{
				(clear ? seeThrough : solid).Add(color);
			}
		}
		solid.ExceptWith(seeThrough);
		if (solid.Count == 0)
		{
			throw new InvalidDataException("Found no hero color textures; the game changed and OpenLock needs an update.");
		}
		var ours = all.ToLookup(m => m.Material.StartsWith("models/heroes", StringComparison.Ordinal) && !m.SeeThrough && m.Textures.TryGetValue("g_tColor", out string? c) && solid.Contains(c));
		HashSet<string> others = ours[false].SelectMany(m => m.Textures.Values).ToHashSet();
		HashSet<string> Own(string param) => ours[true].Select(m => m.Textures.GetValueOrDefault(param, "")).Where(t => t.StartsWith("models/heroes", StringComparison.Ordinal) && !others.Contains(t)).ToHashSet();
		string white = ours[true].Select(m => m.Textures.GetValueOrDefault("g_tSelfIllumMask", "")).Where(t => t.StartsWith("materials/default/default_mask", StringComparison.Ordinal))
			.GroupBy(t => t).MaxBy(g => g.Count())?.Key ?? throw new InvalidDataException("Can't find the game's default glow mask. The game changed and OpenLock needs an update.");
		return new HeroTargets(solid, ours[true].Select(m => m.Material).ToList(), Own("g_tSelfIllumMask"), Own("g_tNormalRoughness"), white);
	}

	public static byte[] SoulOrbs(BuildContext ctx, Formats.Rgba orb, Formats.Rgba enemy)
	{
		(string, Formats.Rgba)[] array = new (string, Formats.Rgba)[2]
		{
			("materials/models/particle/generic_soul_orb.vmat_c", orb),
			("materials/models/particle/generic_soul_orb_enemy.vmat_c", enemy)
		};
		Formats.SolidTexture solidTexture = Template(ctx);
		List<(string, byte[])> list = new List<(string, byte[])>();
		(string, Formats.Rgba)[] array2 = array;
		for (int i = 0; i < array2.Length; i++)
		{
			var (text, c) = array2[i];
			using Resource resource = Formats.Load(ctx.Read(text), text);
			if (!((Material)resource.DataBlock).TextureParams.TryGetValue("g_tColor", out string value))
			{
				throw new InvalidDataException("Can't find the color texture for " + text + ". The game changed and OpenLock needs an update.");
			}
			list.Add((value.Replace("resource:", "").Trim('"') + "_c", solidTexture.Make(c)));
		}
		return Pack(list);
	}

	public static byte[] HealthBars(BuildContext ctx, Formats.Rgba ally, Formats.Rgba enemy)
	{
		byte[] item = Formats.SetStyleDefines(ctx.Read(UnitStatusStyle), new Dictionary<string, string>
		{
			["TeamFriendColor"] = ally.Hex,
			["TeamEnemyColor"] = enemy.Hex
		});
		return Pack([(UnitStatusStyle, item)]);
	}

	public static byte[] Sounds(BuildContext ctx, params (string Id, string Volume, string[] Paths)[] sounds)
	{
		List<(string, byte[])> list = new List<(string, byte[])>();
		foreach (var (id, volume, paths) in sounds)
		{
			short[] pcm = Synth.Get(id).Render(Synth.Level(volume));
			foreach (string path in paths)
			{
				list.Add((path, Formats.MakeSound(ctx.Read(path), pcm, Synth.Rate)));
			}
		}
		return Pack(list);
	}

	private static async Task<byte[]> GameBanana(BuildContext ctx, int modId, string describes)
	{
		ctx.Progress($"Looking up GameBanana mod {modId}");
		GbMod gbMod = (await ctx.Http.GetFromJsonAsync<GbMod>($"https://gamebanana.com/apiv11/Mod/{modId}?_csvProperties=_aFiles")) ?? throw new InvalidDataException($"GameBanana sent no data for mod {modId}. Check your internet connection and try again.");
		GbFile file = (from f in gbMod._aFiles ?? Array.Empty<GbFile>()
			where Regex.IsMatch(f._sDescription ?? "", describes, RegexOptions.IgnoreCase)
			where !Regex.IsMatch(f._sDescription ?? "", "obsolete|outdated", RegexOptions.IgnoreCase)
			orderby f._tsDateAdded descending
			select f).FirstOrDefault() ?? throw new InvalidDataException($"GameBanana mod {modId} no longer has a file matching \"{describes}\". OpenLock needs an update.");
		if (!file._sFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
		{
			throw new NotSupportedException(file._sFile + " is not a .zip file. OpenLock can only unpack zip files.");
		}
		if (!Uri.TryCreate(file._sDownloadUrl, UriKind.Absolute, out Uri result) || result.Scheme != "https" || !result.Host.EndsWith("gamebanana.com"))
		{
			throw new InvalidDataException("GameBanana gave an unexpected download link: " + file._sDownloadUrl + ". OpenLock only downloads from gamebanana.com.");
		}
		string cached = Path.Combine(ctx.CacheDir, $"gb_{file._idRow}.zip");
		if (!File.Exists(cached))
		{
			Directory.CreateDirectory(ctx.CacheDir);
			await Download(ctx, result, cached, file._sFile, file._nFilesize);
		}
		using ZipArchive zip = ZipFile.OpenRead(cached);
		List<ZipArchiveEntry> list = zip.Entries.Where((ZipArchiveEntry z) => z.FullName.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase)).ToList();
		if (list.Count != 1)
		{
			throw new InvalidDataException($"{file._sFile} has {list.Count} VPK files. OpenLock can only install a mod with exactly one.");
		}
		using Stream s = list[0].Open();
		using MemoryStream ms = new MemoryStream();
		await s.CopyToAsync(ms);
		byte[] array = ms.ToArray();
		using Package package = new Package();
		package.SetFileName("check_dir.vpk");
		package.Read(new MemoryStream(array));
		return array;
	}

	private static async Task Download(BuildContext ctx, Uri url, string target, string name, long size)
	{
		using HttpResponseMessage resp = await ctx.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
		resp.EnsureSuccessStatusCode();
		string tmp = target + ".part";
		await using (Stream src = await resp.Content.ReadAsStreamAsync())
		{
			await using FileStream dst = File.Create(tmp);
			byte[] buf = new byte[65536];
			long done = 0L;
			long lastReport = 0L;
			while (true)
			{
				int num;
				int n = (num = await src.ReadAsync(buf));
				if (num <= 0)
				{
					break;
				}
				await dst.WriteAsync(buf.AsMemory(0, n));
				done += n;
				if (done - lastReport > 2000000 || done == size)
				{
					lastReport = done;
					ctx.Progress((size > 0) ? $"Downloading {name}: {done * 100 / size}%" : $"Downloading {name}: {done / 1000000} MB");
				}
			}
		}
		File.Move(tmp, target, overwrite: true);
	}
}
