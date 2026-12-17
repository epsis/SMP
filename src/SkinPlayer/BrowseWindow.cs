using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SkinPlayer.Skins;

namespace SkinPlayer;

/// <summary>
/// The Browse window: Spotify library, search, albums, artists and playlists (Engine\browse.html), for skins with no room
/// for a Browse tab in their playlist. It opens beside the skin and moves with it when "Lock windows" is on.
/// </summary>
public sealed class BrowseWindow : Window
{
    readonly ISkinPlayer _player;
    readonly WebView2CompositionControl _web = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 32, 33, 36), AllowExternalDrop = false };
    readonly Func<Task<CoreWebView2Environment>> _environment;
    public string? StartWith { get; init; }
    public double TextScale { get; set; } = 1;
    public void SetText(double k) { TextScale = k; if (_web.CoreWebView2 is { } c) _ = c.ExecuteScriptAsync("window.setText && setText(" + k.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")"); }

    /// <summary>The skin's look (JSON: fg, bg, font, img), given to the page once it is there and whenever it changes.</summary>
    public string? Palette { get; set; }
    public void SetPalette(string json) { Palette = json; if (_web.CoreWebView2 is { } c && _pageReady) c.PostWebMessageAsJson("{\"t\":\"skin\",\"p\":" + json + "}"); }
    bool _pageReady;

    public BrowseWindow(ISkinPlayer player, Func<Task<CoreWebView2Environment>> environment)
    {
        _player = player; _environment = environment;
        Title = "Spotify browser"; Width = 760; Height = 560; MinWidth = 420; MinHeight = 300;
        Background = new SolidColorBrush(Color.FromRgb(32, 33, 36)); Content = _web; ShowInTaskbar = true;
        Loaded += async (_, _) => await StartAsync();
        Closed += (_, _) => { _player.StateChanged -= OnState; _web.Dispose(); };
    }

    /// <summary>Goes to a section (such as "lib-albums") in the window that is already open.</summary>
    public void Show(string start) { if (_web.CoreWebView2 is { } c && _pageReady) _ = c.ExecuteScriptAsync("window.goTo?.('" + start + "')"); Activate(); }

    public CoreWebView2 Core => _web.CoreWebView2;

    async Task StartAsync()
    {
        try
        {
            await _web.EnsureCoreWebView2Async(await _environment());
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false; core.Settings.AreDevToolsEnabled = false; core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false; core.Settings.IsZoomControlEnabled = false;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => { if (!Spotify.Covers.Serve(core, e)) SkinWindow.Serve(core, e, name => name == "/art" ? _player.State.AlbumArt : null); };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://skin.local/engine/browse.html")) e.Cancel = true; };
            core.WebMessageReceived += OnMessage;
            _player.StateChanged += OnState;
            core.NavigationCompleted += (_, _) => { _pageReady = true; if (Palette != null) SetPalette(Palette); };
            await WebTips.AttachAsync(_web, this);
            core.Navigate("https://skin.local/engine/browse.html?text=" + TextScale.ToString(System.Globalization.CultureInfo.InvariantCulture) + (StartWith != null ? "&start=" + StartWith : ""));
        }
        catch (Exception ex) { Log.Write("browse window: " + ex.Message); }
    }

    void OnState() => Dispatcher.BeginInvoke(() => { if (_web.CoreWebView2 is { } c) c.PostWebMessageAsJson(new JsonObject { ["t"] = "now", ["uri"] = _player.State.TrackUri }.ToJsonString()); });

    async void OnMessage(object? s, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var m = JsonNode.Parse(e.WebMessageAsJson) as JsonObject;
            if (m?["t"]?.ToString() != "browse" || m["req"] is not JsonObject req) return;
            var id = req["id"]?.GetValue<int>() ?? 0; req.Remove("id");
            var answer = await _player.Browser.AskAsync(req);
            _web.CoreWebView2?.PostWebMessageAsJson(new JsonObject { ["t"] = "browse", ["id"] = id, ["data"] = answer }.ToJsonString());
        }
        catch (Exception ex) { Log.Write("browse window: " + ex.Message); }
    }

    /// <summary>Beside the given window: on its right when there is room, else on its left.</summary>
    public void PlaceBeside(Window? w)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        var area = SystemParameters.WorkArea;
        if (w == null || w.Left < -10000) { Left = area.Left + (area.Width - Width) / 2; Top = area.Top + (area.Height - Height) / 2; return; }
        Left = w.Left + w.ActualWidth + Width <= area.Right ? w.Left + w.ActualWidth : Math.Max(area.Left, w.Left - Width);
        Top = Math.Clamp(w.Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
    }
}
