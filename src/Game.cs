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

	public static string? Find()
	{
		string text = Registry.GetValue("HKEY_CURRENT_USER\\Software\\Valve\\Steam", "SteamPath", null) as string;
		if (string.IsNullOrEmpty(text))
		{
			return null;
		}
		List<string> list = new List<string> { text };
		string path = Path.Combine(text, "steamapps", "libraryfolders.vdf");
		if (File.Exists(path))
		{
			foreach (Match item in Regex.Matches(File.ReadAllText(path), "\"path\"\\s+\"([^\"]+)\""))
			{
				list.Add(item.Groups[1].Value.Replace("\\\\", "\\"));
			}
		}
		foreach (string item2 in list)
		{
			string text2 = Path.Combine(item2, "steamapps", "common", "Deadlock");
			if (IsGameDir(text2))
			{
				return Path.GetFullPath(text2);
			}
		}
		return null;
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
