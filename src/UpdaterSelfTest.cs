using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace OpenLock;

/// <summary>The updater against a pretend release on this computer. tests/update-test.py covers the restart with the real program.</summary>
internal static class UpdaterSelfTest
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

	public static async Task<int> Run(string scratch)
	{
		Console.WriteLine();
		Console.WriteLine("Updating OpenLock");
		Check(Updater.Newer("0.10.0", "0.9.1") && !Updater.Newer("0.2.0", "0.2.0") && !Updater.Newer("0.1.9", "0.2.0") && !Updater.Newer("nightly", "0.2.0"), "only a higher version number counts as newer");

		string dir = Path.Combine(scratch, "updater");
		string folder = Path.Combine(dir, "download");
		string target = Path.Combine(dir, "app", "OpenLock");
		Directory.CreateDirectory(Path.GetDirectoryName(target)!);
		File.WriteAllText(target, "old program");
		byte[] program = Encoding.UTF8.GetBytes("new program");
		byte[] asset = OperatingSystem.IsWindows() ? program : Package(program);
		string name = OperatingSystem.IsWindows() ? "OpenLock.exe" : "OpenLock-linux-x64.tar.gz";
		string good = "sha256:" + Convert.ToHexString(SHA256.HashData(asset)).ToLowerInvariant();

		using HttpListener server = new HttpListener();
		string root = $"http://127.0.0.1:{FreePort()}/";
		server.Prefixes.Add(root);
		server.Start();
		string? release = null;
		int downloads = 0;
		_ = Task.Run(async () =>
		{
			while (server.IsListening)
			{
				HttpListenerContext c = await server.GetContextAsync();
				byte[]? body = c.Request.Url!.AbsolutePath == "/asset" ? asset : release == null ? null : Encoding.UTF8.GetBytes(release);
				downloads += body == asset ? 1 : 0;
				c.Response.StatusCode = body == null ? 404 : 200;
				c.Response.ContentType = "application/json";
				c.Response.Close(body ?? Array.Empty<byte>(), willBlock: false);
			}
		});
		using HttpClient http = new HttpClient();
		Task<Updater.Offer?> Look(string current) => Updater.Check(http, root + "latest", current, target, folder);
		string Release(string file, string? digest, string? url = null) => JsonSerializer.Serialize(new { tag_name = "v0.3.0", assets = new[] { new { name = file, browser_download_url = url ?? root + "asset", digest } } });

		Check(await Look("0.2.0") == null, "no release yet means no update");
		release = Release(name, good);
		Check(await Look("0.3.0") == null && downloads == 0, "the newest version finds nothing and downloads nothing");
		Updater.Offer? offer = await Look("0.2.0");
		Check(offer is { Version: "0.3.0", Ready: true } && downloads == 1, "an older version finds and downloads the new one");
		Check((await Look("0.2.0"))?.Ready == true && downloads == 1, "a finished download isn't fetched again");
		string unpacked = Updater.Unpack(folder);
		Updater.Replace(unpacked, target);
		Check(File.ReadAllText(target) == "new program" && Directory.GetFiles(Path.GetDirectoryName(target)!).Length == 1, "the new program takes the old one's place and leaves nothing else behind");
		Check(OperatingSystem.IsWindows() || (File.GetUnixFileMode(target) & UnixFileMode.UserExecute) != 0, "the new program can be started");
		Check(await Look("0.3.0") == null && !Directory.Exists(folder), "the download is cleaned up after the update");

		release = Release(name, "sha256:" + new string('0', 64));
		Check((await Look("0.2.0"))?.Ready == false && !Directory.Exists(folder), "a download with the wrong checksum is thrown away");
		release = Release(name, null);
		Check((await Look("0.2.0"))?.Ready == false, "a release file without a checksum is never installed");
		int before = downloads;
		release = Release(name, good, "http://localhost:9/asset");
		Check((await Look("0.2.0"))?.Ready == false && downloads == before, "a download link to another server is refused");
		release = Release("something-else.zip", good);
		Check((await Look("0.2.0"))?.Ready == false, "a release without a file for this system only links to the page");
		if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
		{
			release = Release(name, good);
			string appDir = Path.GetDirectoryName(target)!;
			File.SetUnixFileMode(appDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
			Check((await Look("0.2.0"))?.Ready == false && downloads == before, "in a folder it can't write to, OpenLock only links to the page");
			File.SetUnixFileMode(appDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
		server.Stop();
		return failures;
	}

	private static byte[] Package(byte[] program)
	{
		using MemoryStream buffer = new MemoryStream();
		using (GZipStream gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
		using (TarWriter tar = new TarWriter(gzip))
		{
			foreach ((string name, byte[] data) in new[] { ("OpenLock-linux-x64/install.sh", new byte[] { 35 }), ("OpenLock-linux-x64/OpenLock", program) })
			{
				tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) });
			}
		}
		return buffer.ToArray();
	}

	private static int FreePort()
	{
		using TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
		probe.Start();
		return ((IPEndPoint)probe.LocalEndpoint).Port;
	}
}
