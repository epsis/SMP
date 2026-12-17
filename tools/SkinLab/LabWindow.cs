using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SkinLab;

/// <summary>Run it and read the report, without the command line.</summary>
sealed class LabWindow : Window
{
    readonly WebView2 _page = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x1E, 0x1E, 0x1E) };
    readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0), Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBox _only = new() { Width = 180, Padding = new(6, 4, 6, 4), ToolTip = "Part of a skin's name. Empty: all skins." };
    readonly Button _run = new() { Content = "Test skins", ToolTip = "Tests all skins, or those whose name has the text in it", Padding = new(14, 5, 14, 5), Margin = new(0, 0, 8, 0) };
    readonly Button _pick = new() { Content = "Test other skins…", ToolTip = "Skin files that aren't in your folders", Padding = new(14, 5, 14, 5), Margin = new(0, 0, 8, 0) };
    CancellationTokenSource? _stop;

    public LabWindow()
    {
        Title = "SkinLab"; Width = 1260; Height = 860; WindowStartupLocation = WindowStartupLocation.CenterScreen; Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)); Foreground = Brushes.White; FontFamily = new("Segoe UI"); FontSize = 13;
        var left = new StackPanel { Orientation = Orientation.Horizontal }; left.Children.Add(_run); left.Children.Add(_pick); left.Children.Add(new TextBlock { Text = "Name has", VerticalAlignment = VerticalAlignment.Center, Margin = new(4, 0, 6, 0) }); left.Children.Add(_only);
        var bar = new DockPanel { Margin = new(12) }; bar.Children.Add(left); bar.Children.Add(_status);
        var root = new DockPanel(); DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar); root.Children.Add(_page); Content = root;
        _run.Click += (_, _) => { if (_stop != null) { _stop.Cancel(); _status.Text = "Stopping…"; } else _ = RunAsync(Program.DefaultSkins(), _only.Text.Trim() is { Length: > 0 } t ? t : null); };
        _pick.Click += (_, _) => { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Skins|*.wmz", Multiselect = true }; if (_stop == null && d.ShowDialog(this) == true) _ = RunAsync(d.FileNames, null); };
        Loaded += async (_, _) =>
        {
            await _page.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, Path.Combine(Path.GetTempPath(), "SkinLab", "window")));
            Open(Directory.Exists(Program.Runs) ? Directory.GetDirectories(Program.Runs).Where(d => File.Exists(Path.Combine(d, "report.html"))).Order().LastOrDefault() : null);
        };
        if (Environment.GetEnvironmentVariable("SKINLAB_TEST") is { } png) // a picture of this window, taken off screen
        {
            WindowStartupLocation = WindowStartupLocation.Manual; Left = -20000; ShowActivated = ShowInTaskbar = false;
            Loaded += async (_, _) => { await Task.Delay(6000); var r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32); r.Render(this); var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(r)); using (var f = File.Create(png)) e.Save(f); Console.WriteLine(_page.CoreWebView2?.DocumentTitle + " | " + _page.Source); Close(); };
        }
        Closing += (_, _) => _stop?.Cancel();
    }

    async Task RunAsync(string[] skins, string? only)
    {
        _stop = new(); _run.Content = "Stop"; _pick.IsEnabled = false; var dir = Program.NewRunFolder();
        try { var b = new Batch(skins, dir, 5, only, null) { Stop = _stop.Token }; b.Progress += s => Dispatcher.BeginInvoke(() => _status.Text = s); await Task.Run(b.RunAsync); Open(dir); }
        catch (OperationCanceledException) { _status.Text = "Stopped"; }
        catch (Exception ex) { _status.Text = ex.Message; }
        _stop = null; _run.Content = "Test skins"; _pick.IsEnabled = true;
    }

    void Open(string? dir)
    {
        if (dir == null) { _status.Text = "No report yet. Testing all skins takes a while."; return; }
        _page.CoreWebView2.Navigate(new Uri(Path.Combine(dir, "report.html")).AbsoluteUri); _status.Text = Path.GetFileName(dir);
    }
}

/// <summary>"SkinLab picture page.html out.png": for looking at a page without a window on the screen.</summary>
sealed class Picture : Window
{
    public Picture(string page, string png)
    {
        var web = new WebView2(); Content = web; Left = -20000; Top = 0; Width = 1280; Height = 1500; WindowStyle = WindowStyle.None; ShowInTaskbar = false; ShowActivated = false;
        Loaded += async (_, _) =>
        {
            await web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, Path.Combine(Path.GetTempPath(), "SkinLab", "window")));
            web.CoreWebView2.NavigationCompleted += async (_, _) => { await Task.Delay(400); using (var f = File.Create(png)) await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f); Close(); };
            web.CoreWebView2.Navigate(page.Contains("://") ? page : new Uri(Path.GetFullPath(page)).AbsoluteUri);
        };
    }
}
