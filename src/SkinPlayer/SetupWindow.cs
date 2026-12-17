using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SkinPlayer;

/// <summary>
/// First-time setup, step by step: welcome, linking Spotify, getting skins (where to find them, adding them), and choosing the
/// first skin. Setup is finished once that skin has loaded (<see cref="Settings.SetupDone"/>); Options > "Run setup again" shows
/// it again.
/// </summary>
public sealed class SetupWindow : Window
{
    /// <summary>Places to download skins: checked by hand to be there and to offer .wmz skins (December 2026), but for WinCustomize, which only lets people in.</summary>
    public static readonly (string Name, string Url, string What)[] Sources =
    [
        ("The WMP skins archive (Google Drive)", "https://drive.google.com/drive/folders/10H8QJ2nsW-eONtmVcGLTA3iaU9PSuXd-",
            "The internet's largest archive of WMP skins. Thank you [kandiwuff](https://www.youtube.com/watch?v=OeIptzx6YHY) for making your video that would ultimately inspire this!"),
        ("Internet Archive: Windows Media Player Skins Collection", "https://archive.org/details/windowsmediaplayerskinscollection",
            "About 160 classic skins from the early 2000s, Microsoft's own among them. Download the collection's original files and add the .wmz skins inside."),
        ("Windows Media Player Skins Archive", "https://wmpskinsarchive.neocities.org/",
            "About 175 skins with a picture of each; every skin downloads on its own, no account needed."),
        ("WMP Goodies", "https://sites.google.com/view/wmpgoodies/skins",
            "Over 250 skins, old and newer, each with its own download link."),
        ("w2krepo: Windows Media Player skins", "http://w2krepo.somnolescent.net/Windows%20Media%20Player/Skins/",
            "A plain list of about 185 skins; click one to download it, no account needed."),
        ("WinCustomize: Windows Media Player", "https://www.wincustomize.com/explore/winmedia",
            "The Windows Media Player section of a long-running site for skins made by fans."),
    ];

