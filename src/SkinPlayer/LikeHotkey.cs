using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SkinPlayer;

/// <summary>Ctrl+Alt+L likes the current song, or takes it back, whatever program is in front. A short message shows what happened.</summary>
public sealed class LikeHotkey : IDisposable
{
    const int Id = 1, WM_HOTKEY = 0x312; const uint Alt = 1, Ctrl = 2, NoRepeat = 0x4000;
    readonly HwndSource _window = new(new HwndSourceParameters("SkinPlayer hotkey") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }); // never visible
    readonly Skins.ISkinPlayer _player;
    readonly Func<Window?> _near;
    bool _on;

    /// <summary>Another program already uses the keys.</summary>
    public static bool Taken { get; private set; }

    public LikeHotkey(Skins.ISkinPlayer player, Func<Window?> near)
    {
        _player = player; _near = near;
        _window.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) => { if (msg == WM_HOTKEY && w == Id) { handled = true; Press(); } return 0; });
        Settings.Current.Changed += Apply; Apply();
    }

    void Apply()
    {
        bool want = Settings.Current.LikeHotkey; if (want == _on) return;
        if (!want) { UnregisterHotKey(_window.Handle, Id); _on = Taken = false; return; }
        _on = RegisterHotKey(_window.Handle, Id, Ctrl | Alt | NoRepeat, 'L'); Taken = !_on;
        if (Taken) Log.Write("Ctrl+Alt+L is already used by another program");
    }

    internal async void Press()
    {
        try
        {
            var title = _player.State.Title; var now = await _player.ToggleLikeAsync();
            Show(now switch { true => "♥", false => "♡", _ => "" }, now switch { true => "Liked", false => "Removed from Liked Songs", _ => _player.IsSignedIn ? "Couldn't like this just now" : "Sign in to like songs" }, title);
        }
        catch (Exception ex) { Log.Write("like: " + ex.Message); }
    }

    Window? _message;
    internal Window? Message => _message;
    void Show(string heart, string what, string title)
    {
        _message?.Close();
        var text = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(14, 9, 16, 9) };
        if (heart != "") text.Children.Add(new TextBlock { Text = heart + "︎", FontFamily = new("Segoe UI Symbol"), FontSize = 20, Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0xD7, 0x60)), Margin = new(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lines.Children.Add(new TextBlock { Text = what, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        if (title != "") lines.Children.Add(new TextBlock { Text = title, FontSize = 11.5, Foreground = Brushes.LightGray, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(lines);
        var m = _message = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false, Topmost = true, IsHitTestVisible = false, Focusable = false,
            SizeToContent = SizeToContent.WidthAndHeight, Left = -9999, Top = -9999, Opacity = 0,
            Content = new Border { CornerRadius = new(8), Background = new SolidColorBrush(Color.FromArgb(235, 28, 28, 28)), Child = text },
        };
        m.Show();
        var area = SystemParameters.WorkArea; double x = area.Right - m.ActualWidth - 20, y = area.Bottom - m.ActualHeight - 20;
        if (_near() is { IsVisible: true, WindowState: WindowState.Normal } w) { x = w.Left + (w.ActualWidth - m.ActualWidth) / 2; y = w.Top + w.ActualHeight + 6; if (y + m.ActualHeight > SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 50) y = w.Top - m.ActualHeight - 6; }
        m.Left = x; m.Top = y;
        var fade = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(2) };
        foreach (var (at, v) in new[] { (0.15, 1.0), (1.5, 1.0), (2.0, 0.0) }) fade.KeyFrames.Add(new LinearDoubleKeyFrame(v, TimeSpan.FromSeconds(at)));
        fade.Completed += (_, _) => { m.Close(); if (_message == m) _message = null; };
        m.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    public void Dispose() { Settings.Current.Changed -= Apply; if (_on) UnregisterHotKey(_window.Handle, Id); _window.Dispose(); }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
}
