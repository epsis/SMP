using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SkinPlayer.Spotify;

namespace SkinPlayer;

/// <summary>Plain test window for step 2: proves every Spotify feature works before skins exist.</summary>
public partial class MainWindow : Window
{
    readonly SpotifyBridge _bridge = new();
    /// <summary>Spotify and your own files (the Library): what skins and the skinless player control.</summary>
    readonly Library.MixedPlayer _player;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly LikeHotkey _hotkey;
    bool? _shownSignedIn;
    byte[]? _shownArt;

    public MainWindow()
    {
        InitializeComponent();
        _player = new Library.MixedPlayer(_bridge, Library.LocalLibrary.Current);
        Content = null; // the controls live on the "Now playing" page of the SMP window (Customise); this window is never shown
        WireSlider(Seek, async () => await _player.SeekAsync(TimeSpan.FromSeconds(Seek.Value)));
        WireSlider(Volume, async () => await _player.SetVolumeAsync((int)Volume.Value));
        Seek.ValueChanged += (_, _) => { if (InUse(Seek)) PosText.Text = Fmt(TimeSpan.FromSeconds(Seek.Value)); };
        Volume.ValueChanged += (_, _) => VolText.Text = (int)Volume.Value + "%";
        Log.Written += l => Dispatcher.BeginInvoke(() => { LogBox.AppendText(l + "\n"); LogBox.ScrollToEnd(); });
        _player.StateChanged += () => Dispatcher.BeginInvoke(Render);
        _player.QueueChanged += () => Dispatcher.BeginInvoke(RenderQueue);
        _tick.Tick += (_, _) => RenderPosition();
        _hotkey = new(_bridge, () => _skin != null ? _skin.MainWindow : _customise);
        Closed += (_, _) => { _hotkey.Dispose(); _player.Dispose(); _bridge.Dispose(); Application.Current.Shutdown(); }; // previews may still be open off screen
    }

    /// <summary>
    /// Connects to Spotify, then: the setup guide the first time; else straight into the given skin (the last one), or the
    /// Skins page when there is none.
    /// </summary>
    public async void Start(string? skin, string what = "")
    {
        OpenBtn.Content = Spotify.SpotifyLauncher.Installed ? "OPEN SPOTIFY" : "GET SPOTIFY FREE";
        SetJumpList(); SingleInstance.Listen(w => Dispatcher.InvokeAsync(() => Do(w)).Task);
        LogBox.Visibility = Visibility.Collapsed; // the skinless player doesn't need the log (Options > Open log folder)
        if (!Settings.Current.SetupDone) OpenSetup(); else if (skin == null) OpenCustomise(what == "options" ? Customise.Tab.Options : Customise.Tab.Skins); else LoadSkin(skin);
        Log.Write("starting");
        ApplyText(); Settings.Current.Changed += ApplyText;
        if (Settings.Current.StartSpotify) _ = Spotify.SpotifyLauncher.StartAsync();
        Library.LocalLibrary.Current.Start(); // your own music: read in the background
        try { await _bridge.StartAsync(); } catch (Exception ex) { Log.Write("start: " + ex.Message); }
        Render(); RenderQueue(); _tick.Start();
        _ = Updates.DailyAsync();
        await Task.Delay(6000); // once everything has settled, prepare the previews for the gallery
        await Skins.SkinLibrary.Current.RefreshAsync();
    }

