using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using SkinPlayer.Spotify;

namespace SkinPlayer;

/// <summary>
/// How to get your own (free) Spotify app ID, step by step, and the box to paste it in. In the setup guide and in Options > Account.
/// Spotify lets an app made by a person serve only a handful of people, so everyone uses an ID of their own.
/// </summary>
public sealed class SpotifyIdPanel : StackPanel
{
    const string Dashboard = "https://developer.spotify.com/dashboard", Terms = "https://developer.spotify.com/terms";
    static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0xA4, 0xA6, 0xAB)), Green = new SolidColorBrush(Color.FromRgb(0x4F, 0xA3, 0xE0)), Red = new SolidColorBrush(Color.FromRgb(0xF0, 0x8A, 0x7A));
    readonly TextBlock _says = new() { TextWrapping = TextWrapping.Wrap, Margin = new(22, 2, 0, 6), FontSize = 12 };
    public TextBox Box { get; } = new() { Width = 290, Padding = new(6, 4, 6, 4), FontFamily = new("Consolas"), FontSize = 13, MaxLength = 200 };
    /// <summary>There is an ID now, or it was taken away.</summary>
    public event Action? IdChanged;

    public SpotifyIdPanel()
    {
        Step("1", Button("Open Spotify's developer dashboard", () => Open(Dashboard)), "and log in with your Spotify account (Premium is needed). The first time, it asks you to accept Spotify's developer terms.");
        Step("2", null, "Click \"Create app\". Any name and description will do, such as \"My music player\".");
        var copy = Button("Copy", () => { }); copy.Click += (_, _) => { try { Clipboard.SetText(SpotifyAuth.RedirectUri); copy.Content = "Copied ✓"; } catch { } };
        var uri = new TextBox { Text = SpotifyAuth.RedirectUri, IsReadOnly = true, Padding = new(6, 3, 6, 3), FontFamily = new("Consolas"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 0) };
        System.Windows.Automation.AutomationProperties.SetName(uri, "Redirect URI to copy");
        var line = new StackPanel { Orientation = Orientation.Horizontal }; line.Children.Add(uri); line.Children.Add(copy);
        Step("3", null, "Under \"Redirect URIs\", add exactly this:", line);
        Step("4", null, "Tick \"Web API\", then save.");
        System.Windows.Automation.AutomationProperties.SetName(Box, "Client ID");
        Step("5", null, "Copy the app's Client ID from its settings and paste it here. (Not the client secret: SMP never needs it.)", Box);
        Children.Add(_says);
        var terms = new TextBlock { Foreground = Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new(22, 0, 0, 8) };
        var link = new Hyperlink(new Run("Spotify's Developer Terms")) { Foreground = Green, ToolTip = Terms }; link.Click += (_, _) => Open(Terms);
        terms.Inlines.Add(new Run("The app is yours, so you agree to ")); terms.Inlines.Add(link); terms.Inlines.Add(new Run(" yourself. The ID is kept on this PC only.")); Children.Add(terms);
        Box.Text = SpotifyAuth.ClientId; Box.TextChanged += (_, _) => Take(); Say();
    }

    void Take()
    {
        var t = Box.Text.Trim(); bool had = SpotifyAuth.ClientId != "";
        if (t == SpotifyAuth.ClientId) { Say(); return; }
        if (t == "" || SpotifyAuth.Valid(t)) { SpotifyAuth.ClientId = t; IdChanged?.Invoke(); } Say(had);
    }

    void Say(bool had = false)
    {
        var t = Box.Text.Trim();
        (_says.Text, _says.Foreground) = t == "" ? ("", Dim) : SpotifyAuth.Valid(t) ? ("✓ Looks like a Client ID. Next: link your account.", Green)
            : ($"That isn't a Client ID: it is 32 characters long, only 0-9 and a-f (this is {t.Length}).", Red);
        if (had && t != "" && !SpotifyAuth.Valid(t)) _says.Text += " The one you had is still used.";
        _says.Visibility = t == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    void Step(string n, UIElement? first, string text, UIElement? below = null)
    {
        var d = new DockPanel { Margin = new(0, 0, 0, 8) }; var num = new TextBlock { Text = n, Width = 22, Foreground = Green, FontWeight = FontWeights.SemiBold }; DockPanel.SetDock(num, Dock.Left); d.Children.Add(num);
        var s = new StackPanel(); if (first != null) s.Children.Add(first); s.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        if (below is FrameworkElement b) { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new(0, 4, 0, 0); s.Children.Add(b); }
        d.Children.Add(s); Children.Add(d);
    }

    static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, Style = Customise.ButtonStyle(), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 3) }; b.Click += (_, _) => click(); return b;
    }
    static void Open(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception ex) { Log.Write("open link: " + ex.Message); } }
}
