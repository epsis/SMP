using System.Text;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace SkinPlayer.Skins;

/// <summary>
/// Developer tool: SkinPlayer.exe --test &lt;skin.wmz or folder&gt; &lt;output folder&gt;
/// Opens every view of each skin off screen with a pretend player, saves a picture of it and lists what went wrong.
/// </summary>
static class SkinTester
{
    public static async Task RunAsync(string input, string output)
    {
        var report = new StringBuilder();
        var skins = Directory.Exists(input) ? Directory.GetFiles(input, "*.wmz").Order().ToArray() : [input];
        foreach (var path in skins)
        {
            report.AppendLine("## " + Path.GetFileNameWithoutExtension(path));
            try
            {
                var package = new SkinPackage(path);
                var folder = Path.Combine(output, package.Name);
                Directory.CreateDirectory(folder);
                var views = await RunViewAsync(package, null, folder, report);
                foreach (var v in views.Skip(1).Where(v => v != "").Distinct(StringComparer.OrdinalIgnoreCase))
                    if (!File.Exists(Path.Combine(folder, Safe(v) + ".png"))) await RunViewAsync(package, v, folder, report);
            }
            catch (Exception ex) { report.AppendLine("  FAILED " + ex.Message); }
            File.WriteAllText(Path.Combine(output, "report.txt"), report.ToString());
        }
    }

