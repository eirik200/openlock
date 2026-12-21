using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenLock;

public sealed class Installer(string gameDir, string dataDir)
{
	private const int FirstSlot = 50;

	private const int LastSlot = 99;

	private const int HistoryLimit = 12;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
	{
		WriteIndented = true
	};

	public string? SourceDir { get; init; }

	private string StatePath => Path.Combine(dataDir, "state.json");

	private string HistoryDir => Path.Combine(dataDir, "history");

	public string CacheDir => Path.Combine(dataDir, "cache");

	private string AddonsDir => Game.Addons(gameDir);

	private string PrevStatePath => StatePath + ".prev";

	/// <summary>Set when state.json was unreadable and had to be set aside; shown once to the player (see <see cref="TakeNotice"/>).</summary>
	private static string? stateNotice;

	public static string? TakeNotice()
	{
		return Interlocked.Exchange(ref stateNotice, null);
	}

	public State Load()
	{
		if (!File.Exists(StatePath))
		{
			return new State();
		}
		try
		{
			return Read(StatePath);
		}
		catch (JsonException)
		{
			return Recover();
		}
	}

	private static State Read(string path)
	{
		return JsonSerializer.Deserialize<State>(File.ReadAllText(path)) ?? throw new JsonException("state is empty");
	}

	/// <summary>
	/// state.json is corrupt: keep the bad file as state.json.bad and carry on from the last good copy (state.json.prev),
	/// or from nothing. Ownership is checked by file hash everywhere, so a stale or empty state can only make OpenLock
	/// leave more files alone (they count as other mods), never touch a file that isn't its own.
	/// </summary>
	private State Recover()
	{
		File.Copy(StatePath, StatePath + ".bad", overwrite: true);
		State state;
		string message;
		try
		{
			state = Read(PrevStatePath);
			message = "OpenLock's record of its mods (state.json) was damaged. It went back to the last good copy; the damaged file is kept as state.json.bad.";
		}
		catch (Exception ex) when (ex is JsonException or IOException)
		{
			state = new State();
			message = "OpenLock's record of its mods (state.json) was damaged and has been reset; the damaged file is kept as state.json.bad. Mod files OpenLock installed before are now treated as other mods and left alone.";
		}
		Commit(state);
		Interlocked.Exchange(ref stateNotice, message);
		return state;
	}

	private void Save(State s)
	{
		Directory.CreateDirectory(dataDir);
		if (File.Exists(StatePath))
		{
			File.Copy(StatePath, PrevStatePath, overwrite: true);
		}
		Commit(s);
	}

	/// <summary>Writes state.json through a temp file, so a crash mid-write leaves the old file whole.</summary>
	private void Commit(State s)
	{
		Directory.CreateDirectory(dataDir);
		string text = StatePath + ".tmp";
		File.WriteAllText(text, JsonSerializer.Serialize(s, Json));
		File.Move(text, StatePath, overwrite: true);
	}

	/// <summary>The part of a mod's key that changes when the game updates or OpenLock starts building that mod differently.</summary>
	public string KeyStart(string id)
	{
		int recipe = Mods.Recipe(id);
		return $"{Game.BuildId(gameDir)}|{id}{(recipe > 1 ? "." + recipe : "")}|";
	}

	public string KeyFor(string id, SortedDictionary<string, string> options)
	{
		return $"{KeyStart(id)}{string.Join(";", options.Select((KeyValuePair<string, string> kv) => kv.Key + "=" + kv.Value))}";
	}

	public static string Sha256(string path)
	{
		using FileStream source = File.OpenRead(path);
		return Convert.ToHexString(SHA256.HashData(source));
	}

	private bool IsOurs(Installed i)
	{
		string path = Path.Combine(AddonsDir, i.File);
		if (File.Exists(path))
		{
			return Sha256(path) == i.Sha256;
		}
		return false;
	}

	public bool AddonsEnabled()
	{
		return Game.AddonsEnabled(File.ReadAllText(Game.GameInfo(gameDir)));
	}

