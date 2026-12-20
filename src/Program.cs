using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OpenLock;

internal static class Program
{
	public static readonly string DataDir = Environment.GetEnvironmentVariable("OPENLOCK_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenLock");

	[STAThread]
	private static int Main(string[] args)
	{
		if (args.Length != 0 && args[0] == "--selftest")
		{
			AttachConsole(-1);
			return SelfTest.Run(args.Skip(1).ToArray()).GetAwaiter().GetResult();
		}
		ApplicationConfiguration.Initialize();
		Application.Run(new MainForm());
		return 0;
	}

	[DllImport("kernel32.dll")]
	private static extern bool AttachConsole(int pid);
}