    void Render()
    {
        var s = _player.State;
        bool signedIn = _bridge.Auth.IsSignedIn;
        TitleText.Text = s.SpotifyFound ? (s.Title == "" ? "—" : s.Title) : "Spotify isn't running";
        ArtistText.Text = s.Artist;
        AlbumText.Text = s.Album;
        AlbumLikeBtn.Visibility = s.AlbumUri != null && s.AlbumLiked != null && s.Album != "" ? Visibility.Visible : Visibility.Collapsed;
        AlbumLikeBtn.Content = s.AlbumLiked == true ? "♥" : "♡";
        AlbumLikeBtn.ToolTip = s.AlbumLiked == true ? "Album liked (saved in your library). Click to remove it" : "Like album (save it to your library)";
        PlayBtn.Content = s.IsPlaying ? "⏸" : "▶";
        ShuffleBtn.Opacity = s.Shuffle == true ? 1 : 0.45;
        RepeatBtn.Content = s.Repeat == RepeatMode.Track ? "🔁1" : "🔁";
        RepeatBtn.ToolTip = s.Repeat switch
        {
            RepeatMode.Track => "Repeat: this song", RepeatMode.Context => "Repeat: all", RepeatMode.Off => "Repeat: off", _ => "Repeat",
        };
        RepeatBtn.Opacity = s.Repeat is RepeatMode.Context or RepeatMode.Track ? 1 : 0.45;
        LikeBtn.Content = signedIn && s.Liked == true ? "♥" : "♡";
        LikeBtn.IsEnabled = signedIn && s.Liked != null;
        LikeBtn.ToolTip = signedIn ? "Like" : "Sign in to like songs";
        Volume.IsEnabled = signedIn;
        Volume.Opacity = signedIn ? 1 : 0.45;
        if (s.Volume is int v && !InUse(Volume)) Volume.Value = v;
        SignInBtn.Content = signedIn ? "Sign out" : "Sign in to Spotify";
        StatusText.Text = signedIn && _bridge.Auth.NeedsNewSignIn ? "Sign out and in again to browse Spotify (it needs two more permissions)" : signedIn ? "Signed in · like, volume and queue available" + (_bridge.State.Device is { Length: > 0 } dev ? " · playing on " + dev : "") : "Not signed in · basic controls only";
        if (!ReferenceEquals(s.AlbumArt, _shownArt)) { _shownArt = s.AlbumArt; Art.Source = ToImage(s.AlbumArt); }
        if (_shownSignedIn != signedIn) { _shownSignedIn = signedIn; RenderQueue(); }
        RenderPosition();
    }

    void RenderQueue()
    {
        ClearQueueBtn.Visibility = _bridge.Held.Items.Count > 0 || ClearQueueBtn.Content is "Undo" ? Visibility.Visible : Visibility.Collapsed;
        QueueList.ItemsSource = !_bridge.Auth.IsSignedIn && !_player.LocalActive ? ["Sign in to see up next"] : _player.Queue.Select((q, i) => $"{i + 1}. {q.Title} — {q.Artist}{(q.Held ? " (queued in SMP)" : q.Queued ? " (queued in Spotify)" : "")}").ToList();
    }

    void RenderPosition()
    {
        var s = _player.State;
        DurText.Text = Fmt(s.Duration);
        if (InUse(Seek)) return; // the user is holding the bar: leave it and its time alone
        var pos = s.LivePosition;
        PosText.Text = Fmt(pos);
        Seek.Maximum = Math.Max(1, s.Duration.TotalSeconds); Seek.Value = pos.TotalSeconds;
    }

    static string Fmt(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    static BitmapImage? ToImage(byte[]? b)
    {
        if (b == null || b.Length == 0) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.StreamSource = new MemoryStream(b); img.EndInit(); img.Freeze();
            return img;
        }
        catch { return null; }
    }

    async void Play_Click(object s, RoutedEventArgs e) { if (_player.LocalActive) { if (_player.State.IsPlaying) await _player.PauseAsync(); else await _player.PlayAsync(); } else await _bridge.PlayPauseAsync(); }
    async void Next_Click(object s, RoutedEventArgs e) => await _player.NextAsync();
    async void Prev_Click(object s, RoutedEventArgs e) => await _player.PreviousAsync();
    async void Shuffle_Click(object s, RoutedEventArgs e) => await _bridge.SetShuffleAsync(_bridge.State.Shuffle != true);
    async void Repeat_Click(object s, RoutedEventArgs e) => await _bridge.CycleRepeatAsync();
    async void Like_Click(object s, RoutedEventArgs e) => await _player.ToggleLikeAsync();
    async void AlbumLike_Click(object s, RoutedEventArgs e) => await _player.SetAlbumLikedAsync(_bridge.State.AlbumLiked != true);
    /// <summary>Spotify's design rules name the two labels: its app is here, or it has to be got first.</summary>
    void Open_Click(object s, RoutedEventArgs e)
    {
        if (Spotify.SpotifyLauncher.Installed) SpotifyBridge.OpenSpotifyApp();
        else try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.spotify.com/download/windows/") { UseShellExecute = true }); } catch (Exception ex) { Log.Write("get spotify: " + ex.Message); }
    }
    Skins.SkinSession? _skin;