	public List<PlanStep> Plan(IReadOnlyDictionary<string, Wanted> wanted)
	{
		State state = Load();
		List<PlanStep> list = new List<PlanStep>();
		bool anyOn = false;
		ModDef[] catalog = Mods.Catalog;
		foreach (ModDef modDef in catalog)
		{
			bool num = wanted.TryGetValue(modDef.Id, out Wanted value) && value.On;
			anyOn |= num;
			state.Mods.TryGetValue(modDef.Id, out Installed value2);
			if (num)
			{
				string text = KeyFor(modDef.Id, Mods.Normalize(modDef, value.Options));
				if (value2 == null)
				{
					list.Add(new PlanStep(modDef.Id, modDef.Title, "install", "new slot"));
				}
				else if (value2.Key != text || !IsOurs(value2))
				{
					list.Add(new PlanStep(modDef.Id, modDef.Title, "update", value2.File));
				}
			}
			else if (value2 != null)
			{
				list.Add(new PlanStep(modDef.Id, modDef.Title, "remove", value2.File));
			}
		}
		// Any mod that is wanted on needs the addons folder switched on, even if its files are already up to date
		// (Steam's "Verify integrity" resets gameinfo.gi without touching the mods).
		if (anyOn && !AddonsEnabled())
		{
			HashSet<string> ours = state.Mods.Values.Select((Installed m) => m.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
			int num2 = (Directory.Exists(AddonsDir) ? Directory.GetFiles(AddonsDir, "*.vpk").Select(Path.GetFileName).Count((string f) => !ours.Contains(f)) : 0);
			string title = "Switch on the addons folder in gameinfo.gi" + ((num2 > 0) ? $". This also turns on the {num2} other mod file{((num2 == 1) ? "" : "s")} already in that folder" : "");
			list.Add(new PlanStep("", title, "patch", "gameinfo.gi"));
		}
		return list;
	}

	public async Task Apply(IReadOnlyDictionary<string, Wanted> wanted, HttpClient http, Action<string> progress)
	{
		List<PlanStep> steps = Plan(wanted);
		if (steps.Count == 0)
		{
			return;
		}
		State state = Load();
		Snapshot(state, "apply");
		Directory.CreateDirectory(AddonsDir);
		using BuildContext ctx = new BuildContext(SourceDir ?? gameDir, CacheDir, http, progress);
		foreach (PlanStep item in steps.Where((PlanStep s) =>
		{
			switch (s.Action)
			{
			case "install":
			case "update":
			case "remove":
				return true;
			default:
				return false;
			}
		}))
		{
			ModDef def = Mods.Def(item.ModId);
			state.Mods.TryGetValue(def.Id, out Installed have);
			if (item.Action == "remove")
			{
				progress("Removing " + def.Title);
				DeleteOurs(have);
				state.Mods.Remove(def.Id);
				Save(state);
				continue;
			}
			progress("Building " + def.Title);
			SortedDictionary<string, string> options = Mods.Normalize(def, wanted[def.Id].Options);
			byte[] array = await Mods.Build(def.Id, options, ctx);
			string text = ((have != null && (IsOurs(have) || !File.Exists(Path.Combine(AddonsDir, have.File)))) ? have.File : FreeSlot(state));
			WriteAtomic(Path.Combine(AddonsDir, text), array);
			state.Mods[def.Id] = new Installed(text, Convert.ToHexString(SHA256.HashData(array)), KeyFor(def.Id, options), options);
			Save(state);
			have = null;
		}
		if (steps.Any((PlanStep s) => s.Action == "patch"))
		{
			EnableAddons();
		}
		progress("Done");
	}

	private string FreeSlot(State state)
	{
		HashSet<string> hashSet = state.Mods.Values.Select((Installed m) => m.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
		for (int num = 50; num <= 99; num++)
		{
			string text = $"pak{num:00}_dir.vpk";
			if (!hashSet.Contains(text) && !File.Exists(Path.Combine(AddonsDir, text)))
			{
				return text;
			}
		}
		throw new IOException($"No free slot between pak{50} and pak{99} in the addons folder. Delete some mod files from that folder and try again.");
	}

	private void DeleteOurs(Installed i)
	{
		string path = Path.Combine(AddonsDir, i.File);
		if (!File.Exists(path))
		{
			return;
		}
		if (Sha256(path) != i.Sha256)
		{
			throw new IOException(i.File + " was changed by something else, so OpenLock won't delete it. Remove it yourself if you don't need it.");
		}
		try
		{
			File.Delete(path);
		}
		catch (IOException ex)
		{
			throw new IOException($"Can't delete {i.File}. Close Deadlock and try again. ({ex.Message})");
		}
	}

	private static void WriteAtomic(string path, byte[] bytes)
	{
		string text = path + ".openlock-tmp";
		File.WriteAllBytes(text, bytes);
		try
		{
			File.Move(text, path, overwrite: true);
		}
		catch (IOException ex)
		{
			File.Delete(text);
			throw new IOException($"Can't write {Path.GetFileName(path)}. Close Deadlock and try again. ({ex.Message})");
		}
	}

	private void EnableAddons()
	{
		string text = Game.GameInfo(gameDir);
		string text2 = File.ReadAllText(text);
		string text3 = Game.EnableAddons(text2);
		if (!(text3 == text2))
		{
			File.Copy(text, text + ".openlock-backup", overwrite: true);
			File.WriteAllText(text, text3);
		}
	}

	public void RemoveAll(Action<string> progress)
	{
		State state = Load();
		if (state.Mods.Count == 0)
		{
			return;
		}
		Snapshot(state, "remove all");
		foreach (var (text2, i) in state.Mods.ToList())
		{
			progress("Removing " + Mods.Def(text2).Title);
			DeleteOurs(i);
			state.Mods.Remove(text2);
			Save(state);
		}
	}

	private void Snapshot(State state, string reason)
	{
		string text = Path.Combine(HistoryDir, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
		Directory.CreateDirectory(text);
		foreach (Installed item in state.Mods.Values.Where(IsOurs))
		{
			File.Copy(Path.Combine(AddonsDir, item.File), Path.Combine(text, item.File));
		}
		File.WriteAllText(Path.Combine(text, "state.json"), JsonSerializer.Serialize(state, Json));
		File.WriteAllText(Path.Combine(text, "reason.txt"), reason);
		foreach (string item2 in History().Skip(12))
		{
			Directory.Delete(item2, recursive: true);
		}
	}

	public List<string> History()
	{
		if (!Directory.Exists(HistoryDir))
		{
			return new List<string>();
		}
		return Directory.GetDirectories(HistoryDir).OrderDescending().ToList();
	}

	public string? LastChange()
	{
		return (from d in History()
			select Path.Combine(d, "reason.txt")).Where(File.Exists).Select(File.ReadAllText).FirstOrDefault();
	}

	public void Undo(Action<string> progress)
	{
		string text = History().FirstOrDefault() ?? throw new InvalidOperationException("Nothing to undo.");
		State state = JsonSerializer.Deserialize<State>(File.ReadAllText(Path.Combine(text, "state.json"))) ?? new State();
		State state2 = Load();
		progress("Undoing last change");
		foreach (var (key, i) in state2.Mods.ToList())
		{
			DeleteOurs(i);
			state2.Mods.Remove(key);
			Save(state2);
		}
		Directory.CreateDirectory(AddonsDir);
		foreach (var (key, installed) in state.Mods)
		{
			string text2 = Path.Combine(text, installed.File);
			if (File.Exists(text2))
			{
				string text3 = Path.Combine(AddonsDir, installed.File);
				if (File.Exists(text3))
				{
					throw new IOException(installed.File + " is now used by another mod, so OpenLock can't put its old file back. Remove or move the other mod, then undo again.");
				}
				File.Copy(text2, text3);
				state2.Mods[key] = installed;
				Save(state2);
			}
		}
		Directory.Delete(text, recursive: true);
	}
}
