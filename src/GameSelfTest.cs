using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenLock;

/// <summary>Checks for finding the game, on fake Steam folders built in a temp folder. Needs no real game.</summary>
internal static class GameSelfTest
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

	/// <summary>Returns the number of failed checks.</summary>
	public static int Run()
	{
		failures = 0;
		string root = Path.Combine(Path.GetTempPath(), "openlock-gametest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
		Directory.CreateDirectory(root);
		try
		{
			Console.WriteLine("Finding the game (fake Steam folders)");
			Libraries(root);
			Layouts(root);
			Picking(root);
			Parsing();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
		return failures;
	}

	/// <summary>A Deadlock folder with the two files OpenLock needs.</summary>
	private static string Fake(string folder, bool complete = true)
	{
		string cit = Path.Combine(folder, "game", "citadel");
		Directory.CreateDirectory(cit);
		File.WriteAllText(Path.Combine(cit, "gameinfo.gi"), "x");
		if (complete)
		{
			File.WriteAllText(Path.Combine(cit, "pak01_dir.vpk"), "x");
		}
		return folder;
	}

	private static string Vdf(string steam, params string[] libraries)
	{
		Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
		string text = "\"libraryfolders\"\n{\n" + string.Concat(libraries.Select((string l, int i) => $"\t\"{i}\"\n\t{{\n\t\t\"path\"\t\t\"{l.Replace("\\", "\\\\")}\"\n\t\t\"apps\"\n\t\t{{\n\t\t\t\"1422450\"\t\t\"123\"\n\t\t}}\n\t}}\n")) + "}\n";
		File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), text);
		return steam;
	}

	private static string? Found(IEnumerable<string> roots)
	{
		return Game.FindIn(roots);
	}

	private static void Libraries(string root)
	{
		// Native Steam, Deadlock in a second library on another drive that libraryfolders.vdf lists.
		string home = Path.Combine(root, "native");
		string steam = Vdf(Path.Combine(home, ".local", "share", "Steam"), Path.Combine(home, ".local", "share", "Steam"), Path.Combine(root, "mnt", "games", "SteamLibrary"));
		Fake(Path.Combine(root, "mnt", "games", "SteamLibrary", "steamapps", "common", "Deadlock"));
		Check(Found(Game.LinuxRoots(home, null)) == Path.Combine(root, "mnt", "games", "SteamLibrary", "steamapps", "common", "Deadlock"), "native Steam: Deadlock in a library on another drive");

		// ~/.steam/steam is a symlink to the same Steam folder: still found once.
		Directory.CreateDirectory(Path.Combine(home, ".steam"));
		Directory.CreateSymbolicLink(Path.Combine(home, ".steam", "steam"), steam);
		Check(Found(Game.LinuxRoots(home, null)) != null, "native Steam through the ~/.steam/steam link");

		// Flatpak Steam, game in Steam's own library.
		string flat = Path.Combine(root, "flatpak");
		Fake(Path.Combine(flat, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam", "steamapps", "common", "Deadlock"));
		Check(Found(Game.LinuxRoots(flat, null)) is string f && f.Contains("com.valvesoftware.Steam"), "Flatpak Steam");

		// Snap Steam.
		string snap = Path.Combine(root, "snap");
		Fake(Path.Combine(snap, "snap", "steam", "common", ".local", "share", "Steam", "steamapps", "common", "Deadlock"));
		Check(Found(Game.LinuxRoots(snap, null)) is string s && s.Contains(Path.Combine("snap", "steam")), "Snap Steam");

		// XDG_DATA_HOME moved Steam's data folder.
		string xdg = Path.Combine(root, "xdgdata");
		Fake(Path.Combine(xdg, "Steam", "steamapps", "common", "Deadlock"));
		Check(Found(Game.LinuxRoots(Path.Combine(root, "nobody"), xdg)) != null, "Steam under XDG_DATA_HOME");

		// Steam Deck: the SD card is a library, found from its mount point even when the vdf is missing.
		string card = Path.Combine(root, "run", "media", "mmcblk0p1");
		Fake(Path.Combine(card, "steamapps", "common", "Deadlock"));
		Check(Found(Game.DriveCandidates(card)) != null, "Steam Deck SD card library at the mount point");
		string usb = Path.Combine(root, "run", "media", "user", "disk");
		Fake(Path.Combine(usb, "SteamLibrary", "steamapps", "common", "Deadlock"));
		Check(Found(Game.DriveCandidates(usb)) != null, "a SteamLibrary folder on a mounted drive");
		Check(Found(Game.LinuxRoots(Path.Combine(root, "nobody"), null)) == null, "nothing found when Deadlock isn't there");

		// The game folder was renamed: the appmanifest says where it is.
		string renamed = Path.Combine(root, "renamed");
		Directory.CreateDirectory(Path.Combine(renamed, "steamapps"));
		File.WriteAllText(Path.Combine(renamed, "steamapps", "appmanifest_1422450.acf"), "\"AppState\"\n{\n\t\"installdir\"\t\t\"Deadlock Beta\"\n}\n");
		Fake(Path.Combine(renamed, "steamapps", "common", "Deadlock Beta"));
		Check(Found(new[] { renamed }) is string r && r.EndsWith("Deadlock Beta"), "install folder named in appmanifest_1422450.acf");

		// An unfinished install (no pak01_dir.vpk) is not the game.
		string half = Path.Combine(root, "half");
		Fake(Path.Combine(half, "steamapps", "common", "Deadlock"), complete: false);
		Check(Found(new[] { half }) == null, "a half-installed Deadlock is not accepted");
	}

	private static void Layouts(string root)
	{
		string library = Path.Combine(root, "lib");
		string game = Fake(Path.Combine(library, "steamapps", "common", "Deadlock"));
		Directory.CreateDirectory(Path.Combine(game, "game", "citadel", "addons"));
		Directory.CreateDirectory(Path.Combine(game, "game", "bin", "linuxsteamrt64"));
		foreach ((string what, string picked) in new[]
		{
			("Deadlock itself", game),
			("game", Path.Combine(game, "game")),
			("game/citadel", Path.Combine(game, "game", "citadel")),
			("game/citadel/addons", Path.Combine(game, "game", "citadel", "addons")),
			("game/bin/linuxsteamrt64", Path.Combine(game, "game", "bin", "linuxsteamrt64")),
			("common", Path.Combine(library, "steamapps", "common")),
			("steamapps", Path.Combine(library, "steamapps")),
			("the library folder", library),
			("Deadlock with a trailing slash", game + Path.DirectorySeparatorChar),
		})
		{
			Check(Game.Resolve(picked) == game, $"picking {what} gives the Deadlock folder");
		}

		// Picking a Steam folder or a drive: the libraries and usual folders are searched.
		string steam = Vdf(Path.Combine(root, "pickedsteam"), Path.Combine(root, "pickedsteam"), library);
		Check(Game.Resolve(steam) == game, "picking the Steam folder follows libraryfolders.vdf to the game");
		string drive = Path.Combine(root, "drive");
		string onDrive = Fake(Path.Combine(drive, "SteamLibrary", "steamapps", "common", "Deadlock"));
		Check(Game.Resolve(drive) == onDrive, "picking a drive finds SteamLibrary on it");
	}

	private static void Picking(string root)
	{
		string other = Path.Combine(root, "other", "steamapps", "common", "SomeOtherGame");
		Directory.CreateDirectory(other);
		Check(Game.Resolve(other) == null, "another Steam game's folder is refused");
		string msg = Game.NotDeadlock(other);
		Check(msg.Contains("isn't the Deadlock folder") && msg.Contains("Browse local files"), "wrong folder: says so and says which folder to pick");
		string empty = Path.Combine(root, "empty");
		Directory.CreateDirectory(empty);
		Check(Game.Resolve(empty) == null, "an empty folder is refused");
		Check(Game.Resolve(Path.Combine(root, "does-not-exist")) == null, "a folder that doesn't exist is refused");
		string half = Path.Combine(root, "half", "steamapps", "common", "Deadlock");
		Check(Game.Resolve(half) == null && Game.NotDeadlock(half).Contains("partly installed"), "a half-installed Deadlock gets its own message");
		Check(Game.UsualFolder().EndsWith("Deadlock", StringComparison.Ordinal) || Game.UsualFolder().EndsWith("Deadlock" + "\\", StringComparison.Ordinal), "usual folder text names Deadlock");
	}

	private static void Parsing()
	{
		string modern = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t\t\"label\"\t\t\"\"\n\t\t\"apps\"\n\t\t{\n\t\t\t\"1422450\"\t\t\"99\"\n\t\t}\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\Games\\\\SteamLibrary\"\n\t}\n}\n";
		Check(Game.ParseLibraries(modern).SequenceEqual(new[] { "C:\\Program Files (x86)\\Steam", "D:\\Games\\SteamLibrary" }), "libraryfolders.vdf (Windows paths) lists both libraries");
		string old = "\"LibraryFolders\"\n{\n\t\"TimeNextStatsReport\"\t\t\"1530000000\"\n\t\"ContentStatsID\"\t\t\"-123456\"\n\t\"1\"\t\t\"E:\\\\SteamLibrary\"\n\t\"2\"\t\t\"/mnt/games/steam\"\n}\n";
		Check(Game.ParseLibraries(old).SequenceEqual(new[] { "E:\\SteamLibrary", "/mnt/games/steam" }), "old-style libraryfolders.vdf lists its libraries, not the stats lines");
		string mounts = "/dev/nvme0n1p2 / btrfs rw 0 0\n/dev/sda1 /run/media/user/My\\040Games ext4 rw 0 0\n/dev/mmcblk0p1 /run/media/mmcblk0p1 ext4 rw 0 0\n/dev/nvme0n1p1 /boot vfat rw 0 0\nserver:/x /mnt/nas nfs4 rw 0 0\ntmpfs /tmp tmpfs rw 0 0\n/dev/sdb1 /mnt/data fuseblk rw 0 0\n/dev/nvme0n1p2 /var/lib/docker btrfs rw 0 0\n";
		Check(Game.ParseMounts(mounts).SequenceEqual(new[] { "/run/media/user/My Games", "/run/media/mmcblk0p1", "/mnt/data" }), "mount list: real disks only, spaces decoded, no /, /boot, /var or network shares");
	}
}
