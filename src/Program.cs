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
		AppWindow app = new AppWindow();
		app.Run();
		return app.ExitCode;
	}

	[DllImport("kernel32.dll")]
	private static extern bool AttachConsole(int pid);
}
