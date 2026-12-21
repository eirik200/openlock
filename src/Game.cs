using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OpenLock;

public static class Game
{
	private static readonly Regex AddonsLine = new Regex("^[ \\t]*Game[ \\t]+citadel/addons[ \\t]*\\r?$", RegexOptions.Multiline);

	private static readonly Regex CitadelLine = new Regex("^([ \\t]*)Game[ \\t]+citadel[ \\t]*\\r?$", RegexOptions.Multiline);

	public const string AppId = "1422450";

	private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

	/// <summary>Finds Deadlock in the Steam libraries, or returns null.</summary>
	public static string? Find()
	{
		return FindIn(SteamRoots());
	}

	/// <summary>Looks for Deadlock in each Steam folder and in every library its libraryfolders.vdf lists.</summary>
	public static string? FindIn(IEnumerable<string> roots)
	{
		HashSet<string> seen = new HashSet<string>(PathComparer);
		foreach (string root in roots)
		{
			foreach (string library in Libraries(root))
			{
				if (Full(library) is string full && seen.Add(full) && InLibrary(full) is string dir)
				{
					return dir;
				}
			}
		}
		return null;
	}

	/// <summary>The folder itself, then every library path Steam wrote into its libraryfolders.vdf.</summary>
	private static IEnumerable<string> Libraries(string root)
	{
		yield return root;
		foreach (string vdf in new[] { Path.Combine(root, "steamapps", "libraryfolders.vdf"), Path.Combine(root, "config", "libraryfolders.vdf") })
		{
			if (!File.Exists(vdf))
			{
				continue;
			}
			string text;
			try
			{
				text = File.ReadAllText(vdf);
			}
			catch (IOException)
			{
				continue;
			}
			foreach (string library in ParseLibraries(text))
			{
				yield return library;
			}
		}
	}

	/// <summary>Library paths from libraryfolders.vdf: <c>"path" "D:\\SteamLibrary"</c> (current Steam) or <c>"1" "D:\\SteamLibrary"</c> (old Steam).</summary>
	public static IEnumerable<string> ParseLibraries(string vdf)
	{
		foreach (Match item in Regex.Matches(vdf, "^\\s*\"(?:path|\\d+)\"\\s+\"([^\"]+)\"", RegexOptions.Multiline | RegexOptions.IgnoreCase))
		{
			string value = item.Groups[1].Value.Replace("\\\\", "\\");
			if (value.Contains('/') || value.Contains('\\'))
			{
				yield return value;
			}
		}
	}

