using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SkinPlayer.Spotify;

/// <summary>Starts the Spotify app, minimised and without taking the focus, when SMP starts and it isn't running.</summary>
public static class SpotifyLauncher
{
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

    public static bool IsRunning => Process.GetProcessesByName("Spotify").Length > 0;

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

    /// <summary>
    /// Closes the Spotify app on this PC the polite way: its windows are asked to close (as clicking ×), nothing is killed.
    /// If Spotify is set to minimise to the tray on ×, it stays running there.
    /// </summary>
    public static void Close()
    {
        if (Environment.GetEnvironmentVariable("SKINPLAYER_DATA") != null) { Log.Write("spotify: would close it (not in a test folder)"); return; }
        var ids = Process.GetProcessesByName("Spotify").Select(p => (uint)p.Id).ToHashSet(); if (ids.Count == 0) return;
        int asked = 0;
        EnumWindows((h, _) => { GetWindowThreadProcessId(h, out var pid); if (ids.Contains(pid) && GetWindowTextLength(h) > 0) { PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); asked++; } return true; }, IntPtr.Zero); // WM_CLOSE
        Log.Write($"spotify: asked {asked} window(s) to close");
    }
    /// <summary>Windows knows a program for spotify: links, so the Spotify app is on this PC.</summary>
    public static bool Installed { get { try { using var k = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey("spotify"); return IsRunning || k != null || File.Exists(Classic) || Directory.EnumerateDirectories(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages"), "SpotifyAB.SpotifyMusic*").Any(); } catch { return true; } } }
    static string Classic => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Spotify", "Spotify.exe");

    /// <summary>What starting would do now, in words (for the log and tests).</summary>
    public static string Plan() => IsRunning ? "Spotify is already running" : File.Exists(Classic) ? "start " + Classic + " --minimized" : "start the Spotify app (spotify:), then minimise it";

    public static async Task StartAsync()
    {
        if (IsRunning) return;
        if (Environment.GetEnvironmentVariable("SKINPLAYER_DATA") != null) { Log.Write("spotify: would " + Plan() + " (not in a test folder)"); return; }
        var had = GetForegroundWindow();
        try
        {
            Log.Write("spotify: " + Plan());
            if (File.Exists(Classic)) Process.Start(new ProcessStartInfo(Classic, "--minimized") { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Minimized });
            else Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized });
        }
        catch (Exception ex) { Log.Write("spotify: couldn't start it: " + ex.Message); return; }
        // Newer versions may still open their window: minimise it as soon as it appears, and give the focus back.
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(500);
            var w = Process.GetProcessesByName("Spotify").Select(p => { try { return p.MainWindowHandle; } catch { return IntPtr.Zero; } }).FirstOrDefault(h => h != IntPtr.Zero);
            if (w == IntPtr.Zero) continue;
            ShowWindowAsync(w, 7); // minimised, not activated
            if (had != IntPtr.Zero && GetForegroundWindow() == w) SetForegroundWindow(had);
            return;
        }
    }
}
