using System;
using System.IO;
using System.Net.Http;
using ValvePak;

namespace OpenLock;

public sealed class BuildContext(string gameDir, string cacheDir, HttpClient http, Action<string> progress) : IDisposable
{
	private Package? pak;

	public string GameDir => gameDir;

	public string CacheDir => cacheDir;

	public HttpClient Http => http;

	public Package Pak
	{
		get
		{
			if (pak != null)
			{
				return pak;
			}
			pak = new Package();
			pak.Read(Game.MainPak(gameDir));
			return pak;
		}
	}

	public void Progress(string text)
	{
		progress(text);
	}

	public byte[] Read(string path)
	{
		PackageEntry entry = Pak.FindEntry(path) ?? throw new FileNotFoundException("Can't find " + path + " in this Deadlock version. OpenLock needs an update for it.");
		Pak.ReadEntry(entry, out byte[] output);
		return output;
	}

	public void Dispose()
	{
		pak?.Dispose();
	}
}
