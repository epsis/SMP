using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;

namespace SkinPlayer;

/// <summary>
/// Tooltips for pages in our web views. The browser's own tips come up far from the mouse in a <see cref="WebView2CompositionControl"/>,
/// so Engine/tips.js takes them off the page and says here what to show; Windows then puts it next to the mouse,
/// whatever the skin's size and the screen's scaling, and keeps it on the screen.
/// </summary>
public sealed class WebTips
{
    readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 380 };
    readonly DispatcherTimer _timer = new();
    readonly Window _window;
    string _next = ""; DateTime _gone;
    internal ToolTip Tip { get; }
    internal static bool InTests; internal static WebTips? Last; // for SkinTester

    WebTips(Window window)
    {
        _window = window; Tip = new() { Placement = PlacementMode.Mouse, Content = _text };
        _timer.Tick += (_, _) => Tick(); window.Closed += (_, _) => Hide(); window.IsVisibleChanged += (_, _) => { if (!window.IsVisible) Hide(); };
        if (Environment.GetEnvironmentVariable("SKINPLAYER_OFFSCREEN") == "1" || InTests) Tip.Opacity = 0; Last = this;
    }

    /// <summary>Call this once the web view is there and before it shows its page.</summary>
    public static async Task<WebTips> AttachAsync(WebView2CompositionControl web, Window window)
    {
        var tips = new WebTips(window);
        web.CoreWebView2.WebMessageReceived += (_, e) =>
        {
            try
            {
                using var d = JsonDocument.Parse(e.WebMessageAsJson); var m = d.RootElement;
                if (m.ValueKind == JsonValueKind.Object && m.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "tip") tips.Show(m.GetProperty("v").GetString() ?? "", m.GetProperty("same").GetBoolean());
            }
            catch (Exception ex) { Log.Write("tooltip: " + ex.Message); }
        };
        using var s = typeof(WebTips).Assembly.GetManifestResourceStream("Engine.tips.js")!; using var r = new StreamReader(s);
        await web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(await r.ReadToEndAsync()); // in the pages inside the page as well
        return tips;
    }

    public void Hide() => Show("", false);

    void Show(string text, bool same)
    {
        if (same && Tip.IsOpen && text != "") { _text.Text = text; return; } // a tip that counts along stays where it is
        _timer.Stop(); if (Tip.IsOpen) { Tip.IsOpen = false; _gone = DateTime.Now; }
        _next = text; if (text == "") return;
        _timer.Interval = TimeSpan.FromMilliseconds((DateTime.Now - _gone).TotalMilliseconds < 300 ? 100 : 500); _timer.Start(); // quicker from one button to the next
    }

    void Tick()
    {
        _timer.Stop(); if (Tip.IsOpen) { Tip.IsOpen = false; return; } // long enough
        if (_next == "" || !_window.IsVisible) return;
        _text.Text = _next; Tip.PlacementTarget = _window; Tip.IsOpen = true; _timer.Interval = TimeSpan.FromSeconds(8); _timer.Start();
    }
}
