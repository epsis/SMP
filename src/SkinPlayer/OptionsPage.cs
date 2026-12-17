using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SkinPlayer;

/// <summary>
/// The Options page of the SMP window: every setting that isn't about choosing skins or visualisers. Changes apply at
/// once and are saved.
/// </summary>
public sealed class OptionsPage : ScrollViewer
{
    readonly Spotify.SpotifyBridge? _bridge;
    readonly Func<Skins.SkinSession?> _skin;
    readonly StackPanel _page = new() { Margin = new Thickness(18, 10, 18, 18) };
    static readonly Brush Fg = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)), Dim = new SolidColorBrush(Color.FromRgb(0xA4, 0xA6, 0xAB));
    TextBlock? _account; Button? _signIn; ComboBox? _ownText; int _builtFor = -1;
    readonly Action? _skinless, _setup;

    public OptionsPage(Spotify.SpotifyBridge? bridge, Func<Skins.SkinSession?> skin, Action? skinless = null, Action? setup = null)
    {
        _bridge = bridge; _skin = skin; _skinless = skinless; _setup = setup;
        Foreground = Fg; FontFamily = new FontFamily("Segoe UI"); FontSize = 13; VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _page.MaxWidth = 560; _page.HorizontalAlignment = HorizontalAlignment.Left; Content = _page;
        Rebuild();
        IsVisibleChanged += (_, _) => { if (IsVisible) Rebuild(); }; // the skin may have changed, or the sign-in finished in the browser
        Loaded += (_, _) => { Settings.Current.Changed += ApplyText; ApplyText(); };
        Unloaded += (_, _) => Settings.Current.Changed -= ApplyText;
    }

    /// <summary>Built again when shown for another skin (the per-skin text size), else only the account line is refreshed.</summary>
    void Rebuild()
    {
        int now = _skin()?.GetHashCode() ?? 0;
        if (now != _builtFor) { _builtFor = now; _page.Children.Clear(); Build(); }
        ShowAccount(); ShowRequests(); ShowHidden();
    }

    StackPanel? _hidden;
    /// <summary>Skins taken out of the library, each with a button to bring it back.</summary>
    internal void ShowHidden()
    {
        if (_hidden is not { } p) return; p.Children.Clear(); var all = Skins.HiddenSkins.All;
        if (all.Count == 0) p.Children.Add(new TextBlock { Text = "None. Skins you remove from the library are listed here, so you can bring them back.", Foreground = Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        foreach (var (hash, name) in all.OrderBy(x => x.Value, StringComparer.CurrentCultureIgnoreCase).ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var back = new Button { Content = "Bring back", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) }; DockPanel.SetDock(back, Dock.Right);
            System.Windows.Automation.AutomationProperties.SetName(back, "Bring back " + name);
            back.Click += (_, _) => { Skins.HiddenSkins.Show(hash); ShowHidden(); };
            row.Children.Add(back); row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }); p.Children.Add(row);
        }
    }

    void ApplyText() => Dispatcher.BeginInvoke(() => _page.LayoutTransform = new ScaleTransform(Settings.Current.TextScale, Settings.Current.TextScale));
    /// <summary>For tests: what the account line says.</summary>
    public string AccountText => _account?.Text ?? "";

    static Settings My => Settings.Current;

    void Heading(string text) => _page.Children.Add(new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
    void Note(string text) => _page.Children.Add(new TextBlock { Text = text, Foreground = Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(22, 0, 0, 4) });
    CheckBox Check(string text, bool on, Action<bool> set, string? tip = null)
    {
        var c = new CheckBox { Content = text, IsChecked = on, Foreground = Fg, Margin = new Thickness(0, 3, 0, 3), ToolTip = tip };
        c.Click += (_, _) => { set(c.IsChecked == true); My.Save(); };
        _page.Children.Add(c); return c;
    }
    RadioButton Radio(string group, string text, bool on, Action set)
    {
        var r = new RadioButton { GroupName = group, Content = text, IsChecked = on, Foreground = Fg, Margin = new Thickness(0, 3, 0, 3) };
        r.Checked += (_, _) => set(); _page.Children.Add(r); return r;
    }
    ComboBox Choice(string label, IEnumerable<(string Text, object Value)> items, object current, Action<object> set)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        row.Children.Add(new TextBlock { Text = label, Width = 170, VerticalAlignment = VerticalAlignment.Center });
        var box = new ComboBox { MinWidth = 170 };
        foreach (var (t, v) in items) { box.Items.Add(new ComboBoxItem { Content = t, Tag = v }); if (Equals(v, current)) box.SelectedIndex = box.Items.Count - 1; }
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: var v }) set(v!); };
        row.Children.Add(box); _page.Children.Add(row); return box;
    }
    Button Action(string text, Action click, Panel? into = null)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 3, 8, 3), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += (_, _) => click(); (into ?? _page).Children.Add(b); return b;
    }

    void Build()
    {
        Heading("Account");
        _account = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) }; _page.Children.Add(_account);
        _signIn = Action("Sign in", async () =>
        {
            if (_bridge == null) return;
            if (_bridge.Auth.IsSignedIn) { _bridge.Auth.SignOut(); ShowAccount(); return; }
            _signIn!.IsEnabled = false;
            try { await _bridge.SignInAsync(); } catch (Exception ex) { Log.Write("sign-in failed: " + ex.Message); }
            finally { ShowAccount(); }
        });
        var ids = new SpotifyIdPanel { Margin = new Thickness(0, 6, 0, 4) }; ids.IdChanged += ShowAccount;
        _page.Children.Add(new Expander { Header = new TextBlock { Text = "Your Spotify app ID", Foreground = Fg }, Content = ids, IsExpanded = Spotify.SpotifyAuth.ClientId == "", Foreground = Fg, Margin = new Thickness(0, 4, 0, 4) });
        ShowAccount();

        Heading("Skinless player");
        Action("Open the skinless player", () => _skinless?.Invoke()).IsEnabled = _skinless != null;
        Note("Plain controls without a skin: play, seek, volume, shuffle, repeat, like, sign-in and Up next.");

        Heading("Playback");
        Check("Start Spotify (minimised) with SMP", My.StartSpotify, v => My.StartSpotify = v, "When SMP starts and Spotify isn't running, open it minimised");
        Check("Also close Spotify when SMP exits", My.CloseSpotifyOnExit, v => My.CloseSpotifyOnExit = v, "Closing a skin or choosing Exit closes the Spotify app on this PC too");
        _page.Children.Add(new TextBlock { Text = "Songs queued from SMP go to:", Margin = new Thickness(0, 6, 0, 0) });
        Radio("queue", "SMP's queue: drag to reorder, × to remove", !My.SpotifyQueue, () => SetQueue(false));
        Radio("queue", "Spotify's own queue (classic: no reordering or removing)", My.SpotifyQueue, () => SetQueue(true));
        Note("Switching to Spotify's queue moves the songs waiting in SMP's queue there, in order.");

        Heading("Playlist window");
        Check("Show the Browse tab (Spotify)", My.ShowBrowseTab, v => My.ShowBrowseTab = v);
        Check("Show the Local tab (your own music)", My.ShowLocalTab, v => My.ShowLocalTab = v);
        Note("\"Up next\" is always there. Browse stays in the right-click menu as well.");

        Heading("Equaliser and sound effects");
        _page.Children.Add(new SoundPanel(_skin));

        Heading("Likes");
        Check("Heart next to the song title on hover", My.TitleHeart, v => My.TitleHeart = v);
        Check("Ctrl+Alt+L likes the song, in every program" + (LikeHotkey.Taken ? " (taken by another program)" : ""), My.LikeHotkey, v => My.LikeHotkey = v);

        Heading("Appearance");
        var sizes = Settings.TextSizes.Select(t => (t.Name, (object)t.Scale)).ToList();
        Choice("Text size", sizes, My.TextScale, v => { My.TextScale = (double)v; My.Save(); });
        if (_skin() is { } s)
            _ownText = Choice("Text size of " + s.Package.Name, [("Same as the rest", (object)0.0), .. sizes], s.OwnTextScale ?? 0.0, v => _skin()?.SetOwnTextScale((double)v == 0 ? null : (double)v));
        Check("Skins always on top", _skin()?.Topmost ?? My.AlwaysOnTop, v => { My.AlwaysOnTop = v; _skin()?.SetTopmost(v); });
        Check("Lock a skin's windows together", _skin()?.LockWindows ?? My.LockWindows, v => { My.LockWindows = v; _skin()?.SetLockWindows(v); }, "Moving any of a skin's windows moves them all together");

        Heading("Visualisers");
        Choice("Change by itself", [("Never", (object)0), ("Every 30 seconds", 30), ("Every minute", 60), ("Every 2 minutes", 120), ("Every 5 minutes", 300), ("Every 10 minutes", 600)], My.VisualSeconds,
            v => { My.VisualSeconds = (int)v; My.Save(); Visuals.VisualLibrary.Tell(); });
        Check("Only among favourites (when there are any)", My.CycleFavouritesOnly, v => { My.CycleFavouritesOnly = v; Visuals.VisualLibrary.Tell(); });
        if (_skin() is { } sk) Check("Show album art instead of a visualiser in " + sk.Package.Name, sk.ShowArt, v => { if (_skin() is { } k && k.ShowArt != v) k.ToggleArt(); });

        Heading("Local (your own music)");
        _libraryRows = new StackPanel(); _page.Children.Add(_libraryRows); ShowLibrary();
        Library.LocalLibrary.Current.ProgressChanged += () => Dispatcher.BeginInvoke(ShowLibraryStatus);
        Library.LocalLibrary.Current.Changed += () => Dispatcher.BeginInvoke(ShowLibraryStatus);
        Heading("Folders");
        Folder("Skins", Settings.AppSkins); Folder("Visualisers", Settings.AppVisualisers);
        Note("Skins and visualisers you add go here. Other folders (Folders ▾ in Customise) are shown as well, and left as they are.");

        Heading("Hidden skins");
        _hidden = new StackPanel { Tag = "hidden" }; _page.Children.Add(_hidden); ShowHidden();

        Heading("Setup");
        Action("Run setup again", () => _setup?.Invoke()).IsEnabled = _setup != null;
        Note("Linking Spotify, where to find skins, and choosing a skin, step by step.");

        Heading("About");
        var name = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 6) }; _page.Children.Add(name);
        using (var ico = typeof(OptionsPage).Assembly.GetManifestResourceStream("smp.ico"))
            if (ico != null) name.Children.Add(new Image { Width = 56, Height = 56, Margin = new Thickness(0, 0, 12, 0), Source = System.Windows.Media.Imaging.BitmapDecoder.Create(ico, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.First(f => f.PixelWidth == 128) });
        name.Children.Add(new TextBlock { Text = "SMP " + Updates.Mine.ToString(3) + "\nA skinnable player for Spotify and your own music", VerticalAlignment = VerticalAlignment.Center });
        var up = new WrapPanel(); _page.Children.Add(up); var found = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        Button? look = null; look = Action("Check for updates", async () => { look!.IsEnabled = false; found.Text = "Looking…"; var (text, page) = await Updates.AskAsync(); found.Inlines.Clear(); found.Inlines.Add(text + " "); if (page != null) found.Inlines.Add(Updates.Link("See what's new and download it", page)); look.IsEnabled = true; }, up);
        up.Children.Add(found);
        Check("Look for a new version once a day", My.CheckUpdates, v => My.CheckUpdates = v);
        Note("Asks GitHub for the number of the newest version. It sends no details about you or your music (GitHub sees your internet address, as any website does), and nothing is downloaded or installed by itself.");
        var about = Agreements.Line("Copyright © 2026 epsis. Free software under the {licence}. See also the {privacy} and {terms}.", Fg); _page.Children.Add(about);
        Note("Song details and artwork from Spotify");
        Note("SMP isn't affiliated with or endorsed by Spotify or Microsoft.");

        Heading("Advanced");
        var row = new WrapPanel(); _page.Children.Add(row);
        Action("Open log folder", () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Log.Folder) { UseShellExecute = true }), row);
        Button? clear = null;
        clear = Action("Clear picture caches", () => { int n = ClearCaches(); clear!.Content = $"Cleared ({n} files)"; clear.IsEnabled = false; }, row);
        Action("Refresh count", ShowRequests, row);
        Note("Skin and visualiser previews and album pictures are made again when needed.");
        _requests = new StackPanel { Margin = new Thickness(0, 8, 0, 0) }; _page.Children.Add(_requests); ShowRequests();
    }

    StackPanel? _requests;
    /// <summary>For tests: waits to show without being connected to Spotify.</summary>
    internal IReadOnlyList<(string Kind, DateTimeOffset Until)>? TestWaits;
    /// <summary>How many requests went to Spotify, by type, and any wait it has asked for.</summary>
    internal void ShowRequests()
    {
        if (_requests is not { } p) return; p.Children.Clear();
        var totals = Spotify.WebUsage.Totals(); var waits = TestWaits ?? _bridge?.Waits ?? [];
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var w in new[] { 230, 90, 90 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        void Line(string a, string b, string c, Brush color, bool bold = false)
        {
            int at = grid.RowDefinitions.Count; grid.RowDefinitions.Add(new RowDefinition()); int col = 0;
            foreach (var t in new[] { a, b, c })
            {
                var x = new TextBlock { Text = t, Foreground = color, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 1, 0, 1), HorizontalAlignment = col == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right };
                Grid.SetRow(x, at); Grid.SetColumn(x, col++); grid.Children.Add(x);
            }
        }
        Line("Requests to Spotify", "Last hour", "Today", Fg, true);
        foreach (var (kind, hour, today) in totals) Line(kind, hour.ToString("N0"), today.ToString("N0"), Dim);
        Line("Total", totals.Sum(t => t.Hour).ToString("N0"), totals.Sum(t => t.Today).ToString("N0"), Fg);
        p.Children.Add(grid);
        foreach (var (kind, until) in waits)
            p.Children.Add(new TextBlock { Text = $"Spotify has asked SMP to wait until {Spotify.WebUsage.Clock(until)}: {(kind == Spotify.WebUsage.Everything ? "all requests" : kind)}.", Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x6A)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        if (waits.Count == 0) p.Children.Add(new TextBlock { Text = "Spotify isn't asking SMP to wait.", Foreground = Dim, Margin = new Thickness(0, 4, 0, 0) });
        p.Children.Add(new TextBlock { Text = "Spotify limits requests but doesn't publish how many are allowed. Counted on this PC, from this version on.", Foreground = Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
    }

    StackPanel? _libraryRows; TextBlock? _libraryStatus;
    /// <summary>The music folders: SMP looks through them (and everything inside) for songs, and only reads them.</summary>
    void ShowLibrary()
    {
        var p = _libraryRows!; p.Children.Clear();
        var folders = Settings.Current.MusicFolders;
        if (folders.Count == 0) p.Children.Add(new TextBlock { Text = "No music folders: add one to see your own music in the Local tab.", Foreground = Fg, Opacity = 0.75, Margin = new Thickness(0, 2, 0, 4) });
        foreach (var f in folders.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var remove = new Button { Content = "Remove", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Stop showing this folder's songs (the files stay where they are)" }; DockPanel.SetDock(remove, Dock.Right);
            remove.Click += (_, _) => { Settings.Current.MusicFolders.Remove(f); Settings.Current.Save(); Library.LocalLibrary.Current.Rescan(); ShowLibrary(); };
            row.Children.Add(remove);
            row.Children.Add(new TextBox { Text = f, IsReadOnly = true, Background = Brushes.Transparent, Foreground = Fg, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center });
            p.Children.Add(row);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var add = new Button { Content = "Add a folder…", Padding = new Thickness(10, 2, 10, 2) };
        add.Click += (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder with your music", Multiselect = true };
            if (pick.ShowDialog() != true) return;
            foreach (var f in pick.FolderNames) if (!Settings.Current.MusicFolders.Contains(f, StringComparer.OrdinalIgnoreCase)) Settings.Current.MusicFolders.Add(f);
            Settings.Current.Save(); Library.LocalLibrary.Current.Rescan(); ShowLibrary();
        };
        var again = new Button { Content = "Look through them again", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0), ToolTip = "New and changed songs are found by themselves; this reads every folder again" };
        again.Click += (_, _) => Library.LocalLibrary.Current.Rescan();
        buttons.Children.Add(add); buttons.Children.Add(again); p.Children.Add(buttons);
        _libraryStatus = new TextBlock { Foreground = Fg, Opacity = 0.75, Margin = new Thickness(24, 4, 0, 2), TextWrapping = TextWrapping.Wrap }; p.Children.Add(_libraryStatus);
        ShowLibraryStatus();
    }
    void ShowLibraryStatus()
    {
        if (_libraryStatus == null) return; var l = Library.LocalLibrary.Current;
        _libraryStatus.Text = l.Progress != "" ? l.Progress : (l.Count == 1 ? "1 song" : $"{l.Count} songs") + " · plays in SMP (mp3, flac, m4a, wma, wav, ogg); the files are only read, never changed";
    }

    void Folder(string what, string path)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        var open = new Button { Content = "Open", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) }; DockPanel.SetDock(open, Dock.Right);
        open.Click += (_, _) => { try { Directory.CreateDirectory(path); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { Log.Write("open folder: " + ex.Message); } };
        row.Children.Add(open);
        row.Children.Add(new TextBlock { Text = what + ":", Width = 90, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBox { Text = path, IsReadOnly = true, Background = Brushes.Transparent, Foreground = Fg, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center });
        _page.Children.Add(row);
    }

    async void SetQueue(bool spotify)
    {
        if (My.SpotifyQueue == spotify) return;
        if (_bridge != null) await _bridge.SetSpotifyQueueAsync(spotify); else { My.SpotifyQueue = spotify; My.Save(); }
    }

    void ShowAccount()
    {
        if (_account == null || _signIn == null) return;
        bool signedIn = _bridge?.Auth.IsSignedIn == true;
        _account.Text = _bridge == null ? "Not connected (test)" : !signedIn ? "Not signed in: play, pause and skip work; liking, the queue and Browse need signing in."
            : _bridge.Auth.NeedsNewSignIn ? "Signed in, but Browse needs two more permissions: sign out and in again." : "Signed in to Spotify." + (_bridge.State.Device is { Length: > 0 } d ? " Playing on " + d + "." : "");
        if (!signedIn && _bridge != null && Spotify.SpotifyAuth.ClientId == "") _account.Text = "Not linked: play, pause and skip work. Liking, volume, the queue and Browse need Spotify linked, with your own free Spotify app ID (below).";
        _signIn.IsEnabled = signedIn || Spotify.SpotifyAuth.ClientId != "";
        _signIn.Content = signedIn ? "Sign out" : "Sign in to Spotify";
    }

    /// <summary>Deletes the made previews (they are made again when needed) and forgets the album pictures kept in memory.</summary>
    static int ClearCaches()
    {
        int n = 0;
        foreach (var dir in new[] { "thumbs", "visualiser-thumbs" }.Select(d => Path.Combine(Log.Folder, d)).Where(Directory.Exists))
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) { try { File.Delete(f); n++; } catch { } }
        Spotify.Covers.Clear();
        Log.Write($"options: cleared {n} cached pictures");
        return n;
    }
}
