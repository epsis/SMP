using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SkinPlayer.Library;

namespace SkinPlayer;

/// <summary>
/// The equaliser and every sound effect for your own files, for Options and the skinless player. Skins set the same values
/// (<see cref="Equaliser"/>), so this follows them, and a skin that is open follows this.
/// </summary>
public sealed class SoundPanel : StackPanel
{
    static Settings My => Settings.Current;
    static readonly Brush Fg = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)), Dim = new SolidColorBrush(Color.FromRgb(0xA4, 0xA6, 0xAB));
    readonly Func<Skins.SkinSession?> _skin; readonly List<Action> _show = []; bool _showing, _queued, _tell;

    public SoundPanel(Func<Skins.SkinSession?> skin)
    {
        _skin = skin;
        Children.Add(new TextBlock { Text = "For your own files. Spotify's sound can't be changed from here. Skins with an equaliser set the same one.", Foreground = Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6) });
        Check("Equaliser on", () => !My.EqualiserOff, v => Equaliser.Set("$eqoff", v ? 0 : 1));
        var row = Choice("Preset", Equaliser.Presets.Select(p => p.Name), () => Equaliser.Preset, Equaliser.Choose, "\"Custom\" is your own: moving a slider makes it");
        var reset = new Button { Content = "Reset", Padding = new(10, 2, 10, 2), Margin = new(8, 0, 0, 0), ToolTip = "All bands in the middle. Your own preset is kept under \"Custom\"" }; reset.Click += (_, _) => Do(() => Equaliser.Choose(0)); row.Children.Add(reset);
        Children.Add(Bands());
        int[] links = [0, 2, 10]; Choice("Move sliders", ["One at a time", "Loosely together", "Tightly together"], () => Math.Max(0, Array.IndexOf(links, My.EqualiserLink)), i => { My.EqualiserLink = links[i]; My.Save(); });
        Slide("Balance", -100, 100, () => My.Balance, v => Equaliser.Set("$balance", Math.Abs(v) < 4 ? 0 : v), v => v == 0 ? "middle" : $"{Math.Abs(v):0}% {(v < 0 ? "left" : "right")}", 0);
        Slide("Play speed", 0.5, 2, () => Equaliser.Rate, v => Equaliser.Set("$rate", Math.Abs(v - 1) < 0.04 ? 1 : Math.Round(v * 20) / 20), v => $"{v:0.##}×", 1);
        var speeds = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(130, 0, 0, 6) };
        foreach (var (name, speed) in new[] { ("Slow", 0.5), ("Normal", 1.0), ("Fast", 1.4) }) { var b = new Button { Content = name, Padding = new(10, 2, 10, 2), Margin = new(0, 0, 6, 0) }; b.Click += (_, _) => Do(() => Equaliser.Set("$rate", speed)); speeds.Children.Add(b); }
        Children.Add(speeds);
        Check("WOW effects (wider sound, deeper bass)", () => My.Enhance, v => Equaliser.Set("$eqsrs", v ? 1 : 0));
        Slide("Width", 0, 100, () => My.WowLevel, v => Equaliser.Set("$eqwow", v), v => $"{v:0}%", 50);
        Slide("Bass", 0, 100, () => My.BassLevel, v => Equaliser.Set("$eqbass", v), v => $"{v:0}%", 50);
        Choice("Speakers", Equaliser.Speakers, () => My.SpeakerSize, i => Equaliser.Set("$eqspk", i));
        Choice("Quiet mode", ["Off", "Medium difference", "Little difference"], () => My.QuietMode, Equaliser.SetQuiet, "Brings loud and soft parts closer together, for listening late at night");
        Check("Play all songs about equally loud", () => My.VolumeLevelling, v => Equaliser.Set("$eqnorm", v ? 1 : 0));
        Check("Fade from one song into the next", () => My.CrossFade, v => Equaliser.Set("$eqfade", v ? 1 : 0));
        Slide("Fade length", 1, 15, () => My.CrossFadeMs / 1000.0, v => Equaliser.Set("$eqfadems", Math.Round(v * 2) * 500), v => $"{v:0.#} s", 5);
        Show();
        Loaded += (_, _) => { Equaliser.Changed -= Later; Equaliser.Changed += Later; Show(); }; Unloaded += (_, _) => Equaliser.Changed -= Later;
    }

    /// <summary>Something here was moved: set it, then tell the open skin.</summary>
    void Do(Action a) { if (_showing) return; _tell = true; a(); Later(); }
    void Later() // a slider being dragged changes many times a second
    {
        if (_queued) return; _queued = true;
        Dispatcher.BeginInvoke(() => { _queued = false; Show(); if (_tell) { _tell = false; _skin()?.EqualiserChosen(); } }, System.Windows.Threading.DispatcherPriority.Background);
    }
    void Show() { _showing = true; try { foreach (var s in _show) s(); } finally { _showing = false; } }

    static void Named(FrameworkElement e, string name) => System.Windows.Automation.AutomationProperties.SetName(e, name);
    void Check(string text, Func<bool> get, Action<bool> set)
    {
        var c = new CheckBox { Content = text, Foreground = Fg, Margin = new(0, 5, 0, 3) }; c.Click += (_, _) => Do(() => set(c.IsChecked == true)); _show.Add(() => c.IsChecked = get()); Children.Add(c);
    }
    StackPanel Choice(string label, IEnumerable<string> items, Func<int> get, Action<int> set, string? tip = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 3, 0, 3) }; row.Children.Add(new TextBlock { Text = label, Width = 130, VerticalAlignment = VerticalAlignment.Center });
        var box = new ComboBox { Width = 170, ToolTip = tip }; foreach (var t in items) box.Items.Add(t); Named(box, label);
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) Do(() => set(box.SelectedIndex)); }; _show.Add(() => box.SelectedIndex = get());
        row.Children.Add(box); Children.Add(row); return row;
    }
    void Slide(string label, double min, double max, Func<double> get, Action<double> set, Func<double, string> say, double middle)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 3, 0, 3) }; row.Children.Add(new TextBlock { Text = label, Width = 130, VerticalAlignment = VerticalAlignment.Center });
        var s = new Slider { Minimum = min, Maximum = max, Width = 170, IsMoveToPointEnabled = true, LargeChange = (max - min) / 10, SmallChange = (max - min) / 100, ToolTip = "Double-click: back to normal", VerticalAlignment = VerticalAlignment.Center }; Named(s, label);
        var v = new TextBlock { Foreground = Dim, Margin = new(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        s.ValueChanged += (_, _) => Do(() => set(s.Value)); s.MouseDoubleClick += (_, _) => Do(() => set(middle));
        _show.Add(() => { if (!Held(s)) s.Value = get(); v.Text = say(get()); }); row.Children.Add(s); row.Children.Add(v); Children.Add(row);
    }
    static bool Held(Slider s) => (s.Template?.FindName("PART_Track", s) as Track)?.Thumb?.IsDragging == true;

    UIElement Bands()
    {
        var g = new UniformGrid { Rows = 1, Columns = 10, Width = 430, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 6) };
        for (int i = 0; i < 10; i++)
        {
            int b = i; double hz = Equaliser.Bands[i]; string name = hz < 1000 ? $"{hz:0} Hz" : $"{hz / 1000:0} kHz";
            var s = new Slider { Orientation = Orientation.Vertical, Minimum = -14, Maximum = 14, Height = 120, SmallChange = 0.5, LargeChange = 2, HorizontalAlignment = HorizontalAlignment.Center, ToolTip = name + ". Double-click: back to the middle" }; Named(s, name);
            var v = new TextBlock { Foreground = Dim, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            s.ValueChanged += (_, _) => Do(() => Equaliser.Move(b, Math.Round(s.Value * 10) / 10, My.EqualiserLink)); s.MouseDoubleClick += (_, _) => Do(() => Equaliser.Move(b, 0, 0));
            _show.Add(() => { if (!Held(s)) s.Value = Equaliser.Gain(b); v.Text = Equaliser.Gain(b).ToString("+0.#;-0.#;0"); });
            var c = new StackPanel(); c.Children.Add(v); c.Children.Add(s); c.Children.Add(new TextBlock { Text = name, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center }); g.Children.Add(c);
        }
        return g;
    }
}
