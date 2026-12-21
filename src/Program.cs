using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace OpenLock;

internal static class Program
{
	public static readonly string DataDir = Environment.GetEnvironmentVariable("OPENLOCK_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenLock");

	public static string Version => (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0").Split('+')[0];

	[STAThread]
	private static int Main(string[] args)
	{
		if (args.Length != 0 && args[0] == "--selftest")
		{
			// The Windows exe is a GUI app, so it has no console of its own; borrow the terminal's.
			if (OperatingSystem.IsWindows())
			{
				AttachConsole(-1);
			}
			return SelfTest.Run(args.Skip(1).ToArray()).GetAwaiter().GetResult();
		}
		if (args.Length >= 2 && args[0] == "--dump-fixture")
		{
			// For tools/preview: the real catalog and sound list, so the fake host matches the app.
			System.Text.Json.JsonSerializerOptions json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true };
			File.WriteAllText(args[1], System.Text.Json.JsonSerializer.Serialize(new
			{
				catalog = Mods.Catalog,
				sounds = Synth.All.Select((Synth.Voice v) => new { v.Id, v.Name, v.Description, seconds = v.Render().Length / (double)Synth.Rate }),
			}, json) + "\n");
			return 0;
		}
		if (args.Length >= 2 && args[0] == "--export-previews")
		{
			// For tools/preview: fills <dir>/previews/ with a few heroes and the hero list.
			if (OperatingSystem.IsWindows())
			{
				AttachConsole(-1);
			}
			string gameDir = args.Length >= 3 ? args[2] : Game.Find() ?? throw new InvalidOperationException("Deadlock not found; pass its folder.");
			foreach (string hero in new[] { "hero_atlas", "hero_haze", "hero_forge" })
			{
				Console.WriteLine(Previews.ExportHero(gameDir, args[1], hero).Url);
			}
			File.WriteAllText(Path.Combine(Previews.Root(args[1]), "heroes.json"), System.Text.Json.JsonSerializer.Serialize(Previews.Heroes(gameDir), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
			return 0;
		}
		if (args.Length == 3 && args[0] == "--finish-update")
		{
			return Updater.Finish(args[1], args[2]);
		}
		try
		{
			AppWindow app = new AppWindow(updated: args.Contains("--updated"));
			app.Run();
			Updater.HandOver();
			return app.ExitCode;
		}
		catch (Exception ex)
		{
			return Startup.Failed(ex);
		}
	}

	[DllImport("kernel32.dll")]
	private static extern bool AttachConsole(int pid);
}
