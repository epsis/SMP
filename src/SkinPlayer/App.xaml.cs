using System.Windows;

namespace SkinPlayer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, ex) => { Log.Write("UNHANDLED: " + ex.Exception); ex.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Write("UNOBSERVED: " + ex.Exception); ex.SetObserved(); };
        base.OnStartup(e); Log.Trim();

        if (e.Args is ["--test", var input, var output])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = Skins.SkinTester.RunAsync(input, output).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown()));
            return;
        }
        if (e.Args is ["--play", var skin, var steps, var shots])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = Skins.SkinTester.PlayAsync(skin, steps, shots).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown()));
            return;
        }
        if (e.Args is ["--synctest", var syncDir]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SeekTest.RunAsync(syncDir).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown())); return; }
        if (e.Args is ["--window2", var winDir2]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SkinTester.Window2Async(winDir2); return; }
        if (e.Args is ["--apitest", var apiDir]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SkinTester.ApiTestAsync(apiDir).ContinueWith(t => Dispatcher.BeginInvoke(() => { if (t.Exception != null) File.WriteAllText(Path.Combine(apiDir, "error.txt"), t.Exception.ToString()); Shutdown(); })); return; }
        if (e.Args is ["--libscan", var scanDir, var scanMusic]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SkinTester.LibraryScanAsync(scanDir, scanMusic).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown())); return; }
        if (e.Args is ["--libtest", var libDir]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SkinTester.LibraryTestAsync(libDir).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown())); return; }
        if (e.Args is ["--eqtest", var eqDir, .. var eqSongs]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SoundTest.RunAsync(eqDir, eqSongs).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown())); return; }
        if (e.Args is ["--setup", var setupDir, var setupSkins]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SkinTester.SetupAsync(setupDir, setupSkins).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown())); return; }
        if (e.Args is ["--window", var winDir]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SkinTester.WindowAsync(winDir).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown())); return; }
        if (e.Args is ["--apicheck", var apiOut]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Spotify.ApiCheck.RunAsync(apiOut).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown())); return; }
        if (e.Args is ["--customise", var cshots, var csteps]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SkinTester.CustomiseAsync(cshots, csteps).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown())); return; }
        if (e.Args is ["--visuals", var pics, var script]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SkinTester.VisualsAsync(pics, script).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown())); return; }
        if (e.Args is ["--originals", var results]) { Visuals.Originals.Probe(results); Shutdown(); return; }
        if (e.Args is ["--sound", var report])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = Skins.SkinTester.SoundAsync(report).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown()));
            return;
        }
        if (e.Args is ["--gallery", var pictures])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = Skins.SkinTester.GalleryAsync(pictures).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown()));
            return;
        }
        if (e.Args is ["--quittest", var quitSkin, var quitMs, var quitHow]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SkinTester.QuitAsync(quitSkin, int.Parse(quitMs), quitHow); return; }
        if (e.Args is ["--rescue", var rescueDir, var rescueSkins]) { ShutdownMode = ShutdownMode.OnExplicitShutdown; _ = Skins.SkinTester.RescueAsync(rescueDir, rescueSkins.Split('|')); return; }
        // From the taskbar button's right-click list, or started again: the SMP already running does it
        bool shift = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0;
        var what = e.Args is ["--do", var w] ? w : shift ? "skins" : e.Args is [var f] && f.EndsWith(".wmz", StringComparison.OrdinalIgnoreCase) && File.Exists(f) ? "open|" + Path.GetFullPath(f) : "show";
        if (SingleInstance.Tell(what) || Environment.GetEnvironmentVariable("SKINPLAYER_OFFSCREEN") == "1") { Shutdown(); return; }
        if (what is "options" or "skins") { new MainWindow().Start(null, what); return; }
        // Without a file, the skin used last comes back. Holding Shift starts with the plain window instead.
        var last = e.Args is [var file] && file.EndsWith(".wmz", StringComparison.OrdinalIgnoreCase) ? file : Settings.Current.LastSkin;
        if (!File.Exists(last) || (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0) last = null;
        new MainWindow().Start(last);
    }
}
