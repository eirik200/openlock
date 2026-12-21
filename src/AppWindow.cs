using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Photino.NET;

namespace OpenLock;

/// <summary>
/// The app window: a Photino web view (WebView2 on Windows, WebKitGTK on Linux) that shows the
/// embedded ui/ page and answers its messages. Every message is handled off the UI thread;
/// Photino marshals SendWebMessage and the folder dialog back onto it.
/// </summary>
internal sealed class AppWindow
{
	// WebView2 shows a blank window when the page itself has a custom scheme, so on Windows it is http://localhost/.
	// WebKitGTK can't answer http requests itself, so there it has to be a custom one. No server runs either way:
	// the web view asks Serve for every file.
	private static readonly string Scheme = OperatingSystem.IsWindows() ? "http" : "app";

	private static readonly string Origin = Scheme + "://localhost/";

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly PhotinoWindow window;

	private readonly HttpClient http = new HttpClient
	{
		Timeout = TimeSpan.FromMinutes(30L)
	};

	private readonly Dictionary<string, string> sounds = Synth.All.ToDictionary((Synth.Voice v) => v.Id, (Synth.Voice v) => Convert.ToBase64String(Synth.Wav(v.Render())));

	private string? gameDir;

	private int busy;

	private readonly bool updated;

	/// <summary>Test mode: OPENLOCK_UITEST names a script that is loaded into the page to click through it.</summary>
	private static readonly string? UiTestScript = Environment.GetEnvironmentVariable("OPENLOCK_UITEST");

	public int ExitCode { get; private set; }

	private static string SettingsPath => Path.Combine(Program.DataDir, "settings.json");

	private static string GameDirPath => Path.Combine(Program.DataDir, "gamedir.txt");

	private static string CacheDir => Path.Combine(Program.DataDir, "cache");

	/// <param name="updated">This is the first start after OpenLock updated itself.</param>
	public AppWindow(bool updated)
	{
		this.updated = updated;
		http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenLock/" + Program.Version);
		gameDir = File.Exists(GameDirPath) && Game.IsGameDir(File.ReadAllText(GameDirPath).Trim()) ? File.ReadAllText(GameDirPath).Trim() : Game.Find();
		Directory.CreateDirectory(Program.DataDir);
		string? icon = WriteIcon();
		window = new PhotinoWindow()
			.SetLogVerbosity(Environment.GetEnvironmentVariable("OPENLOCK_DEVTOOLS") == "1" ? 2 : 0)
			.SetTitle("OpenLock")
			.SetUseOsDefaultSize(false)
			.SetSize(1180, 860)
			.SetMinSize(900, 640)
			.Center()
			.SetResizable(true)
			.SetContextMenuEnabled(false)
			.SetDevToolsEnabled(Debugger.IsAttached || Environment.GetEnvironmentVariable("OPENLOCK_DEVTOOLS") == "1")
			.SetTemporaryFilesPath(Path.Combine(Program.DataDir, "WebView2"))
			.RegisterCustomSchemeHandler(Scheme, Serve)
			.RegisterWebMessageReceivedHandler((object? _, string raw) => Task.Run(() => OnMessage(raw)));
		if (icon != null)
		{
			window.SetIconFile(icon);
		}
		window.Load(new Uri(Origin + "index.html"));
	}