    /// <summary>
    /// SkinPlayer.exe --play &lt;skin.wmz&gt; "click 10 20; drag 1 2 3 4; hover 5 6; wait 300; shot name; screen name" &lt;output folder&gt;
    /// Uses the first visible view and the pretend player, and writes what the player was told to steps.txt.
    /// "screen" shows the window over a striped backdrop and photographs just that patch of the screen.
    /// </summary>
    public static async Task PlayAsync(string skin, string steps, string output)
    {
        var log = new StringBuilder();
        try
        {
            Directory.CreateDirectory(output);
            var player = new DemoPlayer { Laggy = true };
            string? use = null;
            ISkinPlayer plays = player;
            if (Environment.GetEnvironmentVariable("SKINPLAYER_MUSIC") is { Length: > 0 } music)
            {   // with a test music folder: the Library tab, and files played muted
                Settings.Current.MusicFolders = [music]; Library.LocalLibrary.Current.Start();
                for (int i = 0; i < 100 && (Library.LocalLibrary.Current.Count == 0 || Library.LocalLibrary.Current.Progress != ""); i++) await Task.Delay(100);
                var mixed = new Library.MixedPlayer(player, Library.LocalLibrary.Current); mixed.Local.Muted = true; plays = mixed;
            }
            WebTips.InTests = true; var session = new SkinSession(new SkinPackage(skin), plays) { IsTest = true };
            session.EngineMessage += (v, m) => log.AppendLine($"  [{v}] {m}");
            session.Start();
            for (int i = 0; i < 100 && !session.Windows.Any(w => w.EngineReady && w.IsPlaced); i++) await Task.Delay(100);
            await Task.Delay(600);
            foreach (var step in steps.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var a = step.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var w = session.Windows.FirstOrDefault(x => x.IsPlaced && (use == null || x.ViewId.Equals(use, StringComparison.OrdinalIgnoreCase)));
                if (a[0] == "use") { use = a[1]; for (int i = 0; i < 40 && !session.Windows.Any(x => x.ViewId.Equals(use, StringComparison.OrdinalIgnoreCase) && x.EngineReady); i++) await Task.Delay(100); continue; }
                if (w == null) { log.AppendLine("no window left"); break; }
                Task Mouse(string type, string x, string y, int buttons) => Task.WhenAny(Task.Delay(1000), w.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    $"{{\"type\":\"{type}\",\"x\":{x},\"y\":{y},\"button\":\"{(type == "mouseMoved" && buttons == 0 ? "none" : "left")}\",\"buttons\":{buttons},\"clickCount\":1}}"));
                switch (a[0])
                {
                    case "wait": await Task.Delay(int.Parse(a[1])); break;
                    case "js": log.AppendLine("js: " + await w.Core.ExecuteScriptAsync("(()=>{try{const{seenBox,hit,S,all,ids,view,evaluate,anims,bitmaps,loading,files,pos,image,spot,player,hit0,watchFrames}=window.engine;S.lastInput=performance.now();return " + step[3..].Replace('¦', ';') + "}catch(e){return String(e)}})()")); break;
                    case "tap": // tap <element> [slider fraction]
                        var at = System.Text.Json.JsonDocument.Parse(await w.Core.ExecuteScriptAsync($"window.engine.spot(window.engine.ids.get('{a[1]}')||'{a[1]}'{(a.Length > 2 ? "," + a[2] : "")})")).RootElement;
                        if (at.ValueKind != System.Text.Json.JsonValueKind.Array) { log.AppendLine($"{step}: can't be reached"); continue; }
                        string tx = at[0].ToString(), ty = at[1].ToString(); await Mouse("mouseMoved", tx, ty, 0); await Mouse("mousePressed", tx, ty, 1); await Task.Delay(160); await Mouse("mouseReleased", tx, ty, 0); break;
                    case "nudge": // nudge <dx> <dy>: moves this window the way dragging it does, then logs where every window is
                        session.BeginMove(w); Place.By(w, int.Parse(a[1]), int.Parse(a[2])); await Task.Delay(200); session.EndMove();
                        log.AppendLine("windows: " + string.Join(", ", session.Windows.Where(x => x.IsPlaced).Select(x => $"{x.ViewId}@{Place.Of(x).X},{Place.Of(x).Y}").Concat(session.Companions.Select(c => $"browse@{Place.Of(c).X},{Place.Of(c).Y}")))); break;
                    case "tip": { var tp = WebTips.Last?.Tip; var cp = SkinWindow.MouseNow; log.AppendLine(tp?.IsOpen == true ? $"tip: \"{((System.Windows.Controls.TextBlock)tp.Content).Text}\" at {tp.PointToScreen(new(0, 0))}, mouse at {cp.X},{cp.Y}, scale {System.Windows.Media.VisualTreeHelper.GetDpi(tp).DpiScaleX}" : "tip: none"); break; }
                    case "lock": session.SetLockWindows(a[1] == "on"); break;
                    case "left": await player.SeekAsync(player.State.Duration - TimeSpan.FromSeconds(double.Parse(a[1]))); break; // left <seconds>: near the end of the song
                    case "pause": await player.PauseAsync(); break;
                    case "devices": log.AppendLine("devices: " + string.Join(", ", (await player.GetDevicesAsync()).Select(d => d.Name + (d.Active ? "*" : "")))); break;
                    case "transfer": await player.TransferAsync(a[1]); break;
                    case "launch": log.AppendLine("launch: " + Spotify.SpotifyLauncher.Plan()); break;
                    case "resume": await player.PlayAsync(); break;
                    case "next": await player.NextAsync(); break;
                    case "playitem": { var pq = player.Queue; int pi = pq.ToList().FindIndex(x => x.Title == string.Join(" ", a.Skip(1))); if (pi >= 0) await player.PlayItemAsync(pi, pq[pi].Uri); else log.AppendLine("playitem: not found"); break; }
                    case "shuffle": await player.SetShuffleAsync(a[1] == "on"); break;
                    case "text": session.SetOwnTextScale(double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture)); break;
                    case "mainwin": log.AppendLine($"mainwin: {session.MainViewId} visible={session.MainWindow?.IsVisible} placed={session.MainWindow?.IsPlaced} views=" + string.Join(",", Application.Current.Windows.OfType<SkinWindow>().Select(w => $"{w.Title}:{w.IsPlaced}"))); break;
                    case "noq": if (player is DemoPlayer nq) nq.ClearSpotifyQueue(); break;
                    case "offline": if (player is DemoPlayer o) o.Offline = a[1] == "on"; break;
                    case "held": log.AppendLine("held: " + string.Join(", ", player.Held.Items.Select(h => h.Title)) + (player is DemoPlayer hp ? " || handed " + string.Join(", ", hp.Handed) + " || plays " + string.Join(", ", hp.Plays) : "") + " || now " + player.State.Title + " || list " + (player is DemoPlayer rj ? "[" + rj.Rejoin.Describe + "] " : "") + string.Join(", ", player.Queue.Take(6).Select(q => q.Title + (q.Held ? "[h]" : q.Queued ? "[q]" : "")))); break;
                    case "follow": w.Post($"{{\"t\":\"{(a.Length > 3 ? "resizeEnd" : "resizeMove")}\",\"dx\":{a[1]},\"dy\":{a[2]}}}"); break; // follow <dx> <dy> [end]: what the app sends while resizing
                    case "open": session.OpenView(a[1]); break; // open <view>: another window of the skin
                    case "look": log.AppendLine("look: " + await session.LookAsync()); break; // can anything of the skin be seen?
                    case "post": w.Post(string.Join(' ', a[1..])); break; // post <json>: a message from the app
                    case "browse": session.OpenBrowse(); break; // the Browse window; bjs runs script in it, bshot takes its picture
                    case "bjs": log.AppendLine("bjs: " + await session.BrowseWindow!.Core.ExecuteScriptAsync(string.Join(' ', a[1..]).Replace('¦', ';'))); break;
                    case "bshot": { using var f = File.Create(Path.Combine(output, a[1] + ".png")); await session.BrowseWindow!.Core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, f); break; }
                    case "done": if (player is DemoPlayer dp) log.AppendLine("done: " + string.Join(" | ", dp.DemoBrowser.Done) + " || now " + dp.State.Title + " || queue " + string.Join(", ", dp.Queue.Where(q => q.Queued).Select(q => q.Title))); break;
                    case "zoom": session.SetZoom(double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture)); break;
                    case "wheel": await w.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mouseWheel\",\"x\":{a[1]},\"y\":{a[2]},\"deltaX\":0,\"deltaY\":{a[3]},\"modifiers\":2}}"); break;
                    case "song": // song <n> [ms]: double-clicks row n of the playlist (0 = playing now), like "real"
                        var spot = System.Text.Json.JsonDocument.Parse(await w.Core.ExecuteScriptAsync($"(()=>{{const r=[...document.querySelectorAll('.row[data-i]')].find(x=>x.dataset.i=='{a[1]}'&&x.offsetParent);if(!r)return null;r.scrollIntoView({{block:'nearest'}});const b=r.getBoundingClientRect();return [Math.round(b.x+Math.min(30,b.width/2)),Math.round(b.y+b.height/2)]}})()")).RootElement;
                        if (spot.ValueKind != System.Text.Json.JsonValueKind.Array) { log.AppendLine(step + ": no such row"); continue; }
                        a = ["real", spot[0].ToString(), spot[1].ToString(), "2", a.Length > 2 ? a[2] : "150"]; goto case "real";
                    case "heart": // heart <n>: clicks the heart of row n, or the one at the song title when there is no n
                        var hs = System.Text.Json.JsonDocument.Parse(await w.Core.ExecuteScriptAsync($"(()=>{{const r=document.querySelector('{(a.Length > 1 ? $".row .like[data-i=\"{a[1]}\"]" : "#heart")}');if(!r)return null;const b=r.getBoundingClientRect();return [Math.round(b.x+b.width/2),Math.round(b.y+b.height/2)]}})()")).RootElement;
                        if (hs.ValueKind != System.Text.Json.JsonValueKind.Array) { log.AppendLine(step + ": no heart"); continue; }
                        a = ["real", hs[0].ToString(), hs[1].ToString(), "1", "100"]; goto case "real";
                    case "hotkey": // the real message Windows sends for Ctrl+Alt+L
                        using (var keys = new LikeHotkey(session.Player, () => session.MainWindow)) { keys.Press(); await Task.Delay(500); log.AppendLine($"hotkey: taken={LikeHotkey.Taken} liked={session.Player.State.Liked}"); if (keys.Message is { } note) { var rt = new System.Windows.Media.Imaging.RenderTargetBitmap((int)note.ActualWidth, (int)note.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); rt.Render((System.Windows.Media.Visual)note.Content); var pe = new System.Windows.Media.Imaging.PngBitmapEncoder(); pe.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rt)); using var pf = File.Create(Path.Combine(output, "note.png")); pe.Save(pf); } await Task.Delay(1800); }
                        break;
                    case "real": // real <x> <y> <clicks> <ms between>: goes through WPF's input queue, the way a real mouse arrives
                        var source = PresentationSource.FromVisual(w)!; var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w);
                        int rx = (int)(double.Parse(a[1]) * session.Zoom * dpi.DpiScaleX), ry = (int)(double.Parse(a[2]) * session.Zoom * dpi.DpiScaleY);
                        Feed(source, 0x12, rx, ry); await Task.Delay(60); // activate + move
                        for (int n = 0; n < int.Parse(a[3]); n++) { Feed(source, 0x40, rx, ry); await Task.Delay(40); Feed(source, 0x80, rx, ry); await Task.Delay(int.Parse(a[4])); }
                        break;
                    case "dbl":
                        await Mouse("mouseMoved", a[1], a[2], 0);
                        for (int n = 1; n <= 2; n++) foreach (var type in new[] { "mousePressed", "mouseReleased" })
                            await w.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"{type}\",\"x\":{a[1]},\"y\":{a[2]},\"button\":\"left\",\"buttons\":{(type == "mousePressed" ? 1 : 0)},\"clickCount\":{n}}}");
                        break;
                    case "hover": await Mouse("mouseMoved", a[1], a[2], 0); break;
                    case "click": await Mouse("mouseMoved", a[1], a[2], 0); await Mouse("mousePressed", a[1], a[2], 1); await Mouse("mouseReleased", a[1], a[2], 0); break;
                    case "menu":
                        await w.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mousePressed\",\"x\":{a[1]},\"y\":{a[2]},\"button\":\"right\",\"buttons\":2,\"clickCount\":1}}");
                        await w.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mouseReleased\",\"x\":{a[1]},\"y\":{a[2]},\"button\":\"right\",\"buttons\":0,\"clickCount\":1}}");
                        await Task.Delay(400);
                        var open = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(x => x.RootVisual).OfType<FrameworkElement>().Select(x => x.Parent).OfType<System.Windows.Controls.Primitives.Popup>().Select(x => x.Child).OfType<System.Windows.Controls.ContextMenu>().FirstOrDefault(x => x.IsOpen);
                        log.AppendLine("menu: " + (open == null ? "not open" : string.Join(" | ", open.Items.OfType<System.Windows.Controls.MenuItem>().Select(x => x.Header + (x.IsEnabled ? "" : " (off)") + (x.HasItems ? " [" + string.Join(", ", x.Items.OfType<System.Windows.Controls.MenuItem>().Select(y => (y.IsChecked ? "*" : "") + (y.Header as System.Windows.Controls.TextBlock)?.Text + (y.Header as string))) + "]" : "")))));
                        if (open != null && a.Length > 3 && open.Items.OfType<System.Windows.Controls.MenuItem>().FirstOrDefault(x => (x.Header?.ToString() ?? "").StartsWith(string.Join(' ', a[3..]))) is { } pick) { pick.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent)); log.AppendLine("picked: " + pick.Header); } // menu x y <start of an item>: clicks it
                        if (open != null && a.Length == 3)
                        {   // a picture of the menu and of its Size submenu
                            static void Snap(FrameworkElement e, string file) { e.UpdateLayout(); var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(Math.Max(1, (int)e.ActualWidth), Math.Max(1, (int)e.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render(e); var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp)); using var f = File.Create(file); enc.Save(f); }
                            Snap(open, Path.Combine(output, "menu.png"));
                            if (open.Items.OfType<System.Windows.Controls.MenuItem>().FirstOrDefault(x => x.Header?.ToString() == "Size") is { } sz)
                            {
                                sz.IsSubmenuOpen = true; await Task.Delay(300);
                                if (sz.Template?.FindName("PART_Popup", sz) is System.Windows.Controls.Primitives.Popup pp && pp.Child is FrameworkElement ch) Snap(ch, Path.Combine(output, "menu-size.png"));
                                sz.IsSubmenuOpen = false;
                            }
                        }
                        if (open != null) open.IsOpen = false;
                        break;
                    case "drag": await Mouse("mouseMoved", a[1], a[2], 0); await Mouse("mousePressed", a[1], a[2], 1);
                        for (int i = 1; i <= 40; i++) { await Mouse("mouseMoved", (int.Parse(a[1]) + (int.Parse(a[3]) - int.Parse(a[1])) * i / 40).ToString(), (int.Parse(a[2]) + (int.Parse(a[4]) - int.Parse(a[2])) * i / 40).ToString(), 1); await Task.Delay(10); }
                        await Mouse("mouseReleased", a[3], a[4], 0); break;
                    case "shot":
                        using (var ms = new MemoryStream()) { await w.Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms); File.WriteAllBytes(Path.Combine(output, a[1] + ".png"), ms.ToArray()); }
                        break;
                    case "screen": await ScreenAsync(w, Path.Combine(output, a[1] + ".png")); break;
                }
                await Task.Delay(350);
                var s = player.State;
                log.AppendLine($"{step} -> playing={s.IsPlaying} title={s.Title} pos={s.LivePosition.TotalSeconds:0} vol={s.Volume} dur={s.Duration.TotalSeconds:0} shuffle={s.Shuffle} repeat={s.Repeat} window={w.Width:0}x{w.Height:0}@{w.Left:0},{w.Top:0} windows={session.Windows.Count}");
            }
            session.End(false);
        }
        catch (Exception ex) { log.AppendLine(ex.ToString()); }
        File.WriteAllText(Path.Combine(output, "steps.txt"), log.ToString());
    }

    /// <summary>SkinPlayer.exe --gallery &lt;output folder&gt;: opens the skin chooser off screen, waits for all previews and photographs it.</summary>
    public static async Task GalleryAsync(string output)
    {
        Directory.CreateDirectory(output);
        var log = new StringBuilder(); var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var w = new Customise(null, () => null, Customise.Tab.Skins) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false }; var g = w.Skins; w.SkinChosen += p => log.AppendLine("chosen: " + p);
            var all = SkinLibrary.Current.Cards; var rough = new TaskCompletionSource(); int some = 0;
            void Seen(SkinCard? c) { if (all.Count > 0 && all.All(x => x.Looked)) rough.TrySetResult(); if (c?.Done == true && ++some == 12) log.AppendLine($"12 real previews after {watch.Elapsed.TotalSeconds:0.0} s"); }
            SkinLibrary.Current.Changed += Seen;
            w.Show(); await Task.WhenAny(rough.Task, Task.Delay(60000)); log.AppendLine($"all {all.Count} cards have a picture after {watch.Elapsed.TotalSeconds:0.0} s");
            await Task.Delay(60); Shoot("start");
            foreach (var (c, n) in all.Select((c, n) => (c, n))) if (!c.Done && c.Picture is System.Windows.Media.Imaging.BitmapSource q) { var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(q)); Directory.CreateDirectory(Path.Combine(output, "quick")); using var f = File.Create(Path.Combine(output, "quick", n.ToString("000") + ".png")); e.Save(f); }
            while (SkinLibrary.Current.Left > 0 && watch.Elapsed < TimeSpan.FromMinutes(12)) await Task.Delay(100);
            log.AppendLine($"all {all.Count} real previews after {watch.Elapsed.TotalSeconds:0.0} s");
            await Task.Delay(500); Shoot("done");
            foreach (var c in all) log.AppendLine($"{(c.Picture == null ? "NO PICTURE" : "ok")} {c.Name} {c.PictureFile}");
            g.Search.Text = "half"; await Task.Delay(700); Shoot("search");
            g.ApplyBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(300);

            void Shoot(string name)
            {
                var root = (FrameworkElement)w.Content; var b = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                var v = new System.Windows.Media.DrawingVisual(); using (var d = v.RenderOpen()) { d.DrawRectangle(w.Background, null, new(0, 0, w.ActualWidth, w.ActualHeight)); }
                b.Render(v); b.Render(root);
                var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b));
                using var f = File.Create(Path.Combine(output, name + ".png")); e.Save(f);
            }
        }
        catch (Exception ex) { log.AppendLine(ex.ToString()); }
        File.WriteAllText(Path.Combine(output, "gallery.txt"), log.ToString());
    }

    /// <summary>"--window2 &lt;folder&gt;": the real main panel on the Now playing page (not connected: no sign-in), off screen.</summary>
    public static async Task Window2Async(string dir)
    {
        Directory.CreateDirectory(dir); Environment.SetEnvironmentVariable("SKINPLAYER_OFFSCREEN", "1");
        Settings.Current.LikeHotkey = false; Settings.Current.StartSpotify = false; Settings.Current.WindowBounds = [-32000, 3000, 1000, 700];
        var mw = new MainWindow(); var c = mw.OpenCustomise(Customise.Tab.Skins); c.ShowInTaskbar = false; await Task.Delay(2000);
        var root = (FrameworkElement)c.Content; var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp)); using (var f = File.Create(Path.Combine(dir, "real.png"))) enc.Save(f);
        var again = mw.OpenCustomise(Customise.Tab.Options);
        File.WriteAllText(Path.Combine(dir, "window2.txt"), $"same window: {ReferenceEquals(c, again)}, page {again.Showing}, at {c.Left},{c.Top}");
        Environment.Exit(0); // the real window would end the program on closing anyway
    }

    /// <summary>"--window &lt;folder&gt;": the SMP window, off screen, on each page in turn; a picture of the pages WPF draws itself.</summary>
    /// <summary>
    /// "--setup &lt;folder&gt; &lt;skin files separated by |&gt;": the setup guide, off screen, with a pretend sign-in (the first try fails, the
    /// second works): a picture of each step, the skins added, one chosen. Nothing touches Spotify.
    /// </summary>
    public static async Task SetupAsync(string dir, string skins)
    {
        Directory.CreateDirectory(dir); var log = new System.Text.StringBuilder(); int tries = 0; bool signed = false;
        log.AppendLine($"before: setupDone={Settings.Current.SetupDone} skins folder={Settings.AppSkins} folders={string.Join(" ; ", Settings.Current.SkinFolders)}");
        var s = new SetupWindow(() => signed, async () => { await Task.Delay(300); if (++tries > 1) signed = true; }) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = 3000 };
        string? chosen = null; s.SkinChosen += p => { chosen = p; log.AppendLine("chosen: " + p); s.SkinLoaded(true); };
        s.Show(); await Task.Delay(1200);
        void Shoot(string name)
        {
            var root = (FrameworkElement)s.Content; var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render(root);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp)); using var f = File.Create(Path.Combine(dir, name + ".png")); enc.Save(f);
        }
        Shoot("1-welcome");
        s.GoTo(1); await Task.Delay(300); Shoot("2-link");
        await s.LinkAsync(); await Task.Delay(200); Shoot("2-link-failed"); log.AppendLine("first link: signed=" + signed);
        await s.LinkAsync(); await Task.Delay(200); Shoot("2-link-done"); log.AppendLine("second link: signed=" + signed);
        s.GoTo(2); await Task.Delay(300); Shoot("3-skins-before");
        await s.AddAsync(skins.Split('|', StringSplitOptions.RemoveEmptyEntries)); await Task.Delay(300); Shoot("3-skins-added");
        s.GoTo(3); await Task.Delay(4000); Shoot("4-choose");
        var first = SkinLibrary.Current.Cards.FirstOrDefault(c => c.Path.StartsWith(Settings.AppSkins, StringComparison.OrdinalIgnoreCase));
        log.AppendLine($"cards: {SkinLibrary.Current.Cards.Count}, in the program's folder: {SkinLibrary.Current.Cards.Count(c => c.Path.StartsWith(Settings.AppSkins, StringComparison.OrdinalIgnoreCase))}");
        if (first != null) { s.Gallery.Cards_Pick(first); await Task.Delay(500); }
        log.AppendLine($"after: setupDone={Settings.Current.SetupDone} closed={!s.IsVisible} chosen={chosen}");
        File.WriteAllText(Path.Combine(dir, "setup.txt"), log.ToString());
    }

    /// <summary>
    /// "--libtest &lt;folder&gt;": makes a few test songs (tones, tagged by Windows) in &lt;folder&gt;\music, reads them into the
    /// Library, asks the Library pages, and plays through a mixed queue (files muted, the pretend Spotify) — writing what
    /// happened to libtest.txt. Nothing touches Spotify or your real music.
    /// </summary>
    public static async Task LibraryTestAsync(string dir)
    {
        var log = new StringBuilder(); void L(string s) { log.AppendLine($"{DateTime.Now:HH:mm:ss.f} {s}"); File.WriteAllText(Path.Combine(dir, "libtest.txt"), log.ToString()); }
        try
        {
            var music = Path.Combine(dir, "music"); Directory.CreateDirectory(music);
            await MakeSongsAsync(music, L);
            Settings.Current.MusicFolders = [music];
            var lib = Library.LocalLibrary.Current; lib.Start();
            for (int i = 0; i < 200 && (lib.Count == 0 || lib.Progress != ""); i++) await Task.Delay(100);
            L($"scanned: {lib.Count} songs; {string.Join(" | ", lib.Songs.OrderBy(s => s.Path).Select(s => $"{Path.GetFileName(s.Path)} = '{s.Title}' by '{s.Artist}' on '{s.Album}' #{s.Track} {s.Genre} {s.Year} {s.Ms}ms art={(s.Art != "" ? "yes" : "no")}"))}");
            var demo = new DemoPlayer(); var mixed = new Library.MixedPlayer(demo, lib); mixed.Local.Muted = true;
            async Task<System.Text.Json.Nodes.JsonObject> Ask(string json) => await mixed.Browser.AskAsync(System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject());
            string Names(System.Text.Json.Nodes.JsonObject r) => r["error"] is { } e ? "error " + e : string.Join(", ", (r["items"] as System.Text.Json.Nodes.JsonArray ?? []).Select(x => x!["name"] + (x["kind"]?.ToString() == "track" ? "" : $" ({x["kind"]}: {x["sub"]})")));
            foreach (var what in new[] { "albums", "artists", "songs", "genres", "folders" }) L($"list {what}: " + Names(await Ask($"{{\"op\":\"list\",\"what\":\"{what}\",\"lib\":true}}")));
            var albums = (await Ask("{\"op\":\"list\",\"what\":\"albums\",\"lib\":true}"))["items"]!.AsArray();
            var firstAlbum = albums[0]!["uri"]!.ToString();
            var opened = await Ask($"{{\"op\":\"open\",\"uri\":\"{firstAlbum}\"}}"); L($"open {albums[0]!["name"]}: head {opened["head"]?["name"]} · {opened["head"]?["sub"]}; songs: {Names(opened)}");
            var folder = (await Ask("{\"op\":\"list\",\"what\":\"folders\",\"lib\":true}"))["items"]![0]!["uri"]!.ToString();
            L("open folder: " + Names(await Ask($"{{\"op\":\"open\",\"uri\":\"{folder}\"}}")));
            L("search 'blue': " + Names(await Ask("{\"op\":\"search\",\"q\":\"blue\",\"type\":\"track\",\"lib\":true}")));
            L("search artist 'test': " + Names(await Ask("{\"op\":\"search\",\"q\":\"test\",\"type\":\"artist\",\"lib\":true}")));
            L("spotify still answers: " + Names(await Ask("{\"op\":\"list\",\"what\":\"playlists\"}")).Split(',')[0]);
            string Now() { var s = mixed.State; return $"now '{s.Title}' by {s.Artist} {(s.IsPlaying ? "playing" : "paused")} {s.LivePosition.TotalSeconds:0.0}/{s.Duration.TotalSeconds:0.0}s local={mixed.LocalActive} spotify={(demo.State.IsPlaying ? "playing" : "paused")} '{demo.State.Title}' feed={(Visuals.AudioFeed.ListenToMe?.Invoke() == true ? "SMP" : "Spotify")}"; }
            string Q() => string.Join(", ", mixed.Queue.Take(6).Select(q => q.Title + (q.Held ? "*" : "")));

            // 1. an album from the Library: Spotify pauses, the album plays here and goes on by itself
            var song1 = opened["items"]![0]!; L("before: " + Now());
            L("play album: " + (await Ask($"{{\"op\":\"play\",\"uri\":\"{song1["uri"]}\",\"context\":\"{firstAlbum}\",\"name\":\"{albums[0]!["name"]}\"}}")).ToJsonString());
            await Task.Delay(1500); L("playing: " + Now() + " | up next: " + Q() + " | context " + mixed.ContextName);
            await mixed.PauseAsync(); await Task.Delay(300); L("pause: " + Now());
            await mixed.PlayAsync(); await mixed.SeekAsync(TimeSpan.FromSeconds(3)); await Task.Delay(400); L("seek 3s: " + Now());
            await mixed.NextAsync(); await Task.Delay(600); L("next: " + Now());
            await mixed.PreviousAsync(); await Task.Delay(600); L("previous: " + Now());
            for (int i = 0; i < 40 && mixed.State.Title == opened["items"]![0]!["name"]!.ToString(); i++) await Task.Delay(250);
            L("after the song ended: " + Now());
            // 2. Spotify started some other way takes over
            await Task.Delay(4200); await demo.PlayAsync(); await Task.Delay(800); L("Spotify played elsewhere: " + Now());

            // 3. a mixed queue: file, Spotify song, file (nothing queued in the pretend Spotify itself)
            demo.ClearSpotifyQueue();
            var songs = lib.Songs.OrderBy(s => s.Path).ToList();
            await Ask($"{{\"op\":\"queue\",\"uri\":\"{songs[0].Uri}\"}}");
            demo.Held.Add([new Spotify.QueueItem("Queued Spotify Song", "Demo Artist", "spotify:track:mixq")]);
            await Ask($"{{\"op\":\"queue\",\"uri\":\"{songs[1].Uri}\"}}");
            L("queued: " + Q());
            await demo.SeekAsync(demo.State.Duration - TimeSpan.FromSeconds(3)); await Task.Delay(500);
            L("Spotify near its end: " + Now());
            for (int i = 0; i < 30 && !mixed.LocalActive; i++) await Task.Delay(200);
            L("Spotify's song ended: " + Now() + " | up next: " + Q());
            for (int i = 0; i < 60 && mixed.LocalActive; i++) await Task.Delay(250);
            await Task.Delay(800); L("the file ended: " + Now() + " | up next: " + Q() + " | handed: " + string.Join(", ", demo.Handed));
            await mixed.NextAsync(); await Task.Delay(800); L("Next on Spotify's song (a file is next): " + Now());
            await mixed.NextAsync(); await Task.Delay(1500); L("Next on the last file: " + Now() + " | up next: " + Q());
            // 4. a queued file chosen in Up next
            await Ask($"{{\"op\":\"queue\",\"uri\":\"{songs[2].Uri}\"}}"); var at = mixed.Queue.ToList().FindIndex(q => q.Uri == songs[2].Uri);
            await mixed.PlayItemAsync(at, songs[2].Uri); await Task.Delay(800); L("chose a queued file: " + Now() + " | queue " + Q());
            await mixed.PlayItemAsync(0, "spotify:track:demo3"); await Task.Delay(800); L("chose a Spotify song: " + Now());
            // 5. the long run: file, Spotify song, file, file, Spotify song, then the playlist, each by itself to its end
            L("---- long run");
            await mixed.PauseAsync(); demo.Held.Clear(); demo.ClearSpotifyQueue(); await demo.PlayItemAsync(-1, "spotify:track:demo1"); await demo.PlayAsync(); await Task.Delay(600);
            var order = new List<string>(); string seen = "";
            void Seen() { var t = mixed.State.Title; if (t != seen) { seen = t; lock (order) order.Add(t + (mixed.LocalActive ? " (file)" : "")); } }
            mixed.StateChanged += Seen; Seen();
            string Q8() => string.Join(", ", mixed.Queue.Take(8).Select(q => q.Title + (q.Held ? "*" : q.Queued ? "+" : "")));
            await Ask($"{{\"op\":\"queue\",\"uri\":\"{songs[0].Uri}\"}}");
            demo.Held.Add([new Spotify.QueueItem("Spotify A", "Demo Artist", "spotify:track:mixa")]);
            await Ask($"{{\"op\":\"queue\",\"uri\":\"{songs[1].Uri}\"}}"); await Ask($"{{\"op\":\"queue\",\"uri\":\"{songs[3].Uri}\"}}");
            demo.Held.Add([new Spotify.QueueItem("Spotify B", "Demo Artist", "spotify:track:mixb")]);
            L("queued: " + Now() + " | up next: " + Q8());
            for (int step = 0; step < 8; step++)
            {
                var before = mixed.State.Title;
                if (!mixed.LocalActive) await demo.SeekAsync(demo.State.Duration - TimeSpan.FromSeconds(13)); // Spotify's songs are long: near their end
                for (int i = 0; i < 160 && mixed.State.Title == before; i++) await Task.Delay(125);
                await Task.Delay(1200); L($"step {step + 1}: " + Now() + " | up next: " + Q8() + (mixed.ContextName != "" ? " | from " + mixed.ContextName : ""));
                if (mixed.State.Title == before) { L("stuck"); break; }
                if (step >= 5) break;
            }
            mixed.StateChanged -= Seen;
            L("played in order: " + string.Join(" → ", order) + " || handed to Spotify: " + string.Join(", ", demo.Handed.TakeLast(3)));
            // 6. Spotify moves on a little before its song was seen ending: the file still comes next, then the new song from its start
            await Ask($"{{\"op\":\"queue\",\"uri\":\"{songs[4].Uri}\"}}");
            await demo.SeekAsync(demo.State.Duration - TimeSpan.FromSeconds(2.5)); await Task.Delay(400); var was = demo.State.Title;
            await demo.NextAsync(); // as Spotify itself would, early
            for (int i = 0; i < 20 && !mixed.LocalActive; i++) await Task.Delay(150);
            L($"moved on early from '{was}': " + Now() + " | up next: " + Q8());
            for (int i = 0; i < 80 && mixed.LocalActive; i++) await Task.Delay(125);
            await Task.Delay(1200); L("after the file: " + Now() + " | up next: " + Q8());
            // 7. crossfade and play speed, through a whole album, by itself
            L("---- crossfade 2 s"); Library.Equaliser.Set("$eqfade", 1); Library.Equaliser.Set("$eqfadems", 2000); Library.Equaliser.Set("$rate", 1.4); demo.Held.Clear();
            await Ask($"{{\"op\":\"play\",\"uri\":\"{song1["uri"]}\",\"context\":\"{firstAlbum}\",\"name\":\"album\"}}"); var clock = System.Diagnostics.Stopwatch.StartNew(); seen = ""; double last = 0;
            for (int i = 0; i < 400 && (mixed.LocalActive || clock.ElapsedMilliseconds < 2000); i++) { var t = mixed.State; if (t.Title != seen) { L($"{clock.Elapsed.TotalSeconds:0.0} s: {seen} was at {last:0.0} of 6 s; now {t.Title}, fading {mixed.Local.Fading}"); seen = t.Title; } last = t.LivePosition.TotalSeconds; await Task.Delay(50); }
            L($"{clock.Elapsed.TotalSeconds:0.0} s: end; " + Now()); Library.Equaliser.Set("$eqfade", 0); Library.Equaliser.Set("$rate", 1);
            L("done");
        }
        catch (Exception ex) { L("failed: " + ex); }
    }

    /// <summary>
    /// "--rescue &lt;dir&gt; &lt;5kin.wmz|an ordinary skin|a skin that shows nothing&gt;": the ways back when a skin can't be seen, with the real
    /// window off screen. Not connected to Spotify, which is neither started nor closed.
    /// </summary>
    public static async Task RescueAsync(string dir, string[] skins)
    {
        Directory.CreateDirectory(dir); Environment.SetEnvironmentVariable("SKINPLAYER_OFFSCREEN", "1"); var log = new StringBuilder(); int bad = 0;
        void Is(string what, bool good, string more = "") { if (!good) bad++; log.AppendLine($"{(good ? "ok  " : "BAD ")} {what} {more}"); File.WriteAllText(Path.Combine(dir, "rescue.txt"), log.ToString()); }
        try
        {
            var my = Settings.Current; my.LikeHotkey = false; my.StartSpotify = false; my.CloseSpotifyOnExit = false; my.SetupDone = true; my.WindowBounds = [-25000, 100, 1000, 700];
            var saved = Path.Combine(Log.Folder, "skins", Path.GetFileNameWithoutExtension(skins[0]) + ".json"); Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            var mw = new MainWindow(); var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            SkinSession? Skin() => (SkinSession?)typeof(MainWindow).GetField("_skin", flags)!.GetValue(mw);
            Customise? Win() => (Customise?)typeof(MainWindow).GetField("_customise", flags)!.GetValue(mw);
            async Task Load(string f) { mw.LoadSkin(f); for (int i = 0; i < 100 && !(Skin()?.Windows.Any(w => w.EngineReady && w.IsPlaced) ?? false); i++) await Task.Delay(100); }
            async Task<bool> Until(Func<bool> f, int ms) { for (int i = 0; i < ms / 100 && !f(); i++) await Task.Delay(100); return f(); }

            File.WriteAllText(saved, "{\"mainViewAlpha\":\"0\"}"); // as Lib4 left it
            await Load(skins[0]); await Task.Delay(1500); Is("5kin with the bad saved value", await Skin()!.LookAsync() == SkinSession.Seen.Yes, (await Skin()!.LookAsync()).ToString()!);
            await Task.Delay(6500); Is("no help needed", Win() == null);

            await Load(skins[1]); await Task.Delay(1000); Is("ordinary skin", await Skin()!.LookAsync() == SkinSession.Seen.Yes);
            Is("it has a taskbar button", Skin()!.Windows.Count(w => w.ShowInTaskbar) == 1);
            foreach (var w in Skin()!.Windows) w.Left = -31000;
            Is("moved off the screen: noticed", await Skin()!.LookAsync() == SkinSession.Seen.OffScreen);
            mw.Do("show"); Is("starting again offers help", await Until(() => Win()?.HelpText != null && Win()!.HelpText != "", 8000), Win()?.HelpText ?? ""); await Task.Delay(1500); Shoot("help");
            var same = Skin(); mw.Do("back"); await Until(() => Win() == null, 4000); Is("brought back on screen, the same skin", Skin() == same && await Skin()!.LookAsync() == SkinSession.Seen.Yes);

            async Task<int> Second(string what)
            {
                var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, what) { UseShellExecute = false })!; // it inherits our data folder and OFFSCREEN
                using var t = new CancellationTokenSource(15000); await p.WaitForExitAsync(t.Token); return p.ExitCode;
            }
            SingleInstance.Listen(w => mw.Dispatcher.InvokeAsync(() => mw.Do(w)).Task);
            await Second("--do options"); Is("taskbar list > Options reaches this one", Win()?.Showing == Customise.Tab.Options);
            await Second("--do skins"); Is("taskbar list > Choose a skin", Win()?.Showing == Customise.Tab.Skins); Win()!.Close();
            await Second("--do back"); Is("taskbar list > Bring back: still seen", await Skin()!.LookAsync() == SkinSession.Seen.Yes);
            Is("taskbar list accepted by Windows", MainWindow.SetJumpList() == 0);

            await Load(skins[2]); Is("a skin that shows nothing: help by itself", await Until(() => (Win()?.HelpText ?? "") != "", 15000), Win()?.HelpText ?? "");
            mw.Do("back"); await Task.Delay(1000); Is("after starting afresh: help again, without the button", await Until(() => (Win()?.HelpText ?? "").Contains("afresh"), 15000), Win()?.HelpText ?? "");
            await Load(skins[0]); Skin()!.ForgetSaved(); Is("what it saved is kept aside", File.Exists(saved + ".bak") && !File.ReadAllText(saved).Contains("mainViewAlpha"));
            await Load(skins[1]); await Task.Delay(6500); Is("another skin after that", await Skin()!.LookAsync() == SkinSession.Seen.Yes);

            void Shoot(string name)
            {
                var root = (FrameworkElement)Win()!.Content; var b = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); b.Render(root);
                var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b)); using var f = File.Create(Path.Combine(dir, name + ".png")); e.Save(f);
            }
        }
        catch (Exception ex) { Is("ran to the end", false, ex.ToString()); }
        Is(bad == 0 ? "all good" : bad + " BAD", bad == 0); Environment.Exit(0);
    }

    /// <summary>"--quittest &lt;skin&gt; &lt;ms&gt;": the real window off screen, not connected; quits that long after the skin is loaded. The process must end.</summary>
    public static async Task QuitAsync(string skin, int ms, string how)
    {
        Environment.SetEnvironmentVariable("SKINPLAYER_OFFSCREEN", "1");
        var my = Settings.Current; my.LikeHotkey = false; my.StartSpotify = false; my.CloseSpotifyOnExit = false; my.SetupDone = true; my.WindowBounds = [-25000, 100, 1000, 700];
        var mw = new MainWindow(); mw.LoadSkin(skin); await Task.Delay(ms);
        if (how == "close")
        {
            var s = (SkinSession)typeof(MainWindow).GetField("_skin", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(mw)!;
            s.Windows.First(w => w.IsPlaced).Close(); return; // as Alt+F4, or Close window on the taskbar
        }
        typeof(MainWindow).GetMethod("Quit", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.Invoke(mw, null);
        if (how == "hang") Thread.Sleep(-1);
    }

    /// <summary>"--apitest &lt;dir&gt;": the Web API against a pretend Spotify server (nothing goes out): no active device, and a long wait.</summary>
    public static async Task ApiTestAsync(string dir)
    {
        Directory.CreateDirectory(dir); var log = new StringBuilder();
        var fake = new FakeSpotify(); var api = new Spotify.SpotifyWebApi(() => Task.FromResult<string?>("test"), fake);
        bool ok = await api.ResumeAsync();
        log.AppendLine($"play with no active device: {(ok ? "played" : "failed")}; asked: {string.Join(" , ", fake.Asked)}; remembered {Settings.Current.LastDevice}");
        int bad = 0; void Is(string what, bool good, string more = "") { if (!good) bad++; log.AppendLine($"{(good ? "ok  " : "BAD ")} {what} {more}"); }
        string Asked() { var s = string.Join(" , ", fake.Asked); fake.Asked.Clear(); return s; }
        Spotify.SpotifyWebApi New() => new(() => Task.FromResult<string?>("test"), fake);
        Is("counted 3 requests so far", Spotify.WebUsage.Totals().Sum(t => t.Today) == 3 && Spotify.WebUsage.Totals().Sum(t => t.Hour) == 3, string.Join(", ", Spotify.WebUsage.Totals())); Asked();
        // a quota stops its own type only, also after a restart
        fake.Limit = true; await api.AreLikedAsync(["spotify:track:a"]); fake.Limit = false; Asked();
        await api.AreLikedAsync(["spotify:track:b"]); var a1 = Asked(); await api.GetPlayerAsync(); var a2 = Asked();
        Is("quota on likes: likes stop, what's playing goes on", a1 == "" && a2 == "GET me/player", $"[{a1}] [{a2}]");
        var again = New(); await again.AreLikedAsync(["spotify:track:b"]); a1 = Asked(); await again.GetPlayerAsync(); a2 = Asked();
        Is("the same after a restart", a1 == "" && a2 == "GET me/player" && again.Usage.Waits.Count == 1, $"[{a1}] [{a2}]");
        Is("a restart keeps the count", Spotify.WebUsage.Totals().Sum(t => t.Today) == 6, string.Join(", ", Spotify.WebUsage.Totals()));
        var browse = new Spotify.SpotifyBrowse(again, () => true, () => { }, _ => { });
        fake.Limit = true; var said = await browse.AskAsync(System.Text.Json.Nodes.JsonNode.Parse("{\"op\":\"search\",\"q\":\"x\",\"type\":\"track\"}")!.AsObject()); fake.Limit = false; Asked();
        Is("Browse's words", !said.ToJsonString().Contains("day)") && said.ToJsonString().Contains("wait until"), said["error"]?.ToString() ?? said.ToJsonString());
        // too fast (no reason given): everything stops for that long
        fake.Limit = true; fake.Reason = ""; fake.Retry = TimeSpan.FromSeconds(2); await again.NextAsync(); fake.Limit = false; Asked(); await again.GetPlayerAsync(); a1 = Asked();
        await Task.Delay(2300); await again.GetPlayerAsync(); a2 = Asked(); Is("no reason: all stop, then go on", a1 == "" && a2 == "GET me/player", $"[{a1}] [{a2}]");
        // the old file
        var old = Path.Combine(Log.Folder, "spotify-wait.txt"); File.Delete(Path.Combine(Log.Folder, "spotify-waits.json"));
        File.WriteAllText(old, DateTimeOffset.Now.AddHours(-5).ToString("o")); Is("old wait, over: ignored", New().Usage.Waits.Count == 0);
        File.WriteAllText(old, DateTimeOffset.Now.AddHours(1).ToString("o")); Is("old wait, still on: everything waits", New().WaitFor(System.Net.Http.HttpMethod.Get, "search") != null); File.Delete(old);
        // two copies counting at once
        int was = Spotify.WebUsage.Totals().Sum(t => t.Today); var u1 = new Spotify.WebUsage(); var u2 = new Spotify.WebUsage();
        await Task.WhenAll(Task.Run(() => { for (int i = 0; i < 100; i++) u1.Count("Search"); }), Task.Run(() => { for (int i = 0; i < 100; i++) u2.Count("Search"); }));
        int got = Spotify.WebUsage.Totals().Sum(t => t.Today) - was; Is("two copies at once", got == 200, got + " of 200");
        // hearts: one question per ~15 songs
        Asked(); var likes = new Spotify.Likes(New()); var songs = Enumerable.Range(0, 100).Select(i => "spotify:track:s" + i).ToList();
        for (int i = 0; i < 60; i++) await likes.LearnComingAsync(songs.Skip(i)); int hearts = fake.Asked.Count; Asked(); Is("hearts over 60 songs", hearts is > 0 and <= 5, hearts + " requests");
        // an hour without Spotify on this PC, second by second
        int Hour(bool playing)
        {
            var pace = new Spotify.PollPace(); pace.Soon(); int n = 0; var t = DateTimeOffset.Now; var start = t;
            for (int s = 0; s < 3600; s++, t = start.AddSeconds(s)) if (pace.Due(t)) { n++; pace.Asked(t, playing, TimeSpan.FromSeconds(200 - s % 200)); }
            return n;
        }
        int idle = Hour(false), elsewhere = Hour(true); Is("an hour idle", idle <= 65, idle + " requests (was 900)"); Is("an hour playing elsewhere", elsewhere <= 290, elsewhere + " requests (was 900)");
        var after = new Spotify.PollPace(); var t0 = DateTimeOffset.Now; for (int i = 0; i < 5; i++) after.Asked(t0, false, default); Is("idle: not asked for a minute", !after.Due(t0.AddSeconds(59))); after.Soon(); Is("after a button: at once", after.Due(t0));
        log.AppendLine(bad == 0 ? "all good" : bad + " BAD");
        File.WriteAllText(Path.Combine(dir, "apitest.txt"), log.ToString());
        // Options, off screen
        var o = new OptionsPage(null, () => null) { TestWaits = [("Likes", DateTimeOffset.Now.AddHours(3)), ("Search", DateTimeOffset.Now.AddHours(20))] };
        var win = new Window { Content = o, Width = 640, Height = 620, Left = -20000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false, Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x20, 0x21, 0x24)) };
        win.Show(); o.ShowRequests(); await Task.Delay(400); o.ScrollToEnd(); await Task.Delay(400);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(640, 620, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render(win);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp)); using (var f = File.Create(Path.Combine(dir, "options.png"))) png.Save(f);
        win.Close();
    }
    sealed class FakeSpotify : System.Net.Http.HttpMessageHandler
    {
        public List<string> Asked { get; } = []; public bool Limit; public string Reason = ",\"reason\":\"QUOTA_EXCEEDED\""; public TimeSpan Retry = TimeSpan.FromHours(3);
        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage r, CancellationToken c)
        {
            var p = r.RequestUri!.PathAndQuery.Replace("/v1/", ""); Asked.Add(r.Method + " " + p); await Task.Yield();
            System.Net.Http.HttpResponseMessage R(int code, string body = "") => new((System.Net.HttpStatusCode)code) { Content = new System.Net.Http.StringContent(body) };
            if (Limit) { var x = R(429, "{\"error\":{\"status\":429" + Reason + "}}"); x.Headers.RetryAfter = new(Retry); return x; }
            if (p.StartsWith("me/library/contains")) return R(200, "[" + string.Join(",", Uri.UnescapeDataString(p.Split("uris=")[1]).Split(',').Select(_ => "true")) + "]");
            if (p == "me/player/devices") return R(200, $"{{\"devices\":[{{\"id\":\"phone1\",\"name\":\"Phone\",\"type\":\"Smartphone\",\"is_active\":false}},{{\"id\":\"pc1\",\"name\":\"{Environment.MachineName}\",\"type\":\"Computer\",\"is_active\":false}}]}}");
            if (p.StartsWith("me/player/play")) return p.Contains("device_id=") ? R(204) : R(404, "{\"error\":{\"status\":404,\"message\":\"Player command failed: No active device found\",\"reason\":\"NO_ACTIVE_DEVICE\"}}");
            return R(204);
        }
    }

    /// <summary>"--libscan &lt;folder&gt;": reads the given music folder into a test Library (only reading it) and tells what was found and how long it took.</summary>
    public static async Task LibraryScanAsync(string dir, string music)
    {
        Directory.CreateDirectory(dir); var t = System.Diagnostics.Stopwatch.StartNew();
        Settings.Current.MusicFolders = [music]; var lib = Library.LocalLibrary.Current;
        var errors = new List<string>(); Log.Written += l => { if (l.Contains("library: ") && l.Contains(": ") && !l.Contains(" songs in ")) lock (errors) errors.Add(l); };
        lib.Start(); await Task.Delay(500);
        for (int i = 0; i < 6000 && lib.Progress != ""; i++) await Task.Delay(100);
        var first = t.Elapsed; t.Restart(); lib.Rescan(); await Task.Delay(300); for (int i = 0; i < 6000 && lib.Progress != ""; i++) await Task.Delay(100);
        var songs = lib.Songs; var sb = new StringBuilder();
        sb.AppendLine($"folder {music}: {songs.Count} songs, first read {first.TotalSeconds:0.0} s, second look (nothing changed) {t.Elapsed.TotalSeconds:0.0} s");
        sb.AppendLine("kinds: " + string.Join(", ", songs.GroupBy(s => Path.GetExtension(s.Path).ToLowerInvariant()).Select(g => $"{g.Key} {g.Count()}")));
        sb.AppendLine($"with a title tag: {songs.Count(s => s.Title != Path.GetFileNameWithoutExtension(s.Path))}, artist: {songs.Count(s => s.Artist != "")}, album: {songs.Count(s => s.Album != "")}, genre: {songs.Count(s => s.Genre != "")}, length: {songs.Count(s => s.Ms > 0)}, cover: {songs.Count(s => s.Art != "")}");
        sb.AppendLine($"albums {songs.Select(s => s.AlbumKey).Distinct().Count()}, artists {songs.Select(s => s.ShownArtist).Distinct().Count()}");
        sb.AppendLine("couldn't read: " + (errors.Count == 0 ? "none" : string.Join(" | ", errors.Take(20))));
        File.WriteAllText(Path.Combine(dir, "libscan.txt"), sb.ToString());
    }

    /// <summary>Test songs: tones of a few seconds, as mp3 and m4a with tags (written by Windows), and a wav without.</summary>

    static async Task MakeSongsAsync(string music, Action<string> L)
    {
        var plan = new (string Folder, string File, string Title, string Artist, string Album, uint Track, string Genre, double Hz, string Kind)[]
        {
            ("Test Artist\\Blue Tones", "01 Low.mp3", "Low Blue", "Test Artist", "Blue Tones", 1, "Ambient", 220, "mp3"),
            ("Test Artist\\Blue Tones", "02 High.mp3", "High Blue", "Test Artist", "Blue Tones", 2, "Ambient", 440, "mp3"),
            ("Test Artist\\Blue Tones", "03 Higher.mp3", "Higher Blue", "Test Artist", "Blue Tones", 3, "Ambient", 660, "mp3"),
            ("Other Band\\Red Album", "1-01 Red One.m4a", "Red One", "Other Band", "Red Album", 1, "Rock", 330, "m4a"),
            ("Other Band\\Red Album", "1-02 Red Two.m4a", "Red Two", "Other Band", "Red Album", 2, "Rock", 392, "m4a"),
            ("Loose", "untagged tone.wav", "", "", "", 0, "", 523, "wav"),
        };
        foreach (var p in plan)
        {
            var folder = Path.Combine(music, p.Folder); Directory.CreateDirectory(folder); var to = Path.Combine(folder, p.File);
            if (File.Exists(to)) continue;
            var wav = p.Kind == "wav" ? to : Path.Combine(music, "..", "tmp-" + Path.GetFileNameWithoutExtension(p.File) + ".wav");
            WriteTone(wav, p.Hz, 6);
            if (p.Kind == "wav") continue;
            var src = await Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(wav));
            var dstFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folder);
            var dst = await dstFolder.CreateFileAsync(p.File, Windows.Storage.CreationCollisionOption.ReplaceExisting);
            var profile = p.Kind == "mp3" ? Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp3(Windows.Media.MediaProperties.AudioEncodingQuality.Low) : Windows.Media.MediaProperties.MediaEncodingProfile.CreateM4a(Windows.Media.MediaProperties.AudioEncodingQuality.Low);
            var prep = await new Windows.Media.Transcoding.MediaTranscoder().PrepareFileTranscodeAsync(src, dst, profile);
            if (!prep.CanTranscode) { L($"can't make {p.File}: {prep.FailureReason}"); continue; }
            await prep.TranscodeAsync();
            try
            {
                var m = await dst.Properties.GetMusicPropertiesAsync();
                m.Title = p.Title; m.Artist = p.Artist; m.Album = p.Album; m.AlbumArtist = p.Artist; m.TrackNumber = p.Track; m.Year = 2026; m.Genre.Clear(); m.Genre.Add(p.Genre);
                await m.SavePropertiesAsync();
            }
            catch (Exception ex) { L($"tags of {p.File}: {ex.Message}"); }
            File.Delete(wav);
        }
        // a cover for one album, as folder.jpg beside its songs
        var cover = Path.Combine(music, "Other Band\\Red Album\\folder.jpg");
        if (!File.Exists(cover))
        {
            var v = new System.Windows.Media.DrawingVisual(); using (var d = v.RenderOpen()) { d.DrawRectangle(System.Windows.Media.Brushes.DarkRed, null, new Rect(0, 0, 200, 200)); d.DrawEllipse(System.Windows.Media.Brushes.Orange, null, new Point(100, 100), 60, 60); }
            var b = new System.Windows.Media.Imaging.RenderTargetBitmap(200, 200, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); b.Render(v);
            var e = new System.Windows.Media.Imaging.JpegBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b)); using var f = File.Create(cover); e.Save(f);
        }
        L("test songs ready in " + music);
    }

    static void WriteTone(string path, double hz, double seconds)
    {
        int rate = 44100, n = (int)(rate * seconds); using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + n * 4); w.Write("WAVE"u8); w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(n * 4);
        for (int i = 0; i < n; i++) { var s = (short)(Math.Sin(2 * Math.PI * hz * i / rate) * 8000 * Math.Min(1, Math.Min(i, n - i) / 2000.0)); w.Write(s); w.Write(s); }
    }

    public static async Task WindowAsync(string dir)
    {
        Directory.CreateDirectory(dir); var log = new System.Text.StringBuilder();
        var c = new Customise(null, () => null, Customise.Tab.Skins, null, () => null, () => log.AppendLine("skinless asked"), () => log.AppendLine("setup asked")) { ShowActivated = false, Topmost = false, ShowInTaskbar = false };
        c.PlaceAsBefore(); c.Left = -32000; c.Top = 3000; c.Show(); await Task.Delay(1500);
        void Shoot(string name)
        {
            var root = (FrameworkElement)c.Content; var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render(root);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp)); using var f = File.Create(Path.Combine(dir, name + ".png")); enc.Save(f);
        }
        foreach (var t in Enum.GetValues<Customise.Tab>())
        {
            c.Bring(t); c.Left = -32000; await Task.Delay(700);
            log.AppendLine($"{t}: showing={c.Showing} skins={c.Skins.IsVisible} visuals={c.Visuals.IsVisible} options={c.Options.IsVisible} page={Settings.Current.WindowPage}");
            Shoot(t.ToString());
        }
        c.Width = 900; c.Height = 600; c.Close();
        log.AppendLine("saved bounds: " + string.Join(",", Settings.Current.WindowBounds ?? []) + " page " + Settings.Current.WindowPage);
        File.WriteAllText(Path.Combine(dir, "window.txt"), log.ToString());
    }

    /// <summary>The Customise window: wait ms, tab skins|visualisers, add path|path, js code (visualiser page), shot name (whole window), skin name (selected skin), added.</summary>
    public static async Task CustomiseAsync(string folder, string steps)
    {
        Directory.CreateDirectory(folder); var log = new StreamWriter(Path.Combine(folder, "log.txt")) { AutoFlush = true }; Visuals.AudioFeed.OnlyProcess = Environment.ProcessId;
        var c = new Customise(null, () => null, Customise.Tab.Skins) { ShowActivated = false, Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 30, ShowInTaskbar = false };
        c.SkinChosen += p => log.WriteLine("skin chosen " + p); c.VisualChosen += id => log.WriteLine("visualiser chosen " + id); c.Show();
        foreach (var step in steps.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            try
            {
                var (what, rest) = step.IndexOf(' ') is > 0 and var i ? (step[..i], step[(i + 1)..]) : (step, "");
                switch (what)
                {
                    case "wait": await Task.Delay(int.Parse(rest)); break;
                    case "tab": c.Show(rest == "skins" ? Customise.Tab.Skins : rest == "options" ? Customise.Tab.Options : Customise.Tab.Visualisers); break;
                    case "add": await c.AddAsync(rest.Split('|')); foreach (var d in c.LastAdded) log.WriteLine($"added: {d.Name} | {(d.Added ? "yes" : "no")} | {d.Note} | {d.Where}"); break;
                    case "js": log.WriteLine("js: " + await c.Visuals.Core.ExecuteScriptAsync(rest.Replace('¦', ';'))); break;
                    case "cards": { var cs = SkinLibrary.Current.Cards; log.WriteLine($"cards {cs.Count}, hidden {HiddenSkins.All.Count}, same name twice: {string.Join(", ", cs.GroupBy(x => x.Name).Where(g => g.Count() > 1).Select(g => g.Key))}; with copies: {cs.Count(x => x.Paths.Count > 1)}; used from: {string.Join(", ", cs.GroupBy(x => Path.GetDirectoryName(x.Path)).Select(g => g.Key + " " + g.Count()))}"); break; }
                    case "updates": { var (text, page) = await Updates.AskAsync(); log.WriteLine($"updates: '{text}' {page}"); Settings.Current.UpdateCheckedAt = default; int before = Application.Current.Windows.Count; await Updates.DailyAsync(); log.WriteLine($"daily: windows {before} -> {Application.Current.Windows.Count}, checked {Settings.Current.UpdateCheckedAt > default(DateTimeOffset)}"); break; }
                    case "end": { static IEnumerable<System.Windows.Controls.ScrollViewer> Sv(DependencyObject o) { for (int k = 0; k < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); k++) { var x = System.Windows.Media.VisualTreeHelper.GetChild(o, k); if (x is System.Windows.Controls.ScrollViewer v) yield return v; foreach (var y in Sv(x)) yield return y; } } (c.Options is System.Windows.Controls.ScrollViewer self ? Sv(c.Options).Append(self) : Sv(c.Options)).MaxBy(v => v.ScrollableHeight)?.ScrollToEnd(); break; }
                    case "sound": // the equaliser in Options: what it shows, and "sound <slider> <value>" moves one
                    {
                        static IEnumerable<DependencyObject> In(DependencyObject o) { for (int k = 0; k < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); k++) { var x = System.Windows.Media.VisualTreeHelper.GetChild(o, k); yield return x; foreach (var y in In(x)) yield return y; } }
                        var p = In(c.Options).OfType<SoundPanel>().First(); var sliders = In(p).OfType<System.Windows.Controls.Slider>().ToList(); var args = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (args.Length == 2) { var s = sliders[int.Parse(args[0])]; s.Value = double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture); await Task.Delay(100); } else { p.BringIntoView(new(0, 0, 10, 700)); await Task.Delay(200); }
                        log.WriteLine("sound: " + string.Join(" ", Library.Equaliser.Preferences.Where(x => x.Key != "$eqc").Select(x => x.Key + "=" + x.Value)) + " | shown " + string.Join(",", sliders.Select(x => x.Value))); break;
                    }
                    case "pick": ((System.Windows.Controls.ListBox)c.Skins.FindName("Cards")).SelectedItem = SkinLibrary.Current.Cards.First(x => x.Name == rest); break;
                    case "star": { var k = SkinLibrary.Current.Cards.First(x => x.Name == rest); k.Favourite = !k.Favourite; break; }
                    case "back": HiddenSkins.Show(HiddenSkins.All.First(x => x.Value == rest).Key); break;
                    case "stars": log.WriteLine("favourites: " + string.Join(", ", SkinLibrary.Current.Cards.Where(x => x.Favourite).Select(x => x.Name))); break;
                    case "press": ((System.Windows.Controls.Button)c.Skins.FindName(rest)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); break;
                    case "bar": { var t = (System.Windows.Controls.TextBlock)c.Skins.FindName("RemovedText"); log.WriteLine($"bar {((FrameworkElement)c.Skins.FindName("RemovedBar")).Visibility}: {t.Text} | delete {((FrameworkElement)c.Skins.FindName("RemovedDelete")).Visibility}"); break; }
                    case "skin": log.WriteLine("selected skin: " + ((c.Skins.FindName("Cards") as System.Windows.Controls.ListBox)?.SelectedItem as SkinCard)?.Name); break;
                    case "shot":
                        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)c.ActualWidth, (int)c.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render((System.Windows.Media.Visual)c.Content);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp)); using (var f = File.Create(Path.Combine(folder, rest + ".png"))) enc.Save(f);
                        if (c.Showing == Customise.Tab.Visualisers) using (var f = File.Create(Path.Combine(folder, rest + "-page.png"))) await c.Visuals.Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f);
                        break;
                }
            }
            catch (Exception ex) { log.WriteLine(step + ": " + ex.Message); }
        c.Close(); await Task.Delay(500); log.Dispose();
    }

    /// <summary>Opens the visualiser chooser and goes through steps: wait ms, js code, shot name.</summary>
    public static async Task VisualsAsync(string folder, string steps)
    {
        Directory.CreateDirectory(folder); var log = new StreamWriter(Path.Combine(folder, "log.txt")) { AutoFlush = true }; Visuals.AudioFeed.OnlyProcess = Environment.ProcessId; string? picked = null;
        var c = new Customise(null, () => picked, Customise.Tab.Visualisers) { ShowActivated = false, Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40 }; var g = c.Visuals;
        g.Picked += id => { picked = id; log.WriteLine("picked " + id); }; c.Show();
        foreach (var step in steps.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            try
            {
                var (what, rest) = step.IndexOf(' ') is > 0 and var i ? (step[..i], step[(i + 1)..]) : (step, "");
                switch (what)
                {
                    case "wait": await Task.Delay(int.Parse(rest)); break;
                    case "tone": // a chord at 0.3% volume, as something to listen to
                        var wav = new MemoryStream(); using (var w = new BinaryWriter(wav, Encoding.ASCII, true)) { int n = 44100 * 5; w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(44100); w.Write(88200); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2); for (int k = 0; k < n; k++) w.Write((short)(50 * Math.Sin(2 * Math.PI * 220 * k / 44100) + 50 * Math.Sin(2 * Math.PI * 2000 * k / 44100))); }
                        wav.Position = 0; new System.Media.SoundPlayer(wav).Play(); break;
                    case "crash": foreach (var p in System.Diagnostics.Process.GetProcessesByName("VisHelper")) using (p) { log.WriteLine("ending helper"); p.Kill(); } break;
                    case "helpers": log.WriteLine("helpers running: " + System.Diagnostics.Process.GetProcessesByName("VisHelper").Length); break;
                    case "js": log.WriteLine("js: " + await g.Core.ExecuteScriptAsync(rest.Replace('¦', ';'))); break;
                    case "shot": using (var f = File.Create(Path.Combine(folder, rest + ".png"))) await g.Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f); break;
                }
            }
            catch (Exception ex) { log.WriteLine(step + ": " + ex.Message); }
        c.Close(); await Task.Delay(500); log.Dispose();
    }

    /// <summary>Plays a 1 kHz tone at 0.3% volume, and checks that just that tone arrives.</summary>
    public static async Task SoundAsync(string report)
    {
        var wav = new MemoryStream(); using (var w = new BinaryWriter(wav, System.Text.Encoding.ASCII, true))
        {
            int n = 44100 * 4; w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(44100); w.Write(88200); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
            for (int i = 0; i < n; i++) w.Write((short)(100 * Math.Sin(2 * Math.PI * 1000 * i / 44100)));
        }
        wav.Position = 0; var log = new System.Text.StringBuilder();
        Visuals.AudioFeed.OnlyProcess = Environment.ProcessId; Visuals.AudioFeed.Want(); await Task.Delay(700);
        var l = new short[Visuals.AudioFeed.Samples]; var r = new short[l.Length];
        void Look(string when) { Visuals.AudioFeed.Copy(l, r); int cross = 0; for (int i = 1; i < l.Length; i++) if (l[i - 1] < 0 != l[i] < 0) cross++; log.AppendLine($"{when}: source {Visuals.AudioFeed.Source}, peak {l.Max()}, about {cross / 2.0 / l.Length * 44100:0} Hz"); }
        Look("before"); using var player = new System.Media.SoundPlayer(wav); player.Play(); await Task.Delay(2500); Visuals.AudioFeed.Want(); Look("while playing"); await Task.Delay(2600); Look("after"); await Task.Delay(8500); Look("no longer wanted");
        File.WriteAllText(report, log.ToString());
    }

    /// <summary>Hands WPF a raw mouse report (flags of its internal RawMouseActions: 0x02 activate, 0x10 move, 0x40 left down, 0x80 left up).</summary>
    static void Feed(PresentationSource source, int actions, int x, int y)
    {
        var core = typeof(System.Windows.Input.InputManager).Assembly; const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var flags = core.GetType("System.Windows.Input.RawMouseActions")!;
        var report = core.GetType("System.Windows.Input.RawMouseInputReport")!.GetConstructors(Any)[0].Invoke([System.Windows.Input.InputMode.Foreground, Environment.TickCount, source, Enum.ToObject(flags, actions), x, y, 0, IntPtr.Zero]);
        var args = (System.Windows.Input.InputEventArgs)core.GetType("System.Windows.Input.InputReportEventArgs")!.GetConstructors(Any)[0].Invoke([System.Windows.Input.Mouse.PrimaryDevice, report]);
        args.RoutedEvent = (RoutedEvent)typeof(System.Windows.Input.InputManager).GetField("PreviewInputReportEvent", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.GetValue(null)!;
        System.Windows.Input.InputManager.Current.ProcessInput(args);
    }

    static async Task ScreenAsync(SkinWindow w, string file)
    {
        var stripes = new System.Windows.Media.LinearGradientBrush(System.Windows.Media.Colors.Orange, System.Windows.Media.Colors.White, 45)
            { MappingMode = System.Windows.Media.BrushMappingMode.Absolute, EndPoint = new Point(20, 20), SpreadMethod = System.Windows.Media.GradientSpreadMethod.Repeat };
        var back = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Background = stripes, Left = 40, Top = 40, Width = w.Width + 40, Height = w.Height + 40 };
        back.Show();
        w.Left = 60; w.Top = 60; w.Topmost = false; w.Topmost = true;
        await Task.Delay(900);
        var a = back.PointToScreen(new Point(0, 0)); var b = back.PointToScreen(new Point(back.ActualWidth, back.ActualHeight));
        using var bmp = new System.Drawing.Bitmap((int)(b.X - a.X), (int)(b.Y - a.Y));
        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen((int)a.X, (int)a.Y, 0, 0, bmp.Size);
        bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        w.Left = -20000; back.Close();
    }

    static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    static async Task<string[]> RunViewAsync(SkinPackage package, string? view, string folder, StringBuilder report)
    {
        var session = new SkinSession(package, new DemoPlayer()) { IsTest = true };
        session.EngineMessage += (v, m) => report.AppendLine($"  [{v}] {m}");
        bool ended = false;
        session.Ended += _ => ended = true;
        session.Start(view);
        for (int i = 0; i < 100 && !ended && !(session.Windows.Count > 0 && session.Windows.All(w => w.EngineReady)); i++) await Task.Delay(100);
        await Task.Delay(900); // let opening animations finish
        for (int i = 0; i < 50 && !ended && !session.Windows.All(w => w.EngineReady); i++) await Task.Delay(100);
        var views = session.Views;
        foreach (var w in session.Windows.ToList())
        {
            report.AppendLine($"  view {w.ViewId}: {(w.IsPlaced ? $"{w.Width:0}x{w.Height:0}" : "hidden")}{(w.EngineReady ? "" : " NOT LOADED")}");
            if (!w.IsPlaced || w.Core == null) continue;
            using var ms = new MemoryStream();
            var shot = w.Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
            if (await Task.WhenAny(shot, Task.Delay(5000)) != shot) { report.AppendLine("  no picture"); continue; }
            File.WriteAllBytes(Path.Combine(folder, Safe(w.ViewId) + ".png"), ms.ToArray());
        }
        session.End(false);
        await Task.Delay(150);
        return views;
    }
}
