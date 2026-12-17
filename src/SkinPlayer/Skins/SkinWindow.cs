using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SkinPlayer.Skins;

/// <summary>One view of a skin: a borderless see-through window around a web view running the skin engine.</summary>
public sealed class SkinWindow : Window
{
    const string Origin = "https://skin.local/";
    readonly SkinSession _session;
    readonly WebView2CompositionControl _web = new() { DefaultBackgroundColor = System.Drawing.Color.Transparent, MinWidth = Hidden, MinHeight = Hidden };
    const double Hidden = 32; // the web view can't cope with an empty window, so hidden ones are small and off screen
    readonly DispatcherTimer _closeTimeout = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly List<string> _early = [];
    readonly DockPanel _root = new();
    readonly System.Diagnostics.Stopwatch _since = System.Diagnostics.Stopwatch.StartNew();
    bool _ready, _closing, _placed;

    public string ViewId { get; internal set; }
    public CoreWebView2 Core => _web.CoreWebView2;
    public bool IsClosed => _closing;
    public bool EngineReady { get; private set; } // the engine finished loading the view
    public bool IsPlaced => _placed;

    public SkinWindow(SkinSession session, string viewId)
    {
        _session = session; ViewId = viewId; LocationChanged += (_, _) => _session.Moved(this);
        Title = session.Package.Name;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.CanMinimize;
        Topmost = session.Topmost; ShowInTaskbar = false; ShowActivated = !session.IsTest;
        Width = Height = 64; Left = -20000; Top = 0; // off screen until the skin says how big it is
        _root.Children.Add(_web);
        Content = _root;
        _closeTimeout.Tick += (_, _) => ReallyClose();
        StateChanged += (_, _) => _session.OnMinimized(WindowState == WindowState.Minimized);
        Closing += (_, e) => { if (!_closing) { e.Cancel = true; RequestClose(); } };
    }