	/// <summary>Writes the embedded window icon into the data dir and returns its path, or null if that fails.</summary>
	private static string? WriteIcon()
	{
		try
		{
			bool windows = OperatingSystem.IsWindows();
			string path = Path.Combine(Program.DataDir, windows ? "icon.ico" : "icon.png");
			using Stream? embedded = Assembly.GetExecutingAssembly().GetManifestResourceStream(windows ? "icon.ico" : "icon-256.png");
			if (embedded == null)
			{
				return null;
			}
			using MemoryStream buffer = new MemoryStream();
			embedded.CopyTo(buffer);
			byte[] bytes = buffer.ToArray();
			if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
			{
				File.WriteAllBytes(path, bytes);
			}
			return path;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public void Run()
	{
		window.WaitForClose();
	}

	// Embedded ui/ files by their path with forward slashes (MSBuild writes backslashes for subfolders on Windows).
	private static readonly Dictionary<string, string> UiFiles = Assembly.GetExecutingAssembly().GetManifestResourceNames()
		.Where((string n) => n.StartsWith("ui/", StringComparison.Ordinal))
		.ToDictionary((string n) => n.Replace('\\', '/'), (string n) => n);

	private static Stream? Serve(object sender, string scheme, string url, out string contentType)
	{
		string path = "ui/" + Uri.UnescapeDataString(new Uri(url).AbsolutePath.TrimStart('/'));
		if (path == "ui/")
		{
			path = "ui/index.html";
		}
		contentType = Mime(path);
		if (path.StartsWith("ui/" + Previews.UrlPrefix, StringComparison.Ordinal))
		{
			string? file = Previews.ServedFile(CacheDir, path.Substring(3));
			try
			{
				return file != null ? File.OpenRead(file) : null;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// Gone or locked between the check and the open: answer as not found rather than throw into the native callback.
				return null;
			}
		}
		if (UiTestScript != null)
		{
			if (path == "ui/__uitest.js")
			{
				return File.OpenRead(UiTestScript);
			}
			if (path == "ui/index.html")
			{
				using StreamReader reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(UiFiles[path])!);
				string html = reader.ReadToEnd().Replace("</body>", "<script src=\"__uitest.js\"></script>\n</body>");
				return new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html));
			}
		}
		return UiFiles.TryGetValue(path, out string? name) ? Assembly.GetExecutingAssembly().GetManifestResourceStream(name) : null;
	}

	private static string Mime(string name)
	{
		return Path.GetExtension(name) switch
		{
			".html" => "text/html; charset=utf-8",
			".css" => "text/css; charset=utf-8",
			".js" => "text/javascript; charset=utf-8",
			".svg" => "image/svg+xml",
			".png" => "image/png",
			".glb" => "model/gltf-binary",
			".woff2" => "font/woff2",
			_ => "application/octet-stream",
		};
	}

	/// <summary>Opens a folder in the file manager or an https link in the browser.</summary>
	private static void OpenWithShell(string target)
	{
		ProcessStartInfo info;
		if (OperatingSystem.IsWindows())
		{
			info = new ProcessStartInfo(target) { UseShellExecute = true };
		}
		else
		{
			info = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { UseShellExecute = false };
			info.ArgumentList.Add(target);
		}
		Process.Start(info)?.Dispose();
	}

	private static void OpenExternal(string url)
	{
		if (Uri.TryCreate(url, UriKind.Absolute, out Uri? result) && result.Scheme == "https")
		{
			OpenWithShell(result.ToString());
		}
	}

	private void Send(object msg)
	{
		window.SendWebMessage(JsonSerializer.Serialize(msg, Json));
	}

	private void Progress(string text)
	{
		Send(new
		{
			@event = "progress",
			text = text
		});
	}

	private async Task OnMessage(string json)
	{
		int id = 0;
		try
		{
			JsonNode msg = JsonNode.Parse(json) ?? throw new ArgumentException("empty message");
			id = msg["id"]?.GetValue<int>() ?? 0;
			string cmd = msg["cmd"]?.GetValue<string>() ?? "";
			object? result = cmd switch
			{
				"init" => new
				{
					catalog = Mods.Catalog,
					sounds = Synth.All.Select((Synth.Voice v) => new
					{
						Id = v.Id,
						Name = v.Name,
						Description = v.Description,
						wav = sounds[v.Id]
					}),
					settings = LoadSettings(),
					status = Status(),
					version = Program.Version,
					updated = updated,
					updateFailed = Updater.TakeFailure()
				},
				"status" => Status(),
				"findGame" => FindGame(),
				"pickGame" => PickGame(),
				"plan" => Need().Plan(Wanted(msg)),
				"apply" => await Run(async (Installer inst) =>
				{
					SaveSettings(msg["config"]);
					await inst.Apply(Wanted(msg), http, Progress);
				}),
				"removeAll" => await Run((Installer inst) =>
				{
					inst.RemoveAll(Progress);
					return Task.CompletedTask;
				}),
				"undo" => await Run((Installer inst) =>
				{
					inst.Undo(Progress);
					return Task.CompletedTask;
				}),
				"openAddons" => OpenAddons(),
				"heroes" => Previews.Heroes(NeedGameDir()),
				"heroModel" => Previews.ExportHero(NeedGameDir(), CacheDir, msg["hero"]?.GetValue<string>() ?? ""),
				"openUrl" => Do(() => OpenExternal(msg["url"]?.GetValue<string>() ?? "")),
				"checkUpdate" => await Updater.Check(http),
				"installUpdate" => InstallUpdate(),
				"testDone" when UiTestScript != null => Do(() =>
				{
					string log = msg["log"]?.GetValue<string>() ?? "";
					Console.WriteLine(log);
					ExitCode = msg["failures"]?.GetValue<int>() == 0 ? 0 : 1;
					// After an update the app is a new process whose output and exit code the test can't see.
					File.WriteAllText(Path.Combine(Program.DataDir, "uitest.txt"), "exit " + ExitCode + "\n" + log);
					CloseSoon();
				}),
				_ => throw new ArgumentException("unknown command " + cmd),
			};
			Send(new
			{
				id = id,
				ok = true,
				result = result
			});
		}
		catch (Exception ex)
		{
			Send(new
			{
				id = id,
				ok = false,
				error = ex.Message
			});
		}
	}

	/// <summary>Closes the window once the reply to the page has gone out.</summary>
	private void CloseSoon()
	{
		Task.Delay(300).ContinueWith((Task _) => window.Close());
	}

	/// <summary>"Restart OpenLock": closes the window; Program then hands over to the downloaded version.</summary>
	private object? InstallUpdate()
	{
		// Taken and never given back: no change may start while the window is closing.
		if (Interlocked.Exchange(ref busy, 1) == 1)
		{
			throw new InvalidOperationException("Still working on the last change. Wait for it to finish, then try again.");
		}
		try
		{
			Updater.Prepare();
		}
		catch
		{
			Volatile.Write(ref busy, 0);
			throw;
		}
		CloseSoon();
		return null;
	}

	private static object? Do(Action a)
	{
		a();
		return null;
	}

	private string NeedGameDir()
	{
		return gameDir ?? throw new InvalidOperationException("Deadlock wasn't found. Use \"Find Deadlock\" to pick its folder.");
	}

	private Installer Need()
	{
		if (gameDir == null)
		{
			throw new InvalidOperationException("Deadlock wasn't found. Use \"Find Deadlock\" to pick its folder.");
		}
		return new Installer(gameDir, Program.DataDir);
	}

	private async Task<object> Run(Func<Installer, Task> work)
	{
		if (Interlocked.Exchange(ref busy, 1) == 1)
		{
			throw new InvalidOperationException("Still working on the last change. Wait for it to finish, then try again.");
		}
		try
		{
			await work(Need());
		}
		finally
		{
			Volatile.Write(ref busy, 0);
		}
		return Status();
	}

	private static Dictionary<string, Wanted> Wanted(JsonNode msg)
	{
		return msg["config"].Deserialize<Dictionary<string, Wanted>>(Json) ?? new Dictionary<string, Wanted>();
	}

	private object Status()
	{
		if (gameDir != null && !Game.IsGameDir(gameDir))
		{
			// Moved or uninstalled since the window opened.
			gameDir = Game.Find();
		}
		if (gameDir == null)
		{
			return new
			{
				found = false,
				usual = Game.UsualFolder()
			};
		}
		Installer installer = new Installer(gameDir, Program.DataDir);
		State state = installer.Load();
		return new
		{
			found = true,
			gameDir = gameDir,
			addonsEnabled = installer.AddonsEnabled(),
			notice = Installer.TakeNotice(),
			installed = state.Mods.ToDictionary((KeyValuePair<string, Installed> kv) => kv.Key, (KeyValuePair<string, Installed> kv) => new
			{
				File = kv.Value.File,
				Options = kv.Value.Options,
				outdated = !kv.Value.Key.StartsWith(installer.KeyStart(kv.Key), StringComparison.Ordinal)
			}),
			undo = installer.LastChange()
		};
	}

	/// <summary>"Find Deadlock": look again in the Steam folders first (the game may have been installed or moved since start), ask only if that finds nothing.</summary>
	private object FindGame()
	{
		if (Game.Find() is string found)
		{
			SetGameDir(found);
		}
		return Status();
	}

	private object PickGame()
	{
		string? picked = window.ShowOpenFolder("Pick the Deadlock folder", Game.PickerStart())?.FirstOrDefault();
		if (string.IsNullOrEmpty(picked))
		{
			return Status();
		}
		SetGameDir(Game.Resolve(picked) ?? throw new InvalidOperationException(Game.NotDeadlock(picked)));
		return Status();
	}

	private void SetGameDir(string dir)
	{
		gameDir = dir;
		Directory.CreateDirectory(Program.DataDir);
		File.WriteAllText(GameDirPath, dir);
	}

	private object? OpenAddons()
	{
		string dir = Game.Addons(gameDir ?? throw new InvalidOperationException("Deadlock wasn't found. Use \"Find Deadlock\" to pick its folder."));
		Directory.CreateDirectory(dir);
		OpenWithShell(dir);
		return null;
	}

	private static JsonNode? LoadSettings()
	{
		if (!File.Exists(SettingsPath))
		{
			return null;
		}
		return JsonNode.Parse(File.ReadAllText(SettingsPath));
	}

	private static void SaveSettings(JsonNode? config)
	{
		if (config == null)
		{
			return;
		}
		Directory.CreateDirectory(Program.DataDir);
		File.WriteAllText(SettingsPath, config.ToJsonString());
	}
}
