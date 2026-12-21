using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenLock;

/// <summary>
/// What the player sees when the window can't open (WebKitGTK or libnotify missing on Linux, WebView2 missing or broken on Windows):
/// plain text on the console, a message box or dialog where the system has one, and a log file with the details.
/// </summary>
internal static class Startup
{
	private const string WebView2Page = "https://developer.microsoft.com/microsoft-edge/webview2/";

	public static string LogPath => Path.Combine(Program.DataDir, "error.log");

	/// <summary>The message for an error from opening the window. Says what is missing and what to do.</summary>
	public static string Explain(Exception ex)
	{
		string chain = "";
		for (Exception? e = ex; e != null; e = e.InnerException)
		{
			chain += e.Message + "\n";
		}
		string lower = chain.ToLowerInvariant();
		if (OperatingSystem.IsWindows() && (lower.Contains("webview") || lower.Contains("native code") || lower.Contains("dll")))
		{
			return "OpenLock can't open its window because Microsoft Edge WebView2 is missing or broken.\n\n"
				+ "Install the \"Evergreen Runtime\" from " + WebView2Page + " and start OpenLock again.";
		}
		if (!OperatingSystem.IsWindows() && (lower.Contains("webkit") || lower.Contains("libgtk") || lower.Contains("libnotify") || lower.Contains("shared library")))
		{
			return "OpenLock can't open its window because WebKitGTK 4.1 or libnotify isn't installed.\n\n"
				+ "Install them, then start OpenLock again:\n"
				+ "  Arch, Manjaro:     sudo pacman -S webkit2gtk-4.1 libnotify\n"
				+ "  Debian, Ubuntu:    sudo apt install libwebkit2gtk-4.1-0 libnotify4\n"
				+ "  Fedora:            sudo dnf install webkit2gtk4.1 libnotify\n"
				+ "  openSUSE:          sudo zypper install libwebkit2gtk-4_1-0 libnotify4";
		}
		return "OpenLock can't open its window"
			+ (OperatingSystem.IsWindows() ? ". Restart your PC and try again." : ". Make sure you are in a desktop session (not a plain terminal), then try again.");
	}

	/// <summary>Reports the failure and returns the exit code.</summary>
	public static int Failed(Exception ex)
	{
		string message = Explain(ex);
		string log = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  OpenLock " + Program.Version + "\n" + message + "\n\nDetails:\n" + ex + "\n";
		try
		{
			Directory.CreateDirectory(Program.DataDir);
			File.WriteAllText(LogPath, log);
			message += "\n\nDetails are in " + LogPath;
		}
		catch (Exception)
		{
			// No log file is no reason to hide the message.
		}
		Console.Error.WriteLine(message);
		if (OperatingSystem.IsWindows())
		{
			MessageBoxW(IntPtr.Zero, message, "OpenLock", 0x10);
		}
		else
		{
			Dialog(message);
		}
		return 1;
	}

	/// <summary>Best effort on Linux: zenity (GNOME and most others) or kdialog (KDE, Steam Deck). Without either, the console text is all there is.</summary>
	private static void Dialog(string message)
	{
		foreach ((string tool, string[] args) in new (string, string[])[]
		{
			("zenity", new[] { "--error", "--no-markup", "--title=OpenLock", "--width=520", "--text=" + message }),
			("kdialog", new[] { "--title", "OpenLock", "--error", message }),
		})
		{
			try
			{
				ProcessStartInfo info = new ProcessStartInfo(tool) { UseShellExecute = false };
				foreach (string a in args)
				{
					info.ArgumentList.Add(a);
				}
				using Process? p = Process.Start(info);
				p?.WaitForExit();
				return;
			}
			catch (Exception)
			{
				// Not installed; try the next one.
			}
		}
	}

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