    public async void Begin()
    {
        try
        {
            Show();
            await _web.EnsureCoreWebView2Async(await _session.EnvironmentAsync());
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnRequest;
            core.WebMessageReceived += OnWebMessage;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) => { if (e.Uri != Origin + "engine/index.html") e.Cancel = true; };
            core.ProcessFailed += (_, e) => Log.Write($"skin {_session.Package.Name}/{ViewId}: web view failed: {e.ProcessFailedKind}");
            var created = _since.ElapsedMilliseconds; if (!_session.Quiet) core.NavigationCompleted += (_, _) => Log.Write($"skin window: browser {created} ms, page {_since.ElapsedMilliseconds} ms");
            _zoom = _session.Zoom * _session.ScaleOf(ViewId); _web.ZoomFactor = _zoom;
            if ((!_session.IsTest || WebTips.InTests) && !_session.Quiet) await WebTips.AttachAsync(_web, this); // SkinLab must not put tips at the mouse
            core.Navigate(Origin + "engine/index.html");
        }
        catch (Exception ex) { Log.Write("skin window: " + ex); ReallyClose(); }
    }

    // Everything the engine loads comes from here: skins can't reach the network or the disk.
    void OnRequest(object? s, CoreWebView2WebResourceRequestedEventArgs e) { if (!Spotify.Covers.Serve(_web.CoreWebView2, e)) ServeOwn(e); }
    void ServeOwn(CoreWebView2WebResourceRequestedEventArgs e) => Serve(_web.CoreWebView2, e, name =>
        name.StartsWith("/skin/") ? _session.Package.Get(name[6..]) : name == "/art" ? _session.Art : name.StartsWith("/viz/") ? Visuals.VisualLibrary.Read(name[5..]) : null);

    /// <summary>Answers everything a page asks for. Nothing ever comes from the internet.</summary>
    internal static void Serve(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e, Func<string, byte[]?> more)
    {
        var uri = new Uri(e.Request.Uri);
        if (uri.Scheme is "data" or "blob") return;
        byte[]? body = null;
        var name = Uri.UnescapeDataString(uri.AbsolutePath);
        if (uri.Host == "skin.local")
            body = name.StartsWith("/engine/") ? Embedded(name[8..]) : more(name);
        var env = core.Environment;
        e.Response = body == null ? env.CreateWebResourceResponse(null, 404, "Not found", "")
            : env.CreateWebResourceResponse(new MemoryStream(body), 200, "OK", "Content-Type: " + MimeOf(name) + "\nCache-Control: no-store");
    }

    static string MimeOf(string n) => Path.GetExtension(n).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8", ".js" => "text/javascript; charset=utf-8", ".bmp" => "image/bmp", ".gif" => "image/gif",
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".wav" => "audio/wav", _ => "application/octet-stream",
    };

    /// <summary>For tools\SkinLab, which puts its measuring code in the engine. Never set in the player itself.</summary>
    internal static Func<string, byte[]?>? EngineFile;
    static byte[]? Embedded(string name)
    {
        if (EngineFile?.Invoke(name) is { } own) return own;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Engine." + name);
        if (s == null) return null;
        var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray();
    }

    void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var m = doc.RootElement;
            double N(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
            switch (m.GetProperty("t").GetString())
            {
                case "ready":
                    _web.CoreWebView2.PostWebMessageAsJson(_session.InitMessage(ViewId));
                    if (!_session.Quiet) Visuals.AudioFeed.Share(_web.CoreWebView2);
                    _ready = true;
                    foreach (var p in _early) _web.CoreWebView2.PostWebMessageAsJson(p);
                    _early.Clear();
                    break;
                case "view":
                    if (m.TryGetProperty("views", out var vs)) _session.Views = [.. vs.EnumerateArray().Select(v => v.GetString() ?? "")];
                    _session.Rename(this, m.GetProperty("id").GetString() ?? "");
                    if (m.TryGetProperty("titleBar", out var tb) && tb.GetBoolean()) AddTitleBar();
                    break;
                case "size": Resize(N("w"), N("h")); break;
                case "resizing": _resizing = m.GetProperty("on").GetBoolean(); Resize(_w, _h); FollowMouse(_resizing, m.TryGetProperty("click", out var ck) && ck.GetBoolean()); break;
                case "title": Title = m.GetProperty("v").GetString() ?? Title; break;
                case "palette": _session.SetPalette(m.GetProperty("p").GetRawText()); break;
                case "loaded": EngineReady = true; if (!_session.Quiet) Log.Write($"skin {_session.Package.Name}/{ViewId}: ready in {_since.ElapsedMilliseconds} ms"); break;
                case "tip": break; // WebTips
                case "drag": Native(2); break;                  // HTCAPTION
                case "min": WindowState = WindowState.Minimized; break;
                case "closed": ReallyClose(); break;
                case "menu": ShowMenu(m.TryGetProperty("held", out var hi) ? hi.GetInt32() : -1); break;
                case "moveBy": Left += N("x") * _zoom; Top += N("y") * _zoom; break;
                case "scale":
                {
                    double cw = _w * _zoom, ch = _h * _zoom; _session.Scale(this, N("z"));
                    var dir = m.TryGetProperty("dir", out var dv) ? dv.GetString() ?? "" : "";
                    if (dir.Contains("left")) Left += cw - _w * _zoom; if (dir.Contains("top")) Top += ch - _h * _zoom; // the right or bottom side stays put
                    break;
                }
                default: _session.OnMessage(this, m); break;
            }
        }
        catch (Exception ex) { Log.Write("skin message: " + ex.Message); }
    }

    public void Post(string json) { if (_ready) _web.CoreWebView2?.PostWebMessageAsJson(json); else if (!_closing) _early.Add(json); }

    // ---- size, position, title bar ----

    double _barHeight, _w, _h, _zoom = 1;
    internal double CurrentZoom => _zoom;
    bool _resizing;

    /// <summary>Enlarges or shrinks picture and window together. Extra windows keep their place beside the main one.</summary>
    internal void SetZoom(double zoom, Point? around, double change)
    {
        bool bigger = zoom > _zoom; _zoom = zoom;
        if (!bigger) _web.ZoomFactor = zoom;
        if (_placed)
        {
            if (around is { } p) { Left = p.X + (Left - p.X) * change; Top = p.Y + (Top - p.Y) * change; }
            Resize(_w, _h);
        }
        if (bigger) _web.ZoomFactor = zoom;
    }

    void Resize(double w, double h)
    {
        _w = w; _h = h; w = Math.Ceiling(w * _zoom); h = Math.Ceiling(h * _zoom);
        if (_resizing && _placed)
        {
            // Resizing the real window for every mouse move stutters, so it grows in big steps (the spare part is
            // see-through) and gets its exact size at the end.
            const int step = 400;
            double bigW = (Math.Floor(w / step) + 2) * step, bigH = (Math.Floor((h + _barHeight) / step) + 2) * step;
            if (Width < w || Width > bigW + step) Width = bigW;
            if (Height < h + _barHeight || Height > bigH + step) Height = bigH;
            return;
        }
        bool visible = w >= 1 && h >= 1;
        if (!visible) { Width = Height = 64; Left = -20000; _placed = false; ShowInTaskbar = false; _session.KeepTaskbarButton(); return; }
        Width = w; Height = h + _barHeight;
        if (_placed) return;
        _placed = true;
        var area = SystemParameters.WorkArea;
        var open = _session.Windows.Where(x => x != this && x._placed).ToList();
        if (_session.IsTest || Environment.GetEnvironmentVariable("SKINPLAYER_OFFSCREEN") == "1") { Left = -20000; Top = 0; }
        else if (open.Count == 0) { Left = area.Left + Math.Max(0, (area.Width - w) / 2); Top = area.Top + Math.Max(0, (area.Height - Height) / 2); ShowInTaskbar = true; }
        else // extra windows go beside the ones already open
        {
            var last = open[^1];
            Left = last.Left + last.Width + w <= area.Right ? last.Left + last.Width : Math.Max(area.Left, open[0].Left - w);
            Top = Math.Clamp(last.Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
        }
        _session.KeepTaskbarButton();
    }

    /// <summary>Back to the middle of the main screen.</summary>
    internal void Centre()
    {
        if (Environment.GetEnvironmentVariable("SKINPLAYER_OFFSCREEN") == "1") { Left = -20000; Top = 0; return; }
        var area = SystemParameters.WorkArea; Left = area.Left + Math.Max(0, (area.Width - ActualWidth) / 2); Top = area.Top + Math.Max(0, (area.Height - ActualHeight) / 2);
    }

    /// <summary>True when there is something to see in the window: not all of it (nearly) see-through.</summary>
    internal async Task<bool> HasPictureAsync()
    {
        using var ms = new MemoryStream();
        var shot = _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
        if (await Task.WhenAny(shot, Task.Delay(5000)) != shot) throw new TimeoutException("no picture of the window"); // it never comes when the window closes meanwhile
        await shot; ms.Position = 0;
        var pic = new System.Windows.Media.Imaging.FormatConvertedBitmap(System.Windows.Media.Imaging.BitmapFrame.Create(ms, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
        int w = pic.PixelWidth, h = pic.PixelHeight; var px = new byte[w * h * 4]; pic.CopyPixels(px, w * 4, 0);
        int seen = 0, enough = Math.Max(60, w * h / 1000); for (int i = 3; i < px.Length; i += 4) if (px[i] >= 24 && ++seen >= enough) return true;
        return false;
    }

    void AddTitleBar()
    {
        _barHeight = 26;
        var bar = new DockPanel { Height = _barHeight, Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)) };
        Button Make(string text, Action a)
        {
            var b = new Button { Content = text, Width = 36, Background = Brushes.Transparent, Foreground = Brushes.White, BorderThickness = new Thickness(0), Focusable = false };
            b.Click += (_, _) => a(); DockPanel.SetDock(b, Dock.Right); return b;
        }
        bar.Children.Add(Make("✕", RequestClose));
        bar.Children.Add(Make("—", () => WindowState = WindowState.Minimized));
        var t = new TextBlock { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        t.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Title)) { Source = this });
        bar.Children.Add(t);
        bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) DragMove(); };
        DockPanel.SetDock(bar, Dock.Top);
        _root.Children.Insert(0, bar);
    }

    internal void BringForward() { if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }
    internal void SetMinimized(bool min)
    {
        var want = min ? WindowState.Minimized : WindowState.Normal;
        if (WindowState != want) WindowState = want;
        Post($"{{\"t\":\"hidden\",\"on\":{(min ? "true" : "false")}}}");
    }

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    void Native(int hit)
    {
        // The message arrives a moment after the press; if the button is already up there's nothing to drag.
        if (GetAsyncKeyState(GetSystemMetrics(23) != 0 ? 2 : 1) >= 0) return;
        Dispatcher.BeginInvoke(() =>
        {
            ReleaseCapture();
            if (hit == 2) _session.BeginMove(this);
            try { SendMessage(new WindowInteropHelper(this).Handle, 0xA1 /* WM_NCLBUTTONDOWN */, hit, 0); } finally { _session.EndMove(); }
            Post("{\"t\":\"dragEnd\"}");
        });
    }
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i); // 23 = buttons swapped
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    internal static (int X, int Y) MouseNow { get { GetCursorPos(out var p); return (p.X, p.Y); } }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    /// <summary>
    /// While a skin is being resized the mouse is followed here, once a frame, wherever it is: the page only hears about it
    /// while it is over the window, so a quick move past the edge used to leave the resize behind.
    /// </summary>
    /// <param name="untilClick">Started from the menu, with no button held: it goes on until the next click.</param>
    void FollowMouse(bool on, bool untilClick = false)
    {
        CompositionTarget.Rendering -= OnFrame;
        if (!on || _session.IsTest) return;
        GetCursorPos(out _from); _sent = _from; _untilClick = untilClick; _sawDown = false;
        CompositionTarget.Rendering += OnFrame;
    }
    POINT _from, _sent; bool _untilClick, _sawDown;
    void OnFrame(object? s, EventArgs e)
    {
        GetCursorPos(out var p); bool up = GetAsyncKeyState(GetSystemMetrics(23) != 0 ? 2 : 1) >= 0;
        if (!up) _sawDown = true;
        bool end = _untilClick ? _sawDown && up : up;
        if (!end && p.X == _sent.X && p.Y == _sent.Y) return;
        _sent = p;
        Post($"{{\"t\":\"{(end ? "resizeEnd" : "resizeMove")}\",\"dx\":{p.X - _from.X},\"dy\":{p.Y - _from.Y}}}");
        if (end) CompositionTarget.Rendering -= OnFrame;
    }

    // ---- menu ----

    /// <param name="held">A song of SMP's queue was right-clicked: its place among those, else -1.</param>
    void ShowMenu(int held = -1)
    {
        var s = _session.Player.State;
        var menu = new ContextMenu();
        void Add(string text, Action a, bool? check = null, bool enabled = true, string? tip = null)
        {
            var i = new MenuItem { Header = text, IsChecked = check == true, IsEnabled = enabled, ToolTip = tip };
            i.Click += (_, _) => a(); menu.Items.Add(i);
        }
        var q = _session.Player.Held;
        if (held >= 0 && held < q.Items.Count)
        {
            var song = q.Items[held];
            Add($"Remove \"{song.Title.Replace("_", "__")}\" from the queue", () => { int at = q.Items.ToList().FindIndex(h => h.Uri == song.Uri); if (at >= 0) q.Remove(at); });
            Add($"Remove all {q.Items.Count} queued in SMP", () => q.Clear(), tip: "Songs queued in Spotify itself can't be removed by other apps");
            menu.Items.Add(new Separator());
        }
        void Line() => menu.Items.Add(new Separator());

        // just these: Customise, Browse and Play on, Options, Size, Exit (liking is the title's heart and Ctrl+Alt+L; the rest is in Options)
        Add("Customise…", _session.RequestCustomise, tip: "Skins and visualisers: choose, preview, add");
        Line();
        Add(Spotify.SpotifyLauncher.Installed ? "OPEN SPOTIFY" : "GET SPOTIFY FREE", () => Spotify.SpotifyBridge.OpenOrGetSpotify(_session.Player.State.TrackUri), tip: Spotify.SpotifyLauncher.Installed ? "Shows the song that plays in the Spotify app" : "Opens Spotify's download page");
        Add("Browse Spotify…", () => _session.OpenBrowse(), tip: "Your library, search, albums, artists and playlists, in the colours of this skin");
        var on = new MenuItem { Header = "Play on" + (s.Device != "" ? $" ({s.Device})" : ""), IsEnabled = _session.Player.IsSignedIn };
        on.Items.Add(new MenuItem { Header = "Looking for devices…", IsEnabled = false });
        on.SubmenuOpened += async (_, _) =>
        {
            var found = await _session.Player.GetDevicesAsync(); on.Items.Clear();
            if (found.Count == 0) on.Items.Add(new MenuItem { Header = "No devices: open Spotify on one", IsEnabled = false });
            foreach (var d in found) { var i = new MenuItem { Header = d.Name, IsChecked = d.Active, ToolTip = d.Type }; i.Click += (_, _) => _ = _session.Player.TransferAsync(d.Id); on.Items.Add(i); }
        };
        menu.Items.Add(on);
        Line();
        Add("Options…", _session.RequestOptions, tip: "Account, playback, queue, likes, text size, windows, visualisers");
        var size = new MenuItem { Header = "Size" };
        foreach (var z in SkinSession.Sizes.Append((int)Math.Round(_session.Zoom * 100)).Distinct().Order())
        {
            var i = new MenuItem { Header = z + "%", IsChecked = z == (int)Math.Round(_session.Zoom * 100) };
            i.Click += (_, _) => _session.SetZoom(z / 100.0); size.Items.Add(i);
        }
        size.Items.Add(new Separator());
        var drag = new MenuItem { Header = "Resize this window…", ToolTip = "Move the mouse to resize, click to finish. Or drag the window's right or bottom edge." };
        drag.Click += (_, _) => Post("{\"t\":\"edgeResize\"}"); size.Items.Add(drag);
        if (Math.Abs(_session.ScaleOf(ViewId) - 1) > 0.01) { var back = new MenuItem { Header = "This window back to the skin's size" }; back.Click += (_, _) => _session.Scale(this, _session.Zoom); size.Items.Add(back); }
        size.Items.Add(new MenuItem { Header = "Or hold Ctrl and turn the mouse wheel", IsEnabled = false });
        menu.Items.Add(size);
        Line();
        Add("Exit", _session.RequestExit, tip: Settings.Current.CloseSpotifyOnExit ? "Closes SMP and Spotify (change in Options)" : "Closes SMP");
        SkinMenu.Apply(menu, _session.Palette); // in the skin's colours and font, like the Spotify browser
        menu.PlacementTarget = this; menu.Placement = _session.IsTest ? System.Windows.Controls.Primitives.PlacementMode.Relative : System.Windows.Controls.Primitives.PlacementMode.MousePoint; // tests stay off screen
        menu.IsOpen = true;
    }

    // ---- closing: give the skin's onClose script a moment to save its settings ----

    public void RequestClose()
    {
        if (_closing || _closeTimeout.IsEnabled) return;
        if (!_ready) { ReallyClose(); return; }
        _closeTimeout.Start();
        Post("{\"t\":\"close\"}");
    }

    void ReallyClose()
    {
        if (_closing) return;
        _closing = true; _closeTimeout.Stop();
        Close();
        Visuals.AudioFeed.Forget(_web.CoreWebView2); Visuals.Originals.Forget(_web.CoreWebView2);
        _web.Dispose();
        _session.OnWindowClosed(this);
    }
}
