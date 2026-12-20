using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OpenLock;

public static class Game
{
	private static readonly Regex AddonsLine = new Regex("^[ \\t]*Game[ \\t]+citadel/addons[ \\t]*\\r?$", RegexOptions.Multiline);

	private static readonly Regex CitadelLine = new Regex("^([ \\t]*)Game[ \\t]+citadel[ \\t]*\\r?$", RegexOptions.Multiline);

	/// <summary>Finds Deadlock in the Steam libraries, or returns null.</summary>
	public static string? Find()
	{
		List<string> libraries = new List<string>();
		foreach (string steam in SteamRoots())
		{
			libraries.Add(steam);
			string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
			if (File.Exists(vdf))
			{
				foreach (Match item in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
				{
					libraries.Add(item.Groups[1].Value.Replace("\\\\", "\\"));
				}
			}
		}
		foreach (string library in libraries)
		{
			string dir = Path.Combine(library, "steamapps", "common", "Deadlock");
			if (IsGameDir(dir))
			{
				return Path.GetFullPath(dir);
			}
		}
		return null;
	}

	/// <summary>Where Steam keeps its own files: the registry on Windows, the usual install paths elsewhere.</summary>
	private static IEnumerable<string> SteamRoots()
	{
		if (OperatingSystem.IsWindows())
		{
			if (Registry.GetValue("HKEY_CURRENT_USER\\Software\\Valve\\Steam", "SteamPath", null) is string path && path.Length > 0)
			{
				yield return path;
			}
			yield break;
		}
		string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		string[] candidates =
		[
			Path.Combine(home, ".local", "share", "Steam"),
			Path.Combine(home, ".steam", "steam"),
			Path.Combine(home, ".steam", "root"),
			Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
			Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam"),
			Path.Combine(home, "Library", "Application Support", "Steam"),
		];
		foreach (string dir in candidates)
		{
			if (Directory.Exists(dir))
			{
				yield return dir;
			}
		}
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
