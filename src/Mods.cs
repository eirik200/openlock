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
		new ModDef("vindicta_scope", "Vindicta scope", "Visuals", "Clean scope without the black border and extra lines.", "gamebanana", new Option[1]
		{
			new Option("variant", "Parts", "choice", "scope", new Choice[3]
			{
				new Choice("scope", "Scope only"),
				new Choice("circle_scope", "Scope + charge circle moved"),
				new Choice("all", "Scope + charge circle + louder charge sound")
			})
		}, "Cleaner Vindicta Scope by NickyNoo", "https://gamebanana.com/mods/672151"),
		new ModDef("no_shake", "No screen shake", "Visuals", "Removes camera shake from abilities, ultimates and boss deaths.", "gamebanana", Array.Empty<Option>(), "NoCameraShake by Null .", "https://gamebanana.com/mods/735742"),
		new ModDef("hit_sounds", "Hit sounds", "Sounds", "Your hits play these. Getting hit doesn't.", "generated", new Option[2]
		{
			Sound("body", "Body shot", "clink"),
			Sound("head", "Headshot", "glass")
		}),
		new ModDef("level_up", "Level up", "Sounds", "Plays when you get an ability point.", "generated", new Option[1] { Sound("sound", "Sound", "chime") }),
		new ModDef("wall_jump", "Wall jump", "Sounds", "Plays on every wall jump.", "generated", new Option[1] { Sound("sound", "Sound", "pop") }),
		new ModDef("wood_crates", "Wooden crates", "Sounds", "Plays when a wooden crate breaks.", "generated", new Option[1] { Sound("sound", "Sound", "wood") }),
		new ModDef("heavy_crates", "Heavy crates", "Sounds", "Plays when a charged melee breaks a heavy crate.", "generated", new Option[1] { Sound("sound", "Sound", "thud") }),
		new ModDef("golden_statues", "Golden statues", "Sounds", "Plays when you break a golden statue.", "generated", new Option[1] { Sound("sound", "Sound", "coin") })
	};

	private static readonly string[] SeeThroughFlags = new string[5] { "F_ALPHA_TEST", "F_TRANSLUCENT", "F_ADDITIVE_BLEND", "F_GLASS", "F_ADVANCED_TRANSLUCENCY" };

	public const string UnitStatusStyle = "panorama/styles/unit_status_v2.vcss_c";

	private static Option Color(string key, string label, string def, string? showIf = null)
	{
		return new Option(key, label, "color", def, null, showIf);
	}

	private static Option Sound(string key, string label, string def)
	{
		return new Option(key, label, "sound", def);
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
			return Task.Run(() => Sounds(ctx, new Dictionary<string, string[]>
			{
				[o["body"]] = Numbered("sounds/hit_indicators/damage_send_default_{0:00}.vsnd_c", 6),
				[o["head"]] = Numbered("sounds/hit_indicators/damage_send_crit_{0:00}.vsnd_c", 6)
			}));
		case "level_up":
			return Task.Run(() => Sounds(ctx, new Dictionary<string, string[]> { [o["sound"]] = Numbered("sounds/ui/ui_hud_upgrade_ability_{0:00}.vsnd_c", 4) }));
		case "wall_jump":
			return Task.Run(() => Sounds(ctx, new Dictionary<string, string[]> { [o["sound"]] = Numbered("sounds/player/wall_jump_{0:00}.vsnd_c", 6) }));
		case "wood_crates":
			return Task.Run(() => Sounds(ctx, new Dictionary<string, string[]> { [o["sound"]] = Numbered("sounds/world/breakables/wood/wood_crate_break_{0:00}.vsnd_c", 6) }));
		case "heavy_crates":
			return Task.Run(() => Sounds(ctx, new Dictionary<string, string[]> { [o["sound"]] = Numbered("sounds/world/breakables/tough_crate/tough_crate_break_{0:00}.vsnd_c", 3) }));
		case "golden_statues":
			return Task.Run(() => Sounds(ctx, new Dictionary<string, string[]> { [o["sound"]] =
			[
				.. Numbered("sounds/world/breakables/pottery/ceramic_satue_break_{0:00}.vsnd_c", 6),
				.. Numbered("sounds/world/breakables/pottery/powerup_statue_paper_burst_{0:00}.vsnd_c", 6)
			] }));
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

	public static byte[] HeroColor(BuildContext ctx, Formats.Rgba color, string glow, bool detail)
	{
		ctx.Progress("Reading hero materials");
		(HashSet<string> textures, List<string> materials) = HeroColorTargets(ctx.Pak);
		byte[] solid = Template(ctx).Make(color);
		List<(string, byte[])> files;
		if (detail)
		{
			// Recolor each texture keeping its light and dark detail; any the game stores in another way get the solid color.
			string[] paths = textures.Order().ToArray();
			byte[][] made = new byte[paths.Length][];
			object read = new object();
			int done = 0;
			Parallel.For(0, paths.Length, i =>
			{
				byte[]? original = null;
				lock (read)
				{
					// Some materials name a texture the game doesn't ship; those keep the solid color like before.
					if (ctx.Pak.FindEntry(paths[i] + "_c") != null)
					{
						original = ctx.Read(paths[i] + "_c");
					}
				}
				made[i] = (original == null ? null : Recolor.Texture(original, paths[i] + "_c", color)) ?? solid;
				int n = Interlocked.Increment(ref done);
				if (n % 25 == 0 || n == paths.Length)
				{
					lock (read)
					{
						ctx.Progress($"Coloring hero textures ({n} of {paths.Length})");
					}
				}
			});
			files = paths.Select((string t, int i) => (t + "_c", made[i])).ToList();
		}
		else
		{
			ctx.Progress($"Coloring {textures.Count} hero textures");
			files = textures.Order().Select((string t) => (t + "_c", solid)).ToList();
		}
		double scale = GlowScale(glow);
		if (scale > 0)
		{
			ctx.Progress($"Adding glow to {materials.Count} hero materials");
			Dictionary<string, long> ints = new Dictionary<string, long> { ["F_SELF_ILLUM"] = 1 };
			Dictionary<string, double> floats = new Dictionary<string, double>
			{
				["g_flSelfIllumScale1"] = scale,
				["g_flSelfIllumAlbedoFactor1"] = 1.0
			};
			Dictionary<string, double[]> vectors = new Dictionary<string, double[]> { ["g_vSelfIllumTint1"] = new double[4] { 1.0, 1.0, 1.0, 0.0 } };
			foreach (string m in materials.Order())
			{
				files.Add((m, Formats.SetMaterialParams(ctx.Read(m), m, ints, floats, vectors)));
			}
		}
		return Pack(files);
	}

	/// <summary>
	/// What the hero color mod changes: every g_tColor texture of a hero material, minus textures that
	/// any see-through material (hair, glass) also uses (paths without "_c"), and the hero materials
	/// (vmat_c paths) that use one of those textures.
	/// </summary>
	public static (HashSet<string> Textures, List<string> Materials) HeroColorTargets(Package pak)
	{
		HashSet<string> hashSet = new HashSet<string>();
		HashSet<string> hashSet2 = new HashSet<string>();
		List<(string Material, string Texture)> uses = new List<(string, string)>();
		foreach (PackageEntry item in pak.Entries["vmat_c"])
		{
			string fullPath = item.GetFullPath();
			if (!fullPath.StartsWith("models/heroes", StringComparison.Ordinal))
			{
				continue;
			}
			pak.ReadEntry(item, out byte[] output);
			using Resource resource = Formats.Load(output, fullPath);
			Block dataBlock = resource.DataBlock;
			Material mat = dataBlock as Material;
			if (mat == null || !mat.TextureParams.TryGetValue("g_tColor", out string value))
			{
				continue;
			}
			value = value.Replace("resource:", "").Trim('"');
			if (value.StartsWith("models/heroes", StringComparison.Ordinal))
			{
				bool seeThrough = SeeThroughFlags.Any((string f) => mat.IntParams.TryGetValue(f, out var value2) && value2 != 0);
				(seeThrough ? hashSet2 : hashSet).Add(value);
				if (!seeThrough)
				{
					uses.Add((fullPath, value));
				}
			}
		}
		hashSet.ExceptWith(hashSet2);
		if (hashSet.Count == 0)
		{
			throw new InvalidDataException("Found no hero color textures; the game changed and OpenLock needs an update.");
		}
		return (hashSet, uses.Where(u => hashSet.Contains(u.Texture)).Select(u => u.Material).Distinct().ToList());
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

	public static byte[] Sounds(BuildContext ctx, Dictionary<string, string[]> map)
	{
		List<(string, byte[])> list = new List<(string, byte[])>();
		foreach (var (id, paths) in map)
		{
			short[] pcm = Synth.Get(id).Render();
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
