using System;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace OpenLock;

/// <summary>
/// Keeps OpenLock itself up to date from the repo's GitHub releases. The app looks for a newer release when it
/// starts, downloads it, checks it against the SHA-256 GitHub lists for the file, and then asks to restart.
/// A running program can't safely overwrite its own file, so the new version does it: it is started from the data
/// folder with --finish-update, waits for the old one to close, copies itself over it and starts it again.
/// </summary>
internal static class Updater
{
	private const string Repo = "eirik200/openlock";

	/// <summary>OPENLOCK_UPDATE_FEED points tests at a pretend release instead of GitHub.</summary>
	private static readonly string? TestFeed = Environment.GetEnvironmentVariable("OPENLOCK_UPDATE_FEED");

	private static readonly string Asset = OperatingSystem.IsWindows() ? "OpenLock.exe" : "OpenLock-linux-x64.tar.gz";

	private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

	private static readonly string Folder = Path.Combine(Program.DataDir, "update");

	private static string FailedPath => Path.Combine(Program.DataDir, "update-failed.txt");

	/// <summary>Ready: downloaded and checked, a restart installs it. Otherwise the player has to download it from Page.</summary>
	public sealed record Offer(string Version, string Page, bool Ready);

	public sealed record Release([property: JsonPropertyName("tag_name")] string? Tag, [property: JsonPropertyName("assets")] ReleaseFile[]? Files);

	public sealed record ReleaseFile([property: JsonPropertyName("name")] string? Name, [property: JsonPropertyName("browser_download_url")] string? Url, [property: JsonPropertyName("digest")] string? Digest);

	/// <summary>The program file an update replaces; null for a build from source, which has no single file to replace.</summary>
	public static string? Target { get; } = typeof(Updater).Assembly.Location.Length == 0 ? Environment.ProcessPath : null;

	/// <summary>The new version to start once the window has closed (see HandOver).</summary>
	private static string? staged;

	/// <summary>Looks for a newer release and downloads it. Null when this is the newest one or a build from source.</summary>
	public static async Task<Offer?> Check(HttpClient http)
	{
		if (Target == null)
		{
			return null;
		}
		await Gate.WaitAsync();
		try
		{
			return await Check(http, TestFeed ?? $"https://api.github.com/repos/{Repo}/releases/latest", Program.Version, Target, Folder);
		}
		finally
		{
			Gate.Release();
		}
	}

