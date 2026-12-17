using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SkinPlayer;

/// <summary>
/// The SMP window: Skins, Visualisers and Options, as pages (the plain controls are the "skinless player", opened
/// from Options). Files dropped anywhere on it, or chosen with "Add…", go into the right library (<see cref="Importer"/>),
/// and a short note says what became of each. There is one; asking again brings it forward on the page asked for.
/// </summary>
public sealed class Customise : Window
{
    public enum Tab { Skins, Visualisers, Options }
    public SkinGallery Skins { get; }
    public VisualGallery Visuals { get; }
    public OptionsPage Options { get; }
    readonly ToggleButton _skinsTab, _visualsTab, _optionsTab;
    readonly Button _add; readonly TextBlock _hint;
    readonly StackPanel _notes = new() { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 0, 0, 46), IsHitTestVisible = false };
    readonly Border _dropHint;
    public Tab Showing { get; private set; }
    /// <summary>Escape closes the window, unless it is the program itself (no skin open): then it only goes down to the taskbar.</summary>
    public Func<bool> EscapeCloses { get; set; } = () => true;
    /// <summary>What the last adding did, for tests.</summary>
    public List<Imported> LastAdded { get; private set; } = [];

    public event Action<string>? SkinChosen;
    public event Action<string>? VisualChosen;

    static readonly Brush Back = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Fore = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)), Green = new SolidColorBrush(Color.FromRgb(0x4F, 0xA3, 0xE0));

    public Customise(string? skin, Func<string?> visual, Tab tab, Spotify.SpotifyBridge? bridge = null, Func<SkinPlayer.Skins.SkinSession?>? session = null, Action? skinless = null, Action? setup = null)
    {
        Title = "SMP"; Width = 1140; Height = 800; MinWidth = 640; MinHeight = 420; WindowStartupLocation = WindowStartupLocation.CenterScreen; Topmost = true;
        Background = Back; Foreground = Fore; FontFamily = new("Segoe UI"); UseLayoutRounding = true; AllowDrop = true;
        Skins = new SkinGallery(skin); Visuals = new VisualGallery(visual); Options = new OptionsPage(bridge, session ?? (() => null), skinless, setup);
        Skins.Chosen += p => SkinChosen?.Invoke(p); Visuals.Picked += id => VisualChosen?.Invoke(id);

        ToggleButton TabButton(string text) { var b = new ToggleButton { Content = text, Style = TabStyle(), Margin = new(0, 0, 4, 0) }; AutomationPropertiesName(b, text); return b; }
        _skinsTab = TabButton("Skins"); _visualsTab = TabButton("Visualisers"); _optionsTab = TabButton("Options");
        _skinsTab.Click += (_, _) => Show(Tab.Skins); _visualsTab.Click += (_, _) => Show(Tab.Visualisers); _optionsTab.Click += (_, _) => Show(Tab.Options);
        var add = _add = new Button { Content = "Add…", Style = ButtonStyle() }; add.Click += (_, _) => AddFromDialog();
        var bar = new DockPanel { Margin = new(14, 12, 14, 0), LastChildFill = false };
        DockPanel.SetDock(add, Dock.Right); bar.Children.Add(add); bar.Children.Add(_skinsTab); bar.Children.Add(_visualsTab); bar.Children.Add(_optionsTab);
        // the tip about dropping files: at the bottom, in the words of the page
        _hint = new TextBlock { Opacity = 0.6, FontSize = 12, Margin = new(18, 0, 18, 10), TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center };

        var pages = new Grid(); pages.Children.Add(Skins); pages.Children.Add(Visuals); pages.Children.Add(Options);
        Options.Margin = new(0, 4, 0, 0);
        _dropHint = new Border { Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x14, 0x14, 0x14)), BorderBrush = Green, BorderThickness = new(3), CornerRadius = new(10), Margin = new(10), Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            Child = new TextBlock { Text = "Drop to add", FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = Fore, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var layers = new Grid(); layers.Children.Add(pages); layers.Children.Add(_dropHint); layers.Children.Add(_notes);
        var root = new DockPanel { Background = Back }; DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(_hint, Dock.Bottom); DockPanel.SetDock(_help, Dock.Top); root.Children.Add(bar); root.Children.Add(_help); root.Children.Add(_hint); root.Children.Add(layers); Content = root;

        // the tunnelling events come first, before the web page can claim the files
        PreviewDragEnter += OnDragOver; PreviewDragOver += OnDragOver; PreviewDragLeave += (_, _) => _dropHint.Visibility = Visibility.Collapsed; PreviewDrop += OnDrop;
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { if (EscapeCloses()) Close(); else WindowState = WindowState.Minimized; } };
        Closed += (_, _) => { Skins.Stop(); Visuals.Stop(); };
        Show(tab);
    }

    readonly Border _help = new() { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Color.FromRgb(0x4A, 0x3A, 0x12)), CornerRadius = new(6), Margin = new(14, 10, 14, 0), Padding = new(12, 8, 12, 8) };
    /// <summary>For tests: what the help line says.</summary>
    public string HelpText => _help.Visibility == Visibility.Visible && _help.Child is DockPanel d ? d.Children.OfType<TextBlock>().First().Text : "";
    /// <summary>A line across the top that stays until dealt with, with a button when something can be done about it.</summary>
    public void ShowHelp(string text, string? button = null, Action? act = null)
    {
        var d = new DockPanel();
        if (button != null) { var b = new Button { Content = button, Style = ButtonStyle(), Margin = new(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; b.Click += (_, _) => { HideHelp(); act?.Invoke(); }; DockPanel.SetDock(b, Dock.Right); d.Children.Add(b); }
        d.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }); _help.Child = d; _help.Visibility = Visibility.Visible;
    }
    public void HideHelp() => _help.Visibility = Visibility.Collapsed;

    public void Show(Tab tab)
    {
        Showing = tab; _skinsTab.IsChecked = tab == Tab.Skins; _visualsTab.IsChecked = tab == Tab.Visualisers; _optionsTab.IsChecked = tab == Tab.Options;
        _add.Visibility = tab == Tab.Options ? Visibility.Collapsed : Visibility.Visible;
        _add.ToolTip = tab == Tab.Skins ? "Add skins (.wmz) from files" : "Add MilkDrop presets (.milk, .zip) from files";
        _hint.Text = tab == Tab.Skins ? "Tip: drop .wmz skins anywhere on this window to add them" : tab == Tab.Visualisers ? "Tip: drop MilkDrop presets (.milk files, .zip packs or folders) anywhere on this window to add them" : "";
        _hint.Visibility = tab == Tab.Options ? Visibility.Collapsed : Visibility.Visible;
        Skins.Visibility = tab == Tab.Skins ? Visibility.Visible : Visibility.Collapsed; Visuals.Visibility = tab == Tab.Visualisers ? Visibility.Visible : Visibility.Collapsed;
        Options.Visibility = tab == Tab.Options ? Visibility.Visible : Visibility.Collapsed;
        if (tab == Tab.Skins && IsLoaded) Skins.FocusSearch();
        Settings.Current.WindowPage = tab.ToString();
    }

    /// <summary>Brings the window forward on a page: restored if minimised, and on a screen.</summary>
    public void Bring(Tab tab)
    {
        Show(tab);
        if (!IsVisible) Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        KeepOnScreen(); Activate();
    }

    /// <summary>Where it was last time, kept on a screen that is there now.</summary>
    public void PlaceAsBefore()
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        var area = SystemParameters.WorkArea;
        if (Settings.Current.WindowBounds is [var x, var y, var w, var h]) { Left = x; Top = y; Width = Math.Max(MinWidth, w); Height = Math.Max(MinHeight, h); }
        else { Width = Math.Min(Width, area.Width - 40); Height = Math.Min(Height, area.Height - 40); Left = area.Left + (area.Width - Width) / 2; Top = area.Top + (area.Height - Height) / 2; }
        KeepOnScreen();
        Closing += (_, _) => { if (WindowState == WindowState.Normal) Settings.Current.WindowBounds = [Left, Top, Width, Height]; Settings.Current.Save(); };
    }

    void KeepOnScreen()
    {
        if (Environment.GetEnvironmentVariable("SKINPLAYER_OFFSCREEN") == "1") return; // tests keep it off the screen
        Fit();
    }
    void Fit()
    {
        double l = SystemParameters.VirtualScreenLeft, t = SystemParameters.VirtualScreenTop, r = l + SystemParameters.VirtualScreenWidth, b = t + SystemParameters.VirtualScreenHeight;
        Width = Math.Min(Width, SystemParameters.VirtualScreenWidth); Height = Math.Min(Height, SystemParameters.VirtualScreenHeight);
        if (Left < l || Left + 100 > r || Top < t || Top + 60 > b) { var a = SystemParameters.WorkArea; Left = a.Left + Math.Max(0, (a.Width - Width) / 2); Top = a.Top + Math.Max(0, (a.Height - Height) / 2); }
    }

    // ---- adding ----

    void OnDragOver(object s, DragEventArgs e)
    {
        bool files = e.Data.GetDataPresent(DataFormats.FileDrop); e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true;
        _dropHint.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
    }

    async void OnDrop(object s, DragEventArgs e)
    {
        e.Handled = true; _dropHint.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await AddAsync(paths);
    }

    void AddFromDialog()
    {
        var pick = Showing == Tab.Skins
            ? new Microsoft.Win32.OpenFileDialog { Title = "Add skins", Multiselect = true, Filter = "Windows Media Player skins|*.wmz;*.wms;*.zip|All files|*.*" }
            : new Microsoft.Win32.OpenFileDialog { Title = "Add visualisers", Multiselect = true, Filter = "MilkDrop presets|*.milk;*.zip;*.avs;*.dll|All files|*.*" };
        if (pick.ShowDialog(this) == true) _ = AddAsync(pick.FileNames);
    }

    /// <summary>Adds the files, says what happened, and shows the new ones with fresh pictures.</summary>
    public async Task AddAsync(IEnumerable<string> paths)
    {
        var list = paths.ToList(); List<Imported> done;
        try { done = await Task.Run(() => Importer.Add(list)); } catch (Exception ex) { Note("Couldn't add: " + ex.Message, false); return; }
        LastAdded = done;
        foreach (var d in done.Take(6)) Note($"{d.Name}: {d.Note}", d.Added);
        if (done.Count > 6) Note($"and {done.Count - 6} more ({done.Skip(6).Count(d => d.Added)} added)", true);
        foreach (var d in done) Log.Write($"adding {d.Name}: {d.Note}");
        var skins = done.Where(d => d.Skin && d.Where != null).ToList(); var visuals = done.Where(d => !d.Skin && d.Added && d.Where != null).Select(d => d.Where!).ToList();
        if (skins.Count > 0 && (visuals.Count == 0 || Showing == Tab.Skins)) { Show(Tab.Skins); await Skins.ShowNewAsync(skins[^1].Where!); }
        else if (visuals.Count > 0) Show(Tab.Visualisers);
        if (visuals.Count > 0 || done.Any(d => !d.Skin && d.Where != null)) await Visuals.ShowNewAsync(done.Where(d => !d.Skin && d.Where != null).Select(d => d.Where!));
    }

    /// <summary>A short note at the bottom that goes away by itself.</summary>
    void Note(string text, bool good)
    {
        var b = new Border { Background = new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)), BorderBrush = good ? Green : new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x3C)), BorderThickness = new(0, 0, 0, 0), CornerRadius = new(6), Padding = new(14, 8, 14, 8), Margin = new(0, 4, 0, 0), MaxWidth = 760,
            Child = new TextBlock { Text = (good ? "✓  " : "✕  ") + text, Foreground = Fore, FontSize = 13, TextWrapping = TextWrapping.Wrap } };
        b.BorderThickness = new(4, 0, 0, 0); System.Windows.Automation.AutomationProperties.SetLiveSetting(b, System.Windows.Automation.AutomationLiveSetting.Polite);
        _notes.Children.Add(b); while (_notes.Children.Count > 8) _notes.Children.RemoveAt(0);
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(good ? 5 : 9) };
        t.Tick += (_, _) => { t.Stop(); var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(400)); fade.Completed += (_, _) => _notes.Children.Remove(b); b.BeginAnimation(OpacityProperty, fade); }; t.Start();
    }

    // ---- looks ----

    static void AutomationPropertiesName(DependencyObject o, string n) => System.Windows.Automation.AutomationProperties.SetName(o, n);
    static Style? _tab, _button;
    internal static Style TabStyle() => _tab ??= Make(typeof(ToggleButton), true);
    internal static Style ButtonStyle() => _button ??= Make(typeof(Button), false);
    static Style Make(Type t, bool tab)
    {
        var border = new FrameworkElementFactory(typeof(Border), "B"); border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4)); border.SetValue(Border.PaddingProperty, new Thickness(tab ? 18 : 16, 7, tab ? 18 : 16, 7));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var text = new FrameworkElementFactory(typeof(ContentPresenter)); text.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center); text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center); border.AppendChild(text);
        var template = new ControlTemplate(t) { VisualTree = border };
        var over = new Trigger { Property = IsMouseOverProperty, Value = true }; over.Setters.Add(new Setter(OpacityProperty, 0.85, "B")); template.Triggers.Add(over);
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true }; focus.Setters.Add(new Setter(Border.BorderBrushProperty, Brushes.White, "B")); focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1), "B")); template.Triggers.Add(focus);
        var style = new Style(t); style.Setters.Add(new Setter(TemplateProperty, template)); style.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A))));
        style.Setters.Add(new Setter(ForegroundProperty, Fore)); style.Setters.Add(new Setter(FontSizeProperty, tab ? 14.0 : 13.0));
        if (tab) { var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true }; on.Setters.Add(new Setter(BackgroundProperty, Fore)); on.Setters.Add(new Setter(ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)))); style.Triggers.Add(on); }
        return style;
    }
}