    void OpenOptions() => OpenCustomise(Customise.Tab.Options);
    void ClearQueue_Click(object s, RoutedEventArgs e)
    {
        if (ClearQueueBtn.Content is "Undo") { _bridge.Held.UndoClear(); ClearQueueBtn.Content = "Remove all queued"; return; }
        if (_bridge.Held.Clear() == 0) return;
        ClearQueueBtn.Content = "Undo"; // for a few seconds
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) }; t.Tick += (_, _) => { t.Stop(); ClearQueueBtn.Content = "Remove all queued"; }; t.Start();
    }
    void ApplyText() => Dispatcher.BeginInvoke(() => Root.LayoutTransform = new System.Windows.Media.ScaleTransform(Settings.Current.TextScale, Settings.Current.TextScale));
    void PickSkin() => OpenCustomise(Customise.Tab.Skins);
    void PickVisual() => OpenCustomise(Customise.Tab.Visualisers);

    Customise? _customise;
    /// <summary>The one SMP window, brought forward on the page asked for.</summary>
    internal Customise OpenCustomise(Customise.Tab tab)
    {
        if (_customise != null) { _customise.Bring(tab); return _customise; }
        var c = _customise = new Customise(_skin?.Package.FilePath ?? Settings.Current.LastSkin, () => _skin?.CurrentVisual?.Id ?? Settings.Current.LastVisual, tab, _bridge, () => _skin, OpenSkinless, OpenSetup);
        c.PlaceAsBefore(); c.EscapeCloses = () => _skin != null;
        c.SkinChosen += path => { LoadSkin(path); if (_skin != null) c.Close(); };
        c.VisualChosen += id => { if (_skin != null) _skin.SetVisual(id); else { Settings.Current.LastVisual = id; Settings.Current.Save(); } };
        c.Closed += (_, _) => { _customise = null; QuitIfNothingOpen(); }; // with no skin open, this window is the program
        c.Show(); c.Activate(); return c;
    }

    // ---- the skinless player: the plain controls, in a small window of their own (Options > Open the skinless player) ----
    Window? _skinless;
    void OpenSkinless()
    {
        if (_skinless != null) { _skinless.Activate(); return; }
        var w = _skinless = new Window { Title = "Skinless player", Width = 470, Height = 620, MinWidth = 380, MinHeight = 360, Background = Background, Foreground = Foreground, FontFamily = FontFamily,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Topmost = Settings.Current.AlwaysOnTop, Content = Root };
        w.Closed += (_, _) => { w.Content = null; _skinless = null; QuitIfNothingOpen(); }; // the controls come back here, for the next time
        w.Show(); w.Activate();
    }

    Window? _sound;
    void Sound_Click(object sender, RoutedEventArgs e)
    {
        if (_sound != null) { _sound.Activate(); return; }
        var w = _sound = new Window { Title = "Equaliser and sound effects", Width = 490, Height = 660, MinWidth = 380, MinHeight = 300, Background = Background, Foreground = Foreground, FontFamily = FontFamily, FontSize = 13, Owner = _skinless, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new SoundPanel(() => _skin) { Margin = new Thickness(16) } } };
        w.Closed += (_, _) => _sound = null; w.Show();
    }

    // ---- first-time setup ----
    SetupWindow? _setup;
    void OpenSetup()
    {
        if (_setup != null) { _setup.Activate(); return; }
        var s = _setup = new SetupWindow(() => _bridge.Auth.IsSignedIn, () => _bridge.SignInAsync());
        s.SkinChosen += path => LoadSkin(path);
        s.Closed += (_, _) => { _setup = null; QuitIfNothingOpen(); };
        s.Show(); s.Activate();
    }

    /// <summary>Closing the last window of SMP ends the program.</summary>
    void QuitIfNothingOpen() { if (_skin == null && _customise == null && _skinless == null && _setup == null) Quit(); }

    bool _quitting;
    /// <summary>Ends SMP (and closes Spotify, if Options say so).</summary>
    void Quit()
    {
        if (_quitting) return; _quitting = true;
        // whatever may hold up the closing, the program doesn't stay behind unseen
        new Thread(() => { Thread.Sleep(6000); Log.Write("exit took too long: ended"); System.Diagnostics.Process.GetCurrentProcess().Kill(); }) { IsBackground = true }.Start();
        if (_skin is { } s) { _skin = null; s.End(false); }
        if (Settings.Current.CloseSpotifyOnExit) Spotify.SpotifyLauncher.Close();
        Log.Write("exit");
        Application.Current.Shutdown();
    }

    // ---- the taskbar button's right-click list, and starting SMP while it runs: a way in that doesn't need the skin ----

    /// <summary>The right-click list of the taskbar button. Each item starts SMP again, which tells the running one.</summary>
    internal static int SetJumpList()
    {
        int refused = 0;
        try
        {
            var exe = Environment.ProcessPath!; var list = new System.Windows.Shell.JumpList { ShowRecentCategory = false, ShowFrequentCategory = false };
            void Add(string title, string what, string tip) => list.JumpItems.Add(new System.Windows.Shell.JumpTask { Title = title, Description = tip, ApplicationPath = exe, Arguments = "--do " + what, IconResourcePath = exe, WorkingDirectory = Path.GetDirectoryName(exe) });
            Add("Options…", "options", "SMP's options, whatever the skin shows");
            Add("Choose a skin…", "skins", "Skins and visualisers");
            Add("Bring the skin back on screen", "back", "When the skin can't be seen");
            list.JumpItemsRejected += (_, e) => { refused += e.RejectedItems.Count; Log.Write("taskbar list: refused " + string.Join(", ", e.RejectionReasons)); };
            System.Windows.Shell.JumpList.SetJumpList(Application.Current, list); list.Apply();
        }
        catch (Exception ex) { Log.Write("taskbar list: " + ex.Message); return -1; }
        return refused;
    }

    /// <summary>What a second start asks for: options, skins, back, show, or open|file. False when this one is closing.</summary>
    internal bool Do(string what)
    {
        if (_quitting) return false;
        Log.Write("asked: " + what);
        if (what == "options") OpenOptions();
        else if (what == "skins") OpenCustomise(Customise.Tab.Skins);
        else if (what == "back") _ = BringBackAsync();
        else if (what.StartsWith("open|")) LoadSkin(what[5..]);
        else if (_skin is { } s) { s.BringForward(); _ = HelpIfUnseenAsync(s); }
        else if (_customise == null && _setup == null && _skinless == null) OpenCustomise(Customise.Tab.Skins);
        else (_setup ?? _skinless ?? (Window)_customise!).Activate();
        return true;
    }

    string? _freshStart; // the skin that was started afresh because nothing of it could be seen
    /// <summary>When nothing of the skin can be seen, also after a second look, the SMP window says so and offers to help.</summary>
    internal async Task HelpIfUnseenAsync(Skins.SkinSession s)
    {
        if (_skin != s || await s.LookAsync() is null or Skins.SkinSession.Seen.Yes) return;
        await Task.Delay(2500); // it may be fading in, or changing windows
        if (_skin != s || await s.LookAsync() is not { } seen || seen == Skins.SkinSession.Seen.Yes || _quitting) return;
        Log.Write($"skin {s.Package.Name}: can't be seen ({seen})"); bool tried = _freshStart == s.Package.FilePath;
        OpenCustomise(Customise.Tab.Skins).ShowHelp($"“{s.Package.Name}” is open but can't be seen. " + (tried ? "Starting it afresh didn't help, so please choose another skin below." : "Bring it back, or choose another skin below.")
            + " You can always get here by right-clicking SMP on the taskbar, or by holding Shift while it starts.", tried ? null : "Bring it back", () => _ = BringBackAsync());
    }

    /// <summary>Moves the skin back onto the screen; when there is nothing to see in it, starts it afresh without what it had saved.</summary>
    internal async Task BringBackAsync()
    {
        if (_skin is not { } s) { OpenCustomise(Customise.Tab.Skins); return; }
        s.BringForward(); s.MoveOnScreen(); await Task.Delay(400); if (_skin != s) return;
        var seen = await s.LookAsync(); Log.Write($"skin {s.Package.Name}: brought back, {seen}");
        if (seen == Skins.SkinSession.Seen.Nothing) { _freshStart = s.Package.FilePath; s.ForgetSaved(); LoadSkin(s.Package.FilePath); }
        _customise?.HideHelp(); if (_skin != null) _customise?.Close();
    }

    public void LoadSkin(string path)
    {
        if (path != _freshStart) _freshStart = null;
        try
        {
            _skin?.SaveNow(); // the new one reads them; it may be the same skin
            var next = new Skins.SkinSession(new Skins.SkinPackage(path), _player);
            var old = _skin;
            _skin = next;
            old?.End(false);
            next.LoadSkinRequested += PickSkin; next.VisualsRequested += PickVisual; next.CustomiseRequested += () => OpenCustomise(Customise.Tab.Skins); next.OptionsRequested += OpenOptions;
            next.ExitRequested += Quit;
            bool shown = false;
            // closing the skin closes SMP; a skin that never got on the screen shows the Skins page instead
            next.Ended += _ => { if (_skin != next) return; _skin = null; if (shown) Quit(); else Failed(next.Package.Name, "it closed before it showed"); };
            next.Start();
            Log.Write("skin loaded: " + next.Package.Name);
            _ = WatchAsync(next, () => shown = true);
        }
        catch (Exception ex)
        {
            Log.Write("skin failed: " + ex);
            Failed(Path.GetFileNameWithoutExtension(path), ex.Message);
        }
    }

    /// <summary>Waits for the skin to be on the screen: then it is the one to come back next time, and setup is done.</summary>
    async Task WatchAsync(Skins.SkinSession s, Action shown)
    {
        for (int i = 0; i < 150 && _skin == s; i++)
        {
            if (s.Windows.Any(w => w.EngineReady && w.IsPlaced))
            {
                shown();
                if (Settings.Current.LastSkin != s.Package.FilePath) { Settings.Current.LastSkin = s.Package.FilePath; Settings.Current.Save(); }
                _setup?.SkinLoaded(true);
                await Task.Delay(3000); await HelpIfUnseenAsync(s);
                return;
            }
            await Task.Delay(100);
        }
        if (_skin == s) { Log.Write("skin slow: " + s.Package.Name); _setup?.SkinLoaded(true); await HelpIfUnseenAsync(s); } // still loading after 15 s, or it has no window to show
    }

    void Failed(string name, string why)
    {
        if (_setup != null) { _setup.SkinLoaded(false, why); return; }
        if (_skin == null) OpenCustomise(Customise.Tab.Skins);
        MessageBox.Show($"{name} couldn't be loaded: {why}", "Couldn't load this skin");
    }


    static Thumb? ThumbOf(Slider slider) => (slider.Template?.FindName("PART_Track", slider) as Track)?.Thumb;

    /// <summary>True while the user is holding the slider, when nothing else may move it.</summary>
    static bool InUse(Slider slider) => slider.IsMouseCaptureWithin || ThumbOf(slider)?.IsDragging == true;

    /// <summary>
    /// Calls <paramref name="commit"/> once, on release, after the user clicked the bar or dragged the thumb.
    /// With IsMoveToPointEnabled a bar click moves the thumb but doesn't grab it, so the press is handed on to the
    /// thumb: click, hold and drag then all work as one gesture. The slider marks that press handled, hence handledEventsToo.
    /// </summary>
    static void WireSlider(Slider slider, Action commit)
    {
        bool barClicked = false;
        slider.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (!e.Handled || ThumbOf(slider) is not { } thumb) return;
            barClicked = true;
            slider.UpdateLayout(); // put the thumb under the mouse before it takes over
            thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left) { RoutedEvent = MouseLeftButtonDownEvent });
            if (!thumb.IsDragging && barClicked) { barClicked = false; commit(); }
        }), true);
        slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
        {
            bool changed = barClicked || e.HorizontalChange != 0;
            barClicked = false;
            if (changed && !e.Canceled) commit();
        }), true);
    }

    async void SignIn_Click(object s, RoutedEventArgs e)
    {
        if (_bridge.Auth.IsSignedIn) { _bridge.Auth.SignOut(); Render(); return; }
        SignInBtn.IsEnabled = false;
        try { await _bridge.SignInAsync(); Log.Write("signed in"); }
        catch (Exception ex) { Log.Write("sign-in failed: " + ex.Message); }
        finally { SignInBtn.IsEnabled = true; Render(); }
    }
}