	internal static async Task<Offer?> Check(HttpClient http, string feed, string current, string target, string folder)
	{
		Release? release;
		using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
		{
			using HttpResponseMessage reply = await http.GetAsync(feed, timeout.Token);
			if (reply.StatusCode == HttpStatusCode.NotFound)
			{
				return null; // nothing released yet
			}
			reply.EnsureSuccessStatusCode();
			release = await reply.Content.ReadFromJsonAsync<Release>(timeout.Token);
		}
		string version = (release?.Tag ?? "").TrimStart('v');
		if (!Newer(version, current))
		{
			Clean(folder);
			return null;
		}
		Offer manual = new Offer(version, $"https://github.com/{Repo}/releases/latest", Ready: false);
		ReleaseFile? file = release!.Files?.FirstOrDefault(f => f.Name == Asset);
		if (file?.Url == null || !Allowed(file.Url, feed) || file.Digest?.StartsWith("sha256:", StringComparison.Ordinal) != true || !CanReplace(target))
		{
			return manual;
		}
		string sha256 = file.Digest.Substring(7);
		string download = Path.Combine(folder, Asset);
		if (!Matches(download, sha256))
		{
			Clean(folder);
			Directory.CreateDirectory(folder);
			string part = download + ".part";
			using (HttpResponseMessage reply = await http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead))
			{
				reply.EnsureSuccessStatusCode();
				using FileStream to = File.Create(part);
				await reply.Content.CopyToAsync(to);
			}
			if (!Matches(part, sha256))
			{
				Clean(folder);
				return manual;
			}
			File.Move(part, download, overwrite: true);
		}
		return manual with { Ready = true };
	}

	/// <summary>Unpacks the checked download, so HandOver can start it after the window has closed.</summary>
	public static void Prepare()
	{
		if (Target == null)
		{
			throw new InvalidOperationException("This OpenLock was built from source. Update it with git.");
		}
		staged = Unpack(Folder);
	}

	internal static string Unpack(string folder)
	{
		string download = Path.Combine(folder, Asset);
		if (OperatingSystem.IsWindows())
		{
			return download;
		}
		string program = Path.Combine(folder, "OpenLock");
		using FileStream raw = File.OpenRead(download);
		using GZipStream gzip = new GZipStream(raw, CompressionMode.Decompress);
		using TarReader tar = new TarReader(gzip);
		while (tar.GetNextEntry() is TarEntry entry)
		{
			if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && entry.Name.EndsWith("/OpenLock", StringComparison.Ordinal))
			{
				entry.ExtractToFile(program, overwrite: true);
				MakeExecutable(program);
				return program;
			}
		}
		throw new InvalidDataException("The OpenLock download has no program in it. Download it from the release page instead.");
	}

	/// <summary>The last thing the old version does. Its own file isn't touched while it runs: .NET may still read code from it.</summary>
	public static void HandOver()
	{
		if (staged != null)
		{
			Start(staged, "--finish-update", Target!, Environment.ProcessId.ToString());
		}
	}

	/// <summary>Runs in the new version, started from the data folder: replaces the old program and starts it.</summary>
	public static int Finish(string target, string oldProcess)
	{
		try
		{
			try
			{
				using Process old = Process.GetProcessById(int.Parse(oldProcess));
				old.WaitForExit(30000);
			}
			catch (ArgumentException)
			{
				// Already closed.
			}
			Replace(Environment.ProcessPath!, target);
		}
		catch (Exception ex)
		{
			// The old version is still in place, because the last step is a single rename. Start it and let it say what happened.
			Directory.CreateDirectory(Program.DataDir);
			File.WriteAllText(FailedPath, "OpenLock couldn't replace itself with the new version, so this is still the old one. (" + ex.Message + ")");
			Start(target);
			return 1;
		}
		Start(target, "--updated");
		return 0;
	}

	/// <summary>Copies program next to target, then swaps it in with one rename, so target is never half written.</summary>
	internal static void Replace(string program, string target)
	{
		string fresh = target + ".new";
		try
		{
			File.Copy(program, fresh, overwrite: true);
			if (!OperatingSystem.IsWindows())
			{
				MakeExecutable(fresh);
			}
			// On Windows a virus scanner or the closing app can hold the old file for a moment.
			for (int attempt = 1; ; attempt++)
			{
				try
				{
					File.Move(fresh, target, overwrite: true);
					return;
				}
				catch (Exception ex) when (attempt < 20 && ex is IOException or UnauthorizedAccessException)
				{
					Thread.Sleep(500);
				}
			}
		}
		catch
		{
			File.Delete(fresh);
			throw;
		}
	}

	/// <summary>Why the last update didn't work, once; null if it did.</summary>
	public static string? TakeFailure()
	{
		if (!File.Exists(FailedPath))
		{
			return null;
		}
		string text = File.ReadAllText(FailedPath);
		File.Delete(FailedPath);
		return text;
	}

	internal static bool Newer(string version, string current)
	{
		return Version.TryParse(version, out Version? a) && Version.TryParse(current, out Version? b) && a > b;
	}

	// GitHub's own download links; anything else only for a test feed, from the same server.
	private static bool Allowed(string url, string feed)
	{
		return url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.Ordinal)
			|| (!feed.StartsWith("https://api.github.com/", StringComparison.Ordinal) && new Uri(url).Authority == new Uri(feed).Authority);
	}

	private static bool Matches(string file, string sha256)
	{
		return File.Exists(file) && Installer.Sha256(file).Equals(sha256, StringComparison.OrdinalIgnoreCase);
	}

	private static bool CanReplace(string target)
	{
		try
		{
			using FileStream probe = new FileStream(target + ".new", FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	private static void Clean(string folder)
	{
		try
		{
			if (Directory.Exists(folder))
			{
				Directory.Delete(folder, recursive: true);
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// The version that just finished the update may still be closing. Next time, then.
		}
	}

	private static void MakeExecutable(string file)
	{
		if (!OperatingSystem.IsWindows())
		{
			File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
				| UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
		}
	}

	private static void Start(string program, params string[] args)
	{
		ProcessStartInfo info = new ProcessStartInfo(program) { UseShellExecute = false };
		foreach (string arg in args)
		{
			info.ArgumentList.Add(arg);
		}
		Process.Start(info)?.Dispose();
	}
}