    readonly Func<bool> _signedIn; readonly Func<Task> _signIn;
    readonly TextBlock[] _stepNames; readonly Grid _pages = new();
    readonly FrameworkElement[] _page;
    readonly Button _back, _next;
    readonly TextBlock _linkStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0) };
    readonly Button _link; readonly SpotifyIdPanel _ids = new() { Margin = new(0, 4, 0, 4) };
    internal SpotifyIdPanel Ids => _ids;
    readonly TextBlock _skinCount = new() { Margin = new(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _pickStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
    public SkinGallery Gallery { get; }
    public int Step { get; private set; }
    /// <summary>The user chose a skin to load; <see cref="SkinLoaded"/> tells how it went.</summary>
    public event Action<string>? SkinChosen;

    static readonly Brush Back = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Fore = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)),
        Dim = new SolidColorBrush(Color.FromRgb(0xA4, 0xA6, 0xAB)), Green = new SolidColorBrush(Color.FromRgb(0x4F, 0xA3, 0xE0)), Panel = new SolidColorBrush(Color.FromRgb(0x25, 0x25, 0x25));

    public SetupWindow(Func<bool> signedIn, Func<Task> signIn)
    {
        _signedIn = signedIn; _signIn = signIn;
        Title = "Set up SMP"; Width = 1000; Height = 760; MinWidth = 720; MinHeight = 520; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Back; Foreground = Fore; FontFamily = new("Segoe UI"); FontSize = 14; UseLayoutRounding = true; AllowDrop = true;

        // the steps, on the left
        string[] names = ["Welcome", "Link Spotify", "Get skins", "Choose a skin"];
        var side = new StackPanel { Width = 200, Background = Panel };
        side.Children.Add(new TextBlock { Text = "SMP", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new(20, 22, 20, 18) });
        _stepNames = names.Select((n, i) => new TextBlock { Text = $"{i + 1}   {n}", Margin = new(20, 6, 20, 6), FontSize = 14 }).ToArray();
        foreach (var t in _stepNames) side.Children.Add(t);

        Gallery = new SkinGallery(null);
        Gallery.Chosen += p => { _pickStatus.Foreground = Fore; _pickStatus.Text = "Loading " + Path.GetFileNameWithoutExtension(p).Replace('_', ' ') + "…"; SkinChosen?.Invoke(p); };
        _link = new Button { Content = "Link Spotify", Style = Customise.ButtonStyle(), Background = Green, Foreground = Brushes.Black, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 16, 0, 0) };
        _link.Click += async (_, _) => await LinkAsync();
        _ids.IdChanged += () => { if (Step == 1) ShowLink(); };
        _page = [Welcome(), Link(), GetSkins(), Choose()];
        foreach (var p in _page) _pages.Children.Add(p);

        _back = new Button { Content = "Back", Style = Customise.ButtonStyle(), Margin = new(0, 0, 8, 0) }; _back.Click += (_, _) => GoTo(Step - 1);
        _next = new Button { Content = "Next", Style = Customise.ButtonStyle(), Background = Green, Foreground = Brushes.Black, FontWeight = FontWeights.SemiBold }; _next.Click += (_, _) => GoTo(Step + 1);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(28, 10, 28, 18) };
        buttons.Children.Add(_back); buttons.Children.Add(_next);

        var main = new DockPanel(); DockPanel.SetDock(buttons, Dock.Bottom); main.Children.Add(buttons); main.Children.Add(_pages);
        var root = new DockPanel { Background = Back }; DockPanel.SetDock(side, Dock.Left); root.Children.Add(side); root.Children.Add(main); Content = root;

        PreviewDragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        PreviewDrop += async (_, e) => { e.Handled = true; if (e.Data.GetData(DataFormats.FileDrop) is string[] files) await AddAsync(files); };
        Closed += (_, _) => Gallery.Stop();
        GoTo(0);
    }

    // ---- the pages ----

    static TextBlock Heading(string text) => new() { Text = text, FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 12) };
    static TextBlock Para(string text, bool dim = false) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10), LineHeight = 21, Foreground = dim ? Dim : Fore };
    static FrameworkElement Page(params UIElement[] parts)
    {
        var s = new StackPanel { Margin = new(36, 30, 36, 10), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var p in parts) s.Children.Add(p);
        return new ScrollViewer { Content = s, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    FrameworkElement Welcome() => Page(
        Heading("Welcome to SMP"),
        Para("SMP controls Spotify from a small player in the look of a classic Windows Media Player skin, with visualisers, your queue and Spotify's whole library. It also plays your own music files."),
        Para("Setting it up takes a minute:"),
        Para("1.  Link your Spotify account (you can skip this)\n2.  Get a few skins\n3.  Choose the one to use"),
        Para("You need the Spotify app on this PC. SMP can start it for you, minimised.", true));

    FrameworkElement Link() => Page(
        Heading("Link Spotify"),
        Para("Linking lets SMP like songs, show and change what plays next, browse your library, search Spotify and play on your other devices."),
        Para("It is optional: play, pause and skip, skins, visualisers and your own music all work without it. Linking needs Spotify Premium and takes about five minutes, once, because Spotify wants everyone to use an app ID of their own. It is free:"),
        _ids,
        Para("Then link. Your browser opens Spotify's sign-in page: click Agree there and come back here. SMP never sees your password.", true),
        _link, Agreements.Line("By linking Spotify you agree to SMP's {terms} and {privacy}.", Dim), _linkStatus,
        Para("You can also do this later: Options > Account.", true));

    static Hyperlink WebLink(string text, string url)
    {
        var h = new Hyperlink(new Run(text)) { NavigateUri = new Uri(url), Foreground = Green, ToolTip = url };
        h.RequestNavigate += (_, e) => { try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch (Exception ex) { Log.Write("open link: " + ex.Message); } e.Handled = true; };
        return h;
    }

    /// <summary>A description, in which [words](address) is a link.</summary>
    static TextBlock Described(string what)
    {
        var t = new TextBlock { Foreground = Dim, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new(0, 0, 0, 6) }; int at = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(what, @"\[([^\]]+)\]\(([^)]+)\)"))
        {
            t.Inlines.Add(new Run(what[at..m.Index])); t.Inlines.Add(WebLink(m.Groups[1].Value, m.Groups[2].Value)); at = m.Index + m.Length;
        }
        t.Inlines.Add(new Run(what[at..])); return t;
    }

    FrameworkElement GetSkins()
    {
        var links = new StackPanel { Margin = new(0, 4, 0, 6) };
        foreach (var (name, url, what) in Sources)
        {
            var h = WebLink(name, url);
            var t = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 2), FontWeight = FontWeights.SemiBold }; t.Inlines.Add(h);
            links.Children.Add(t); links.Children.Add(Described(what));
        }
        var drop = new Border { BorderBrush = Dim, BorderThickness = new(2), CornerRadius = new(8), Padding = new(18), Margin = new(0, 12, 0, 0),
            Child = new TextBlock { Text = "Drop .wmz skins (or .zip files with skins in them) here", HorizontalAlignment = HorizontalAlignment.Center, Foreground = Dim } };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 12, 0, 0) };
        var add = new Button { Content = "Add skins…", Style = Customise.ButtonStyle(), Margin = new(0, 0, 8, 0) };
        add.Click += async (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFileDialog { Title = "Add skins", Multiselect = true, Filter = "Windows Media Player skins|*.wmz;*.wms;*.zip|All files|*.*" };
            if (pick.ShowDialog(this) == true) await AddAsync(pick.FileNames);
        };
        var open = new Button { Content = "Open skins folder", Style = Customise.ButtonStyle() };
        open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(Settings.AppSkins) { UseShellExecute = true }); } catch (Exception ex) { Log.Write("open folder: " + ex.Message); } };
        row.Children.Add(add); row.Children.Add(open);
        return Page(
            Heading("Get skins"),
            Para("Skins are .wmz files made for Windows Media Player. SMP doesn't come with any: download some you like from these sites (they belong to others, not to SMP), then add them here."),
            links, drop, row, _skinCount,
            Para("Skins you add are copied into the Skins folder: " + Settings.AppSkins, true));
    }

    FrameworkElement Choose()
    {
        var top = new StackPanel { Margin = new(36, 26, 36, 0) };
        top.Children.Add(Heading("Choose a skin"));
        top.Children.Add(Para("Click a skin to see it, then \"Use this skin\" (or double-click it). You can change it any time: right-click the skin > Customise."));
        top.Children.Add(_pickStatus);
        var d = new DockPanel(); DockPanel.SetDock(top, Dock.Top); d.Children.Add(top); d.Children.Add(Gallery);
        return d;
    }

    // ---- moving between steps ----

    public void GoTo(int step)
    {
        Step = Math.Clamp(step, 0, _page.Length - 1);
        for (int i = 0; i < _page.Length; i++)
        {
            _page[i].Visibility = i == Step ? Visibility.Visible : Visibility.Collapsed;
            _stepNames[i].FontWeight = i == Step ? FontWeights.SemiBold : FontWeights.Normal;
            _stepNames[i].Foreground = i == Step ? Green : i < Step ? Fore : Dim;
        }
        _back.Visibility = Step > 0 ? Visibility.Visible : Visibility.Hidden;
        _next.Visibility = Step < _page.Length - 1 ? Visibility.Visible : Visibility.Collapsed;
        _next.Content = Step == 0 ? "Start" : Step == 1 && !_signedIn() ? "Skip for now" : "Next";
        if (Step == 1) ShowLink();
        if (Step == 2) CountSkins();
        if (Step == 3) _ = Gallery.ShowNewAsync(null!);
    }

    void ShowLink()
    {
        bool on = _signedIn();
        _link.Content = on ? "Linked ✓" : "Link Spotify"; _link.IsEnabled = !on && Spotify.SpotifyAuth.ClientId != ""; _link.Opacity = _link.IsEnabled || on ? 1 : 0.45;
        if (!on) _linkStatus.Text = "";
        if (on) { _linkStatus.Foreground = Green; _linkStatus.Text = "Your Spotify account is linked."; }
        if (Step == 1) _next.Content = on ? "Next" : "Skip for now";
    }

    /// <summary>Runs the sign-in (the browser opens); says how it went, with "Try again" when it didn't work.</summary>
    int _tries;
    public async Task LinkAsync()
    {
        _link.Content = "Start again"; _linkStatus.Foreground = Dim; _linkStatus.Text = "Waiting for you to sign in in your browser… If Spotify says \"Invalid client\" there, the Client ID above isn't right; if it says \"Invalid redirect URI\", check step 3."; int go = ++_tries;
        try { await _signIn(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Write("setup sign-in: " + ex.Message); }
        if (go != _tries) return; // started again meanwhile
        if (_signedIn()) { ShowLink(); return; }
        _link.IsEnabled = true; _link.Content = "Try again";
        _linkStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x8A, 0x7A));
        _linkStatus.Text = "That didn't link. Check that you signed in and clicked Agree in the browser, then try again (or skip for now).";
    }

    void CountSkins()
    {
        int n = Settings.Current.SkinFolders.Where(Directory.Exists).SelectMany(f => { try { return Directory.EnumerateFiles(f, "*.wmz", SearchOption.AllDirectories).Select(x => Path.GetFileName(x).ToLowerInvariant()).ToList(); } catch { return []; } }).Distinct().Count();
        _skinCount.Foreground = n > 0 ? Green : Dim;
        _skinCount.Text = n == 0 ? "No skins yet." : n == 1 ? "1 skin ready." : $"{n} skins ready.";
    }

    /// <summary>Adds dropped or chosen files and says what became of them.</summary>
    public async Task AddAsync(IEnumerable<string> files)
    {
        var done = await Task.Run(() => Importer.Add(files.ToList()));
        foreach (var d in done) Log.Write($"setup: adding {d.Name}: {d.Note}");
        CountSkins();
        int added = done.Count(d => d.Added && d.Skin);
        if (done.Count > 0) _skinCount.Text += added > 0 ? $"  ({added} just added)" : "  (" + string.Join("; ", done.Take(3).Select(d => $"{d.Name}: {d.Note}")) + ")";
    }

    /// <summary>How loading the chosen skin went. On success setup is done and this window closes.</summary>
    public void SkinLoaded(bool ok, string? why = null)
    {
        if (ok) { Settings.Current.SetupDone = true; Settings.Current.Save(); Log.Write("setup: done"); Close(); return; }
        _pickStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x8A, 0x7A));
        _pickStatus.Text = "That skin didn't load" + (why != null ? ": " + why : "") + ". Try another one.";
    }
}
