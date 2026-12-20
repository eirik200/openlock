using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace OpenLock;

internal sealed class MainForm : Form
{
	private const string Host = "https://openlock.app/";

	private readonly WebView2 web = new WebView2
	{
		Dock = DockStyle.Fill,
		DefaultBackgroundColor = Color.FromArgb(11, 16, 32)
	};

	private readonly HttpClient http = new HttpClient
	{
		Timeout = TimeSpan.FromMinutes(30L)
	};

	private readonly Dictionary<string, string> sounds = Synth.All.ToDictionary((Synth.Voice v) => v.Id, (Synth.Voice v) => Convert.ToBase64String(Synth.Wav(v.Render())));

	private string? gameDir;

	private bool busy;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private string SettingsPath => Path.Combine(Program.DataDir, "settings.json");

	public MainForm()
	{
		Text = "OpenLock";
		Width = 1180;
		Height = 860;
		MinimumSize = new Size(900, 640);
		StartPosition = FormStartPosition.CenterScreen;
		BackColor = Color.FromArgb(11, 16, 32);
		Controls.Add(web);
		http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenLock/" + Application.ProductVersion.Split('+')[0]);
		string path = Path.Combine(Program.DataDir, "gamedir.txt");
		gameDir = ((File.Exists(path) && Game.IsGameDir(File.ReadAllText(path).Trim())) ? File.ReadAllText(path).Trim() : Game.Find());
		Load += async (object? _, EventArgs _) =>
		{
			await StartWeb();
		};
	}

	private async Task StartWeb()
	{
		CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Program.DataDir, "WebView2"));
		await web.EnsureCoreWebView2Async(environment);
		CoreWebView2 core = web.CoreWebView2;
		core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
		core.Settings.IsStatusBarEnabled = false;
		core.Settings.AreDefaultContextMenusEnabled = false;
		core.AddWebResourceRequestedFilter("https://openlock.app/*", CoreWebView2WebResourceContext.All);
		core.WebResourceRequested += (object? _, CoreWebView2WebResourceRequestedEventArgs e) =>
		{
			string text = "ui/" + new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
			if (text == "ui/")
			{
				text = "ui/index.html";
			}
			Stream manifestResourceStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(text);
			e.Response = ((manifestResourceStream == null) ? core.Environment.CreateWebResourceResponse(null, 404, "Not found", "") : core.Environment.CreateWebResourceResponse(manifestResourceStream, 200, "OK", "Content-Type: " + Mime(text)));
		};
		core.NavigationStarting += (object? _, CoreWebView2NavigationStartingEventArgs e) =>
		{
			if (!e.Uri.StartsWith("https://openlock.app/"))
			{
				e.Cancel = true;
				OpenExternal(e.Uri);
			}
		};
		core.NewWindowRequested += (object? _, CoreWebView2NewWindowRequestedEventArgs e) =>
		{
			e.Handled = true;
			OpenExternal(e.Uri);
		};
		core.WebMessageReceived += async (object? _, CoreWebView2WebMessageReceivedEventArgs e) =>
		{
			await OnMessage(e.WebMessageAsJson);
		};
		core.Navigate("https://openlock.app/index.html");
	}

	private static string Mime(string name)
	{
		return Path.GetExtension(name) switch
		{
			".html" => "text/html; charset=utf-8", 
			".css" => "text/css; charset=utf-8", 
			".js" => "text/javascript; charset=utf-8", 
			".svg" => "image/svg+xml", 
			_ => "application/octet-stream", 
		};
	}

	private static void OpenExternal(string url)
	{
		if (Uri.TryCreate(url, UriKind.Absolute, out Uri result) && result.Scheme == "https")
		{
			Process.Start(new ProcessStartInfo(result.ToString())
			{
				UseShellExecute = true
			});
		}
	}

	private void Send(object msg)
	{
		BeginInvoke(() =>
		{
			web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(msg, Json));
		});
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
		JsonNode msg = JsonNode.Parse(json);
		int id = msg["id"]?.GetValue<int>() ?? 0;
		string text = msg["cmd"]?.GetValue<string>() ?? "";
		try
		{
			Send(new
			{
				id = id,
				ok = true,
				result = text switch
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
						status = Status()
					}, 
					"status" => Status(), 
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
					"openUrl" => Do(() =>
					{
						OpenExternal(msg["url"].GetValue<string>());
					}), 
					_ => throw new ArgumentException("unknown command " + text), 
				}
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

	private static object? Do(Action a)
	{
		a();
		return null;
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
		if (busy)
		{
			throw new InvalidOperationException("Still working on the last change.");
		}
		busy = true;
		try
		{
			await Task.Run(() => work(Need()));
		}
		finally
		{
			busy = false;
		}
		return Status();
	}

	private static Dictionary<string, Wanted> Wanted(JsonNode msg)
	{
		return msg["config"].Deserialize<Dictionary<string, Wanted>>(Json) ?? new Dictionary<string, Wanted>();
	}

	private object Status()
	{
		if (gameDir == null)
		{
			return new
			{
				found = false
			};
		}
		Installer installer = new Installer(gameDir, Program.DataDir);
		State state = installer.Load();
		string build = Game.BuildId(gameDir);
		return new
		{
			found = true,
			gameDir = gameDir,
			addonsEnabled = installer.AddonsEnabled(),
			installed = state.Mods.ToDictionary((KeyValuePair<string, Installed> kv) => kv.Key, (KeyValuePair<string, Installed> kv) => new
			{
				File = kv.Value.File,
				Options = kv.Value.Options,
				outdated = !kv.Value.Key.StartsWith(build + "|")
			}),
			undo = installer.LastChange()
		};
	}

	private object PickGame()
	{
		using FolderBrowserDialog folderBrowserDialog = new FolderBrowserDialog
		{
			Description = "Pick the Deadlock folder (the one that contains \"game\")",
			UseDescriptionForTitle = true
		};
		{
			if (folderBrowserDialog.ShowDialog(this) != DialogResult.OK)
			{
				return Status();
			}
			string text = folderBrowserDialog.SelectedPath;
			for (DirectoryInfo directoryInfo = new DirectoryInfo(text); directoryInfo != null; directoryInfo = directoryInfo.Parent)
			{
				if (Game.IsGameDir(directoryInfo.FullName))
				{
					text = directoryInfo.FullName;
					break;
				}
			}
			if (!Game.IsGameDir(text))
			{
				throw new InvalidOperationException("That folder doesn't contain Deadlock (game\\citadel\\gameinfo.gi is missing).");
			}
			gameDir = text;
			Directory.CreateDirectory(Program.DataDir);
			File.WriteAllText(Path.Combine(Program.DataDir, "gamedir.txt"), text);
			return Status();
		}
	}

	private object? OpenAddons()
	{
		string text = Game.Addons(gameDir ?? throw new InvalidOperationException("Deadlock wasn't found."));
		Directory.CreateDirectory(text);
		Process.Start(new ProcessStartInfo("explorer.exe", "\"" + text + "\"")
		{
			UseShellExecute = true
		});
		return null;
	}

	private JsonNode? LoadSettings()
	{
		if (!File.Exists(SettingsPath))
		{
			return null;
		}
		return JsonNode.Parse(File.ReadAllText(SettingsPath));
	}

	private void SaveSettings(JsonNode config)
	{
		Directory.CreateDirectory(Program.DataDir);
		File.WriteAllText(SettingsPath, config.ToJsonString());
	}
}