	/// <summary>Deadlock inside one Steam library (steamapps/common/&lt;installdir&gt;), or null. Steam names the folder in the appmanifest.</summary>
	private static string? InLibrary(string library)
	{
		string apps = Path.Combine(library, "steamapps");
		List<string> names = new List<string>();
		string manifest = Path.Combine(apps, "appmanifest_" + AppId + ".acf");
		if (File.Exists(manifest))
		{
			try
			{
				Match match = Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s+\"([^\"]+)\"");
				if (match.Success)
				{
					names.Add(match.Groups[1].Value);
				}
			}
			catch (IOException)
			{
			}
		}
		names.Add("Deadlock");
		foreach (string name in names)
		{
			string dir = Path.Combine(apps, "common", name);
			if (IsGameDir(dir))
			{
				return Path.GetFullPath(dir);
			}
		}
		return null;
	}

	private static string? Full(string path)
	{
		try
		{
			return Path.GetFullPath(path);
		}
		catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
		{
			return null;
		}
	}

	/// <summary>Places on a drive or mount where people keep a Steam folder or a library.</summary>
	public static IEnumerable<string> DriveCandidates(string root)
	{
		yield return root;
		foreach (string sub in new[] { "SteamLibrary", "Steam", "Games/SteamLibrary", "Games/Steam", "Program Files (x86)/Steam", "Program Files/Steam" })
		{
			yield return Path.Combine(root, sub);
		}
	}

	/// <summary>Where Steam keeps its own files, then the drives it may have been put on.</summary>
	private static IEnumerable<string> SteamRoots()
	{
		if (OperatingSystem.IsWindows())
		{
			return WindowsRoots();
		}
		string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		return LinuxRoots(home, Environment.GetEnvironmentVariable("XDG_DATA_HOME")).Concat(MountedDrives().SelectMany(DriveCandidates));
	}

	[SupportedOSPlatform("windows")]
	private static IEnumerable<string> WindowsRoots()
	{
		foreach (string key in new[] { "HKEY_CURRENT_USER\\Software\\Valve\\Steam", "HKEY_LOCAL_MACHINE\\SOFTWARE\\WOW6432Node\\Valve\\Steam", "HKEY_LOCAL_MACHINE\\SOFTWARE\\Valve\\Steam" })
		{
			if (Registry.GetValue(key, key.StartsWith("HKEY_CURRENT_USER") ? "SteamPath" : "InstallPath", null) is string path && path.Length > 0)
			{
				yield return path;
			}
		}
		foreach (string variable in new[] { "ProgramFiles(x86)", "ProgramFiles" })
		{
			if (Environment.GetEnvironmentVariable(variable) is string programs && programs.Length > 0)
			{
				yield return Path.Combine(programs, "Steam");
			}
		}
		foreach (DriveInfo drive in DriveInfo.GetDrives())
		{
			if ((drive.DriveType == DriveType.Fixed || drive.DriveType == DriveType.Removable) && drive.IsReady)
			{
				foreach (string dir in DriveCandidates(drive.RootDirectory.FullName))
				{
					yield return dir;
				}
			}
		}
	}

	/// <summary>Steam's usual folders on Linux: native, Flatpak, Snap and Steam Deck (all under the home folder).</summary>
	public static IEnumerable<string> LinuxRoots(string home, string? dataHome)
	{
		if (!string.IsNullOrEmpty(dataHome))
		{
			yield return Path.Combine(dataHome, "Steam");
		}
		yield return Path.Combine(home, ".local", "share", "Steam");
		yield return Path.Combine(home, ".steam", "steam");
		yield return Path.Combine(home, ".steam", "root");
		yield return Path.Combine(home, ".steam", "debian-installation");
		string flatpak = Path.Combine(home, ".var", "app", "com.valvesoftware.Steam");
		yield return Path.Combine(flatpak, ".local", "share", "Steam");
		yield return Path.Combine(flatpak, ".steam", "steam");
		yield return Path.Combine(flatpak, ".steam", "root");
		string snap = Path.Combine(home, "snap", "steam", "common");
		yield return Path.Combine(snap, ".local", "share", "Steam");
		yield return Path.Combine(snap, ".steam", "steam");
		foreach (string dir in DriveCandidates(home))
		{
			yield return dir;
		}
	}

	/// <summary>Mount points of real disks on Linux (internal drives, USB drives, the Steam Deck's SD card). Network shares are skipped.</summary>
	private static IEnumerable<string> MountedDrives()
	{
		try
		{
			return ParseMounts(File.ReadAllText("/proc/self/mounts")).ToList();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return Array.Empty<string>();
		}
	}

	public static IEnumerable<string> ParseMounts(string mounts)
	{
		string[] disks = ["ext2", "ext3", "ext4", "btrfs", "xfs", "f2fs", "ntfs", "ntfs3", "fuseblk", "exfat", "vfat", "zfs", "bcachefs", "jfs"];
		string[] skip = ["/boot", "/dev", "/proc", "/sys", "/snap", "/var", "/tmp"];
		foreach (string line in mounts.Split('\n'))
		{
			string[] parts = line.Split(' ');
			if (parts.Length < 3 || !disks.Contains(parts[2]))
			{
				continue;
			}
			// /proc/self/mounts writes spaces and the like as \040 and so on.
			string point = Regex.Replace(parts[1], "\\\\([0-7]{3})", (Match m) => ((char)Convert.ToInt32(m.Groups[1].Value, 8)).ToString());
			if (point != "/" && !skip.Any((string s) => point == s || point.StartsWith(s + "/", StringComparison.Ordinal)))
			{
				yield return point;
			}
		}
	}

	/// <summary>Where the folder picker should start: a Steam library's games folder if there is one.</summary>
	public static string? PickerStart()
	{
		string? root = null;
		foreach (string steam in SteamRoots())
		{
			foreach (string library in Libraries(steam))
			{
				string common = Path.Combine(library, "steamapps", "common");
				if (Directory.Exists(common))
				{
					return common;
				}
			}
			if (root == null && Directory.Exists(steam))
			{
				root = steam;
			}
		}
		return root;
	}

	/// <summary>Where Deadlock usually is, for the message shown when it isn't found.</summary>
	public static string UsualFolder()
	{
		return OperatingSystem.IsWindows()
			? "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Deadlock"
			: "~/.local/share/Steam/steamapps/common/Deadlock";
	}

	/// <summary>
	/// Works out the Deadlock folder from whatever folder the user picked: Deadlock itself, anything inside it
	/// (game, citadel, addons...), or the folders just above it (common, steamapps, a Steam library, a Steam folder).
	/// </summary>
	public static string? Resolve(string picked)
	{
		string? start = Full(picked) is string full ? Path.TrimEndingDirectorySeparator(full) : null;
		if (start == null || start.Length == 0)
		{
			return null;
		}
		for (DirectoryInfo? d = new DirectoryInfo(start); d != null; d = d.Parent)
		{
			if (IsGameDir(d.FullName))
			{
				return d.FullName;
			}
		}
		if (IsGameDir(Path.Combine(start, "Deadlock")))
		{
			return Path.GetFullPath(Path.Combine(start, "Deadlock"));
		}
		DirectoryInfo here = new DirectoryInfo(start);
		string name = here.Name.ToLowerInvariant();
		if (name == "common" && here.Parent?.Parent != null && InLibrary(here.Parent.Parent.FullName) is string a)
		{
			return a;
		}
		if (name == "steamapps" && here.Parent != null && InLibrary(here.Parent.FullName) is string b)
		{
			return b;
		}
		return FindIn(DriveCandidates(start));
	}

	/// <summary>The message for a folder that isn't Deadlock: what is wrong and which folder to pick.</summary>
	public static string NotDeadlock(string picked)
	{
		for (DirectoryInfo? d = new DirectoryInfo(picked); d != null; d = d.Parent)
		{
			if (Directory.Exists(Citadel(d.FullName)) && !IsGameDir(d.FullName))
			{
				return "Deadlock is only partly installed there (its game files are missing). Let Steam finish installing or updating Deadlock, then try again.";
			}
		}
		return "That isn't the Deadlock folder. Pick the folder named Deadlock. To find it: in Steam, right-click Deadlock, choose Manage, then Browse local files.";
	}

	public static bool IsGameDir(string dir)
	{
		if (File.Exists(Citadel(dir, "gameinfo.gi")))
		{
			return File.Exists(Citadel(dir, "pak01_dir.vpk"));
		}
		return false;
	}

	public static string Citadel(string dir, params string[] parts)
	{
		List<string> list = new List<string>();
		list.Add(dir);
		list.Add("game");
		list.Add("citadel");
		list.AddRange(parts);
		return Path.Combine(new ReadOnlySpan<string>(list.ToArray()));
	}

	public static string Addons(string dir)
	{
		return Citadel(dir, "addons");
	}

	public static string GameInfo(string dir)
	{
		return Citadel(dir, "gameinfo.gi");
	}

	public static string MainPak(string dir)
	{
		return Citadel(dir, "pak01_dir.vpk");
	}

	public static string BuildId(string dir)
	{
		string path = Path.Combine(dir, "..", "..", "appmanifest_1422450.acf");
		if (!File.Exists(path))
		{
			return "unknown";
		}
		Match match = Regex.Match(File.ReadAllText(path), "\"buildid\"\\s+\"(\\d+)\"");
		if (!match.Success)
		{
			return "unknown";
		}
		return match.Groups[1].Value;
	}

	public static bool AddonsEnabled(string gameInfoText)
	{
		return AddonsLine.IsMatch(gameInfoText);
	}

	public static string EnableAddons(string text)
	{
		if (AddonsEnabled(text))
		{
			return text;
		}
		Match match = CitadelLine.Match(text);
		if (!match.Success)
		{
			throw new InvalidDataException("gameinfo.gi has no \"Game citadel\" line, so OpenLock can't switch the addons folder on. Verify the game files in Steam and try again.");
		}
		string value = match.Groups[1].Value;
		string text2 = (text.Contains("\r\n") ? "\r\n" : "\n");
		string text3 = value + "Game\t\t\t\tcitadel/addons" + text2;
		if (!Regex.IsMatch(text, "^[ \\t]*Mod[ \\t]+", RegexOptions.Multiline))
		{
			text3 = text3 + value + "Mod\t\t\t\t\tcitadel" + text2;
		}
		if (!Regex.IsMatch(text, "^[ \\t]*Write[ \\t]+", RegexOptions.Multiline))
		{
			text3 = text3 + value + "Write\t\t\t\tcitadel" + text2;
		}
		return text.Insert(match.Index, text3);
	}
}
