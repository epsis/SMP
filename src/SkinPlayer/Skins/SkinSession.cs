using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using SkinPlayer.Spotify;

namespace SkinPlayer.Skins;

/// <summary>
/// One loaded skin: its windows (a skin can have several views), saved preferences, and the link between
/// the skin engine (JavaScript, one instance per view) and the player. Use from the UI thread only.
/// </summary>
public sealed class SkinSession
{
    static Task<CoreWebView2Environment>? _environment, _previewEnvironment;
    internal Task<CoreWebView2Environment> EnvironmentAsync() => Quiet ? _previewEnvironment ??= ForPreviewsAsync() : _environment ??= CreateAsync("webview");

    /// <summary>Previews get browser processes of their own, which make way for the skin in use.</summary>
    static async Task<CoreWebView2Environment> ForPreviewsAsync()
    {
        var env = await CreateAsync("webview-previews");
        env.ProcessInfosChanged += (_, _) =>
        {
            foreach (var p in env.GetProcessInfos()) try { using var x = System.Diagnostics.Process.GetProcessById(p.ProcessId); x.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal; } catch { }
        };
        return env;
    }

    static Task<CoreWebView2Environment> CreateAsync(string folder) => CoreWebView2Environment.CreateAsync(null,
        Path.Combine(Log.Folder, folder),
        // Without the resolver rule Windows spends two seconds looking for "skin.local" on the local network
        new CoreWebView2EnvironmentOptions("--host-resolver-rules=\"MAP * 127.0.0.1\" --autoplay-policy=no-user-gesture-required --disable-background-timer-throttling --disable-renderer-backgrounding --disable-features=CalculateNativeWinOcclusion"));

    readonly Dictionary<string, SkinWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer _savePrefs, _volumeTimer, _seekTimer;
    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    readonly string _prefsFile;
    readonly JsonObject _prefs;
    byte[]? _sentArt;
    string? _artUrl;
    bool _stopped, _ended, _minimizing;
    sealed class Mute { public int Before = 50; public bool On; public DateTime Settles; }
    static readonly Mute SharedMute = new(); // shared, so changing skin while muted still un-mutes to the right volume
    readonly Mute _ownMute = new();
    Mute M => IsTest ? _ownMute : SharedMute; // previews use a pretend player, which mustn't disturb the real one
    int? _pendingVolume;
    double? _pendingSeek;

    public SkinPackage Package { get; }
    public ISkinPlayer Player { get; }
    public string? MainViewId { get; private set; }
    public bool Topmost { get; private set; } = Settings.Current.AlwaysOnTop;
    public bool IsTest { get; init; }
    public bool Quiet { get; init; } // previews: nothing in the log
    public string[] Views { get; internal set; } = [];
    public IReadOnlyCollection<SkinWindow> Windows => _windows.Values;

    /// <summary>The skin was closed; true when it asked to go back to the main window.</summary>
    public event Action<bool>? Ended;
    public event Action? LoadSkinRequested;
    public event Action<string, string>? EngineMessage; // view, text

    // ---- size of the whole skin ----

    public static readonly int[] Sizes = [50, 75, 100, 125, 150, 200];
    public double Zoom => _prefs["$zoom"] is { } z && double.TryParse(z.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0.5, 2) : 1;

    // ---- "Lock windows": moving one of the skin's windows moves them all ----

    public bool LockWindows => _prefs["$lock"]?.ToString() is { } l ? l == "1" : Settings.Current.LockWindows;
    /// <summary>Text size of this skin: its own when chosen, else the one for all.</summary>
    public double TextScale => OwnTextScale ?? Settings.Current.TextScale;
    public double? OwnTextScale => _prefs["$text"] is { } t && double.TryParse(t.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0.7, 1.6) : null;
    public void SetOwnTextScale(double? v)
    {
        if (v is { } x) _prefs["$text"] = x.ToString(System.Globalization.CultureInfo.InvariantCulture); else _prefs.Remove("$text");
        SaveNow(); SendText();
    }
    void SendText() { Broadcast(new JsonObject { ["t"] = "text", ["v"] = TextScale }); _browse?.SetText(TextScale); }
    public void SetLockWindows(bool on) { _prefs["$lock"] = on ? "1" : "0"; Restart(_savePrefs); }
    /// <summary>Other windows that belong with the skin, such as the browse window; they move with it when locked.</summary>
    public List<Window> Companions { get; } = [];
    Window? _mover; (int X, int Y) _moverAt;

    internal void BeginMove(Window w) { _mover = LockWindows ? w : null; if (_mover != null) _moverAt = Place.Of(w); }
    internal void EndMove() => _mover = null;
    internal void Moved(Window w)
    {
        if (w != _mover) return;
        var now = Place.Of(w); int dx = now.X - _moverAt.X, dy = now.Y - _moverAt.Y; _moverAt = now; if (dx == 0 && dy == 0) return;
        foreach (var o in _windows.Values.Where(x => x.IsPlaced).Cast<Window>().Concat(Companions)) if (o != w && o.IsVisible && o.WindowState == WindowState.Normal) Place.By(o, dx, dy);
    }

    public void SetZoom(double zoom)
    {
        double old = Zoom; zoom = Math.Clamp(Math.Round(zoom, 2), 0.5, 2); if (zoom == old) return;
        _prefs["$zoom"] = zoom.ToString(System.Globalization.CultureInfo.InvariantCulture); SaveNow(); // at once, so nothing can lose it
        var main = MainViewId != null && _windows.TryGetValue(MainViewId, out var m) && m.IsPlaced ? m : _windows.Values.FirstOrDefault(w => w.IsPlaced);
        foreach (var w in _windows.Values) { double z = zoom * ScaleOf(w.ViewId); w.SetZoom(z, main == null || w == main ? null : new Point(main.Left, main.Top), zoom / old); w.Post(new JsonObject { ["t"] = "zoom", ["v"] = z }.ToJsonString()); }
    }

    /// <summary>A window's own size on top of the skin's (dragging the edge of a window WMP made fixed scales it alone).</summary>
    public double ScaleOf(string viewId) => _prefs["$scale:" + viewId] is { } s && double.TryParse(s.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0.25, 4) : 1;
    internal void Scale(SkinWindow w, double total)
    {
        double own = Math.Clamp(Math.Round(total / Zoom, 3), 0.25, 4), z = Zoom * own;
        if (Math.Abs(own - 1) < 0.01) { _prefs.Remove("$scale:" + w.ViewId); own = 1; z = Zoom; } else _prefs["$scale:" + w.ViewId] = own.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Restart(_savePrefs);
        w.SetZoom(z, null, z / w.CurrentZoom); w.Post(new JsonObject { ["t"] = "zoom", ["v"] = z }.ToJsonString());
    }

    public SkinSession(SkinPackage package, ISkinPlayer player)
    {
        Package = package; Player = player;
        _prefsFile = Path.Combine(Log.Folder, "skins", package.Name + ".json");
        _prefs = LoadPrefs();
        _savePrefs = Debounce(1000, SavePrefs);
        _volumeTimer = Debounce(150, () => { if (_pendingVolume is { } v) { _pendingVolume = null; Run(Player.SetVolumeAsync(v)); } });
        _seekTimer = Debounce(150, () => { if (_pendingSeek is { } s) { _pendingSeek = null; Run(Player.SeekAsync(TimeSpan.FromSeconds(s))); } });
        Player.StateChanged += OnState;
        Player.QueueChanged += OnQueue;
        if (Player is Library.MixedPlayer lib) { lib.Library.Changed += OnLibrary; _libraryOff = () => lib.Library.Changed -= OnLibrary; }
        Settings.Current.Changed += OnSettings;
        Visuals.VisualLibrary.Changed += OnVisuals;
    }

    void OnSettings() => _ui.BeginInvoke(() => { if (_ended) return; Broadcast(new JsonObject { ["t"] = "hearts", ["on"] = Settings.Current.TitleHeart }); Broadcast(new JsonObject { ["t"] = "tabs", ["v"] = Tabs() }); SendText(); });
    static JsonObject Tabs() => new() { ["browse"] = Settings.Current.ShowBrowseTab, ["local"] = Settings.Current.ShowLocalTab };

    // the equaliser is one for all skins, and changes the sound of your own files
    bool HasEqualiser => Player is Library.MixedPlayer && !Quiet;
    JsonNode Preferences()
    {
        var p = (JsonObject)_prefs.DeepClone(); if (HasEqualiser) foreach (var (k, v) in Library.Equaliser.Preferences) p[k] = v; return p;
    }
    /// <summary>Options chose a preset: the sliders of the skin follow.</summary>
    internal void EqualiserChosen() { if (HasEqualiser) foreach (var (k, v) in Library.Equaliser.Preferences) Broadcast(new JsonObject { ["t"] = "pref", ["k"] = k, ["v"] = v }); }
    // ---- visualisers ----

    void OnVisuals() => _ui.BeginInvoke(() => { if (!_ended) Broadcast(VisualMessage()); });
    /// <summary>Chosen for this skin before, or else the one used last anywhere. Null leaves it to the skin.</summary>
    internal Visuals.Visual? CurrentVisual => Visuals.VisualLibrary.Find(_prefs["$viz"]?.ToString()) ?? (IsTest ? null : Visuals.VisualLibrary.Find(Settings.Current.LastVisual));
    JsonObject VisualMessage() => new()
    {
        ["t"] = "viz", ["cycle"] = new JsonArray([.. Visuals.VisualLibrary.Cycle.Select(v => (JsonNode)v.Json())]), ["current"] = CurrentVisual?.Json(), ["every"] = IsTest ? 0 : Settings.Current.VisualSeconds,
    };
    internal void SetVisual(string id, SkinWindow? from = null)
    {
        if (Visuals.VisualLibrary.Find(id) == null) return;
        _prefs["$viz"] = id; Restart(_savePrefs); if (ShowArt && from == null) ToggleArt(); // choosing a visualiser means wanting to see it
        if (!IsTest) { Settings.Current.LastVisual = id; Settings.Current.Save(); }
        Broadcast(VisualMessage(), except: from);
    }
    internal void StepVisual(int by)
    {
        var c = Visuals.VisualLibrary.Cycle; int i = c.ToList().FindIndex(v => v.Id == CurrentVisual?.Id); if (c.Count > 0) SetVisual(c[((i < 0 && by < 0 ? 0 : i) + by + c.Count) % c.Count].Id);
    }

    internal SkinWindow? MainWindow => MainViewId != null ? _windows.GetValueOrDefault(MainViewId) : null;

    public void Start(string? viewId = null) => OpenView(viewId ?? "", main: true);

    // ---- windows ----

    internal void OpenView(string id, bool main = false)
    {
        if (_ended) return;
        if (_windows.TryGetValue(id, out var existing)) { existing.BringForward(); return; }
        if (Quiet && !main && System.Text.RegularExpressions.Regex.IsMatch(id, "^(pl|vis|eq|info|vid|msg|links|about|upgrade)|playlist|switcher", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return; // a preview only shows the main window
        var w = new SkinWindow(this, id);
        _windows[id] = w; if (id != "") Broadcast(new JsonObject { ["t"] = "farState", ["view"] = id.ToLowerInvariant(), ["vals"] = new JsonObject() }, except: w);
        if (main) MainViewId = id;
        w.Begin();
    }

    internal void Rename(SkinWindow w, string id)
    {
        // The first view is opened without knowing its name; the engine reports it.
        if (id == "" || w.ViewId == id) return;
        _windows.Remove(w.ViewId); _windows[id] = w;
        if (MainViewId == w.ViewId) MainViewId = id;
        w.ViewId = id; Broadcast(new JsonObject { ["t"] = "farState", ["view"] = id.ToLowerInvariant(), ["vals"] = new JsonObject() }, except: w);
    }

    /// <summary>One window always has the taskbar button, also when the skin hides the one that had it.</summary>
    internal void KeepTaskbarButton()
    {
        if (_ended || IsTest || _windows.Values.Any(w => w.IsPlaced && w.ShowInTaskbar)) return;
        if (_windows.Values.FirstOrDefault(w => w.IsPlaced) is { } w) w.ShowInTaskbar = true;
    }

    /// <summary>What the user can see of the skin. Null: can't be told now (minimised, or still busy).</summary>
    public enum Seen { Yes, OffScreen, Nothing }
    public async Task<Seen?> LookAsync()
    {
        var open = _windows.Values.Where(w => w.IsPlaced && !w.IsClosed).ToList();
        if (open.Count == 0) return Seen.Nothing;
        if (open.Any(w => w.WindowState == WindowState.Minimized)) return null;
        bool off = false;
        foreach (var w in open)
            try { if (await w.HasPictureAsync()) { if (Place.OnScreen(w)) return Seen.Yes; off = true; } }
            catch (Exception ex) { Log.Write("looking for the skin: " + ex.Message); return null; }
        return off ? Seen.OffScreen : Seen.Nothing;
    }
    public void BringForward() { foreach (var w in _windows.Values.Where(w => w.IsPlaced).OrderBy(w => w.ViewId == MainViewId).ToList()) w.BringForward(); }
    public void MoveOnScreen() { foreach (var w in _windows.Values.Where(w => w.IsPlaced && !Place.OnScreen(w)).ToList()) w.Centre(); }

    bool _forgotten;
    /// <summary>Forgets what the skin saved (a copy stays beside it, as .bak) and its sizes, for a fresh start of the skin; only our own choices stay.</summary>
    public void ForgetSaved()
    {
        SaveNow();
        try { if (File.Exists(_prefsFile)) File.Copy(_prefsFile, _prefsFile + ".bak", true); } catch (Exception ex) { Log.Write("skin preferences: " + ex.Message); }
        foreach (var k in _prefs.Select(p => p.Key).Where(k => k is "$zoom" || k.StartsWith("$scale:") || !k.StartsWith('$')).ToList()) _prefs.Remove(k);
        try { File.WriteAllText(_prefsFile, _prefs.ToJsonString()); } catch (Exception ex) { Log.Write("skin preferences: " + ex.Message); }
        _forgotten = true; // what it still saves while closing doesn't count
    }

    internal void OnWindowClosed(SkinWindow w)
    {
        if (!_windows.Remove(w.ViewId) || _ended) return;
        _far.Remove(w.ViewId.ToLowerInvariant()); Broadcast(new JsonObject { ["t"] = "farGone", ["view"] = w.ViewId.ToLowerInvariant() });
        KeepTaskbarButton();
        if (w.ViewId.Equals(MainViewId, StringComparison.OrdinalIgnoreCase) || _windows.Count == 0) End(false);
    }

    internal void OnMinimized(bool minimized)
    {
        if (_minimizing) return;
        _minimizing = true;
        foreach (var w in _windows.Values) w.SetMinimized(minimized);
        _minimizing = false;
    }

    public void SetTopmost(bool on) { Topmost = on; foreach (var w in _windows.Values) w.Topmost = on; if (_browse != null) _browse.Topmost = on; }

    // ---- browsing Spotify ----

    BrowseWindow? _browse;
    public BrowseWindow? BrowseWindow => _browse;
    /// <summary>The skin's look for the Spotify browser window (JSON: fg, bg, font, img), as the skin last told it.</summary>
    public string? Palette { get; private set; }
    internal void SetPalette(string json) { if (json == Palette) return; Palette = json; _browse?.SetPalette(json); }

    /// <summary>"Open file" of a skin: your own music, in a playlist of the skin that has room for it, or else in the browser window.</summary>
    internal async void OpenLibrary()
    {
        try
        {
            foreach (var w in _windows.Values.Where(w => w.IsPlaced && !w.IsClosed && w.WindowState != WindowState.Minimized).ToList())
                if (await w.Core.ExecuteScriptAsync("!!window.showLibrary?.()") == "true") { if (!IsTest) w.BringForward(); return; }
            if (!_ended) OpenBrowse("lib-albums");
        }
        catch (Exception ex) { Log.Write("open library: " + ex.Message); }
    }

    public void OpenBrowse(string? start = null)
    {
        if (_browse != null && start != null) { _browse.Show(start); return; }
        if (_browse != null) { _browse.Activate(); return; }
        var near = MainWindow is { IsPlaced: true } m ? m : _windows.Values.FirstOrDefault(w => w.IsPlaced);
        var b = _browse = new BrowseWindow(Player, EnvironmentAsync) { Topmost = Topmost, TextScale = TextScale, Palette = Palette, StartWith = start };
        if (IsTest) { b.WindowStartupLocation = WindowStartupLocation.Manual; b.Left = -32000; b.Top = 3000; b.ShowInTaskbar = false; } else b.PlaceBeside(near);
        Companions.Add(b); b.Closed += (_, _) => { Companions.Remove(b); if (_browse == b) _browse = null; };
        b.LocationChanged += (_, _) => Moved(b);
        b.Show();
    }
    /// <summary>The Browse tab inside a skin's playlist asks through its skin window.</summary>
    async void AnswerBrowse(SkinWindow w, JsonElement req)
    {
        try
        {
            var q = JsonNode.Parse(req.GetRawText()) as JsonObject ?? []; var id = q["id"]?.GetValue<int>() ?? 0; q.Remove("id");
            var answer = await Player.Browser.AskAsync(q);
            if (!w.IsClosed) w.Core.PostWebMessageAsJson(new JsonObject { ["t"] = "browse", ["id"] = id, ["data"] = answer }.ToJsonString());
        }
        catch (Exception ex) { Log.Write("browse: " + ex.Message); }
    }

    public void End(bool returnToMain)
    {
        if (_ended) return;
        _ended = true;
        _browse?.Close();
        Player.StateChanged -= OnState;
        Player.QueueChanged -= OnQueue; _libraryOff?.Invoke();
        Settings.Current.Changed -= OnSettings;
        Visuals.VisualLibrary.Changed -= OnVisuals;
        _volumeTimer.Stop(); _seekTimer.Stop();
        foreach (var w in _windows.Values.ToList()) w.RequestClose();
        _windows.Clear();
        _savePrefs.Stop(); SavePrefs();
        Ended?.Invoke(returnToMain);
    }

    // ---- player -> skin ----

    void OnState() => _ui.BeginInvoke(() => { if (!_ended) Broadcast(StateMessage()); });
    void OnQueue() => _ui.BeginInvoke(() => { if (!_ended) Broadcast(QueueMessage()); });

    void Broadcast(JsonObject m, SkinWindow? except = null)
    {
        var json = m.ToJsonString();
        foreach (var w in _windows.Values) if (w != except) w.Post(json);
    }

    JsonObject StateMessage()
    {
        var s = Player.State;
        if (s.IsPlaying) _stopped = false;
        if (!ReferenceEquals(_sentArt, s.AlbumArt)) { _sentArt = s.AlbumArt; _artUrl = s.AlbumArt is { Length: > 0 } ? "art?" + Guid.NewGuid().ToString("N") : null; }
        int? volume = _pendingVolume ?? s.Volume;
        if (M.On && volume is > 0 && DateTime.Now > M.Settles) M.On = false; // turned up again in Spotify itself
        if (!M.On && volume is > 0) M.Before = volume.Value;
        return new JsonObject
        {
            ["t"] = "state",
            ["state"] = new JsonObject
            {
                ["found"] = s.SpotifyFound, ["playing"] = s.IsPlaying, ["stopped"] = _stopped, ["remote"] = s.Remote, ["device"] = s.Device,
                ["title"] = s.Title, ["artist"] = s.Artist, ["album"] = s.Album, ["uri"] = s.TrackUri ?? "", ["art"] = _artUrl, ["no"] = (Player as Library.MixedPlayer)?.Library.Find(s.TrackUri ?? "")?.Track ?? Spotify.SongFacts.Get(s.TrackUri ?? "")?.Track ?? 0,
                ["rate"] = s.Rate, ["pos"] = s.LivePosition.TotalSeconds, ["dur"] = s.Duration.TotalSeconds,
                ["shuffle"] = s.Shuffle == true, ["loop"] = s.Repeat is RepeatMode.Context or RepeatMode.Track,
                ["volume"] = M.On ? M.Before : volume, ["muted"] = M.On, ["signedIn"] = Player.IsSignedIn, ["liked"] = Player.IsSignedIn ? s.Liked : null,
            },
        };
    }

    JsonObject QueueMessage() => new()
    {
        ["t"] = "queue", ["context"] = Player.ContextName, ["sure"] = Player.QueueIsSure,
        ["queue"] = new JsonArray([.. Player.Queue.Select(q =>
        {
            var o = new JsonObject { ["title"] = q.Title, ["artist"] = q.Artist, ["uri"] = q.Uri, ["queued"] = q.Queued, ["held"] = q.Held, ["liked"] = Player.IsLiked(q.Uri) };
            AddFacts(o, q.Uri); return (JsonNode)o;
        })]),
    };

    /// <summary>The rest of what skins' playlist columns can show: album, length, track number, genre, and "off" when it can't be played.</summary>
    void AddFacts(JsonObject o, string uri)
    {
        if (Library.LocalLibrary.IsLocal(uri))
        {
            if ((Player as Library.MixedPlayer)?.Library.Find(uri) is not { } s) { o["off"] = true; return; } // the file is gone
            o["album"] = s.Album; o["dur"] = s.Ms / 1000.0; o["no"] = s.Track; o["genre"] = s.Genre;
        }
        else if (Spotify.SongFacts.Get(uri) is { } f) { o["album"] = f.Album; o["dur"] = f.Ms / 1000.0; o["no"] = f.Track; if (!f.Playable) o["off"] = true; }
    }

    /// <summary>What each open window told about elements that other windows of the skin name in their scripts.</summary>
    readonly Dictionary<string, JsonObject> _far = [];

    internal string InitMessage(string viewId)
    {
        var m = new JsonObject
        {
            ["t"] = "init", ["view"] = viewId, ["skin"] = Package.Name, ["wms"] = Package.Definition, ["wmsName"] = Package.DefinitionName, ["test"] = IsTest,
            ["scripts"] = new JsonObject(Package.Scripts().Select(s => KeyValuePair.Create(s.Key, (JsonNode?)s.Value))),
            ["files"] = new JsonArray([.. Package.FileNames.Select(f => (JsonNode)f)]),
            ["far"] = new JsonObject(_windows.Keys.Where(k => k != "" && k != viewId).Select(k => k.ToLowerInvariant()).Distinct().Select(k => KeyValuePair.Create(k, (JsonNode?)(_far.GetValueOrDefault(k)?.DeepClone() ?? new JsonObject())))),
            ["tabs"] = Tabs(), ["prefs"] = Preferences(), ["state"] = StateMessage()["state"]!.DeepClone(), ["queue"] = QueueMessage()["queue"]!.DeepClone(),
            ["library"] = LibraryItems(), ["context"] = Player.ContextName, ["sure"] = Player.QueueIsSure, ["zoom"] = Zoom * ScaleOf(viewId), ["text"] = TextScale, ["speed"] = Quiet ? 8 : 1, ["hearts"] = Settings.Current.TitleHeart, ["viz"] = VisualMessage(),
        };
        return m.ToJsonString();
    }

    Action? _libraryOff;
    internal byte[]? Art => Player.State.AlbumArt;

    /// <summary>Your own music, for skins' own library views (WMP's mediaCollection).</summary>
    JsonArray LibraryItems() => Player is Library.MixedPlayer mp
        ? new JsonArray([.. mp.Library.Songs.Take(20000).Select(s => (JsonNode)new JsonObject { ["title"] = s.Title, ["artist"] = s.ShownArtist, ["album"] = s.Album, ["genre"] = s.Genre, ["dur"] = s.Ms / 1000.0, ["no"] = s.Track, ["uri"] = s.Uri })])
        : IsTest ? DemoLibrary() : [];
    /// <summary>A pretend library, so that tests also try what skins do with one.</summary>
    static JsonArray DemoLibrary() => new([.. Enumerable.Range(1, 30).Select(i => (JsonNode)new JsonObject { ["title"] = $"Library Song {i}", ["artist"] = $"Library Artist {(i - 1) / 10 + 1}", ["album"] = $"Library Album {(i - 1) / 6 + 1}", ["genre"] = i % 2 == 0 ? "Rock" : "Jazz", ["dur"] = 120 + i * 9.0, ["no"] = (i - 1) % 6 + 1, ["uri"] = $"file:///C:/Demo/song{i}.mp3" })]);
    void OnLibrary() => Application.Current?.Dispatcher.BeginInvoke(() => Broadcast(new JsonObject { ["t"] = "library", ["items"] = LibraryItems() }));

    // ---- skin -> player ----

    internal void OnMessage(SkinWindow w, JsonElement m)
    {
        string S(string k) => m.TryGetProperty(k, out var v) ? v.ToString() : "";
        switch (S("t"))
        {
            case "log": if (!Quiet) Log.Write($"skin {Package.Name}/{w.ViewId}: {S("m")}"); EngineMessage?.Invoke(w.ViewId, S("m")); break;
            case "openView": OpenView(S("id")); break;
            case "closeView": if (_windows.TryGetValue(S("id"), out var c)) c.RequestClose(); break;
            case "currentView": // the skin swaps its main window for another one
                if (S("id").Equals(MainViewId, StringComparison.OrdinalIgnoreCase)) break;
                var old = MainViewId; OpenView(S("id"), main: true);
                if (old != null && _windows.TryGetValue(old, out var ow)) ow.RequestClose();
                break;
            case "return": _ui.BeginInvoke(() => End(true)); break;
            case "pref" when HasEqualiser && Library.Equaliser.Set(S("k"), S("v")):
                Broadcast(new JsonObject { ["t"] = "pref", ["k"] = S("k"), ["v"] = S("v") }, except: w); break;
            case "pref":
                _prefs[S("k")] = S("v"); _listsChanged |= S("k") == Lists; _savePrefs.Stop(); _savePrefs.Start();
                Broadcast(new JsonObject { ["t"] = "pref", ["k"] = S("k"), ["v"] = S("v") }, except: w);
                break;
            case "url":
                if (Uri.TryCreate(S("url"), UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && !IsTest && !_ended)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
                break;
            case "viz": SetVisual(S("id"), w); break;
            case "film": Visuals.Originals.Show(w.Core, S("id"), (int)m.GetProperty("w").GetDouble(), (int)m.GetProperty("h").GetDouble()); break;
            case "vizAlive": if (!IsTest) Visuals.AudioFeed.Want(); break;
            case "queueWatched": Player.QueueWatched(); break;
            case "browse": AnswerBrowse(w, m.GetProperty("req")); break;
            case "openBrowse": OpenBrowse(); break;
            case "openLibrary": OpenLibrary(); break;
            case "far" when _windows.FirstOrDefault(x => x.Key.Equals(S("view"), StringComparison.OrdinalIgnoreCase)).Value is { } to: to.Post(m.GetRawText()); break;
            case "farState":
            {
                var id = w.ViewId.ToLowerInvariant(); if (JsonNode.Parse(m.GetProperty("vals").GetRawText()) is not JsonObject vals) break;
                if (!_far.TryGetValue(id, out var known)) _far[id] = known = [];
                foreach (var (k, v) in vals) known[k] = v?.DeepClone();
                Broadcast(new JsonObject { ["t"] = "farState", ["view"] = id, ["vals"] = vals.DeepClone() }, except: w); break;
            }
            case "zoomStep": SetZoom(Math.Round(Zoom * 10) / 10 + (S("by") == "1" ? 0.1 : -0.1)); break;
            case "cmd": Command(S("name"), m.TryGetProperty("arg", out var a) ? a : default); break;
        }
    }

    void Command(string name, JsonElement arg)
    {
        switch (name)
        {
            case "play": _stopped = false; Run(Player.PlayAsync()); break;
            case "pause": Run(Player.PauseAsync()); break;
            case "stop": _stopped = true; Run(StopAsync()); break;
            case "next": _stopped = false; Run(Player.NextAsync()); break;
            case "previous": _stopped = false; Run(Player.PreviousAsync()); break;
            case "seek": _stopped = false; _pendingSeek = arg.GetDouble(); Restart(_seekTimer); break;
            case "playItem": _stopped = false; Run(Player.PlayItemAsync(arg.GetProperty("index").GetInt32(), arg.GetProperty("uri").GetString() ?? "")); break;
            case "moveHeld": Run(Player.MoveHeldAsync(arg.GetProperty("from").GetInt32(), arg.GetProperty("to").GetInt32())); break;
            case "removeHeld": Run(Player.RemoveHeldAsync(arg.GetProperty("index").GetInt32())); break;
            case "hold": // a skin's script adds songs to the playlist: they join SMP's queue
                Player.Held.Add(arg.GetProperty("songs").EnumerateArray().Take(100).Select(x => new Spotify.QueueItem(x.GetProperty("title").ToString(), x.GetProperty("artist").ToString(), x.GetProperty("uri").ToString(), true))); break;
            case "clearHeld": Player.Held.Clear(); break;
            case "undoClearHeld": Player.Held.UndoClear(); break;
            case "like": Run(Player.SetLikedAsync(arg.GetProperty("uri").GetString() ?? "", arg.GetProperty("on").GetBoolean())); break;
            case "volume": M.On = false; _pendingVolume = Math.Clamp((int)Math.Round(arg.GetDouble()), 0, 100); Restart(_volumeTimer); break;
            case "mute": // Spotify has no mute, so turn it down to 0 and remember where it was
                M.On = arg.GetBoolean(); M.Settles = DateTime.Now.AddSeconds(6);
                _pendingVolume = M.On ? 0 : M.Before; Restart(_volumeTimer); Broadcast(StateMessage()); break;
            case "shuffle": Run(Player.SetShuffleAsync(arg.GetBoolean())); break;
            case "loop": Run(Player.SetRepeatAsync(arg.GetBoolean() ? RepeatMode.Context : RepeatMode.Off)); break;
            case "playLibrary" when Player is Library.MixedPlayer mp:
            {
                var songs = arg.GetProperty("uris").EnumerateArray().Select(u => mp.Library.Find(u.GetString() ?? "")).OfType<Library.Song>().ToList();
                if (songs.Count > 0) { _stopped = false; mp.PlayLocal(songs, arg.TryGetProperty("at", out var at) ? at.GetInt32() : 0, songs[0].Album != "" ? songs[0].Album : "Local"); }
                break;
            }
        }
    }

    /// <summary>Spotify has no "stop", so pause and go back to the start, like WMP did.</summary>
    async Task StopAsync() { await Player.PauseAsync(); await Player.SeekAsync(TimeSpan.Zero); }

    static async void Run(Task t) { try { await t; } catch (Exception ex) { Log.Write("skin command: " + ex.Message); } }

    // ---- menu ----

    public event Action? VisualsRequested, CustomiseRequested, OptionsRequested;
    internal void RequestCustomise() => CustomiseRequested?.Invoke();
    /// <summary>"Exit" in the skin's menu: the whole program closes.</summary>
    public event Action? ExitRequested;
    internal void RequestExit() => ExitRequested?.Invoke();
    internal void RequestOptions() => OptionsRequested?.Invoke();
    internal void RequestVisuals() => VisualsRequested?.Invoke();
    internal static Task<CoreWebView2Environment> PlainEnvironmentAsync() => _environment ??= CreateAsync("webview");
    internal void RequestLoadSkin() => LoadSkinRequested?.Invoke();
    internal void ToggleShuffle() => Run(Player.SetShuffleAsync(Player.State.Shuffle != true));
    internal void Like() => Run(Player.ToggleLikeAsync());
    internal void ToggleArt()
    {
        bool on = !ShowArt;
        _prefs["$art"] = on ? "1" : "0"; Restart(_savePrefs);
        Broadcast(new JsonObject { ["t"] = "pref", ["k"] = "$art", ["v"] = on ? "1" : "0" });
    }
    internal bool ShowArt => _prefs["$art"]?.ToString() == "1";

    // ---- preferences ----

    /// <summary>Playlists made by skins' scripts belong to every skin, as they did in WMP's library.</summary>
    bool _listsChanged;
    string ListsFile => Path.Combine(Path.GetDirectoryName(_prefsFile)!, "playlists.lists");
    const string Lists = "$lists";

    JsonObject LoadPrefs()
    {
        JsonObject p = [];
        if (IsTest) return p;
        try { if (File.Exists(_prefsFile)) p = JsonNode.Parse(File.ReadAllText(_prefsFile)) as JsonObject ?? []; }
        catch (Exception ex) { Log.Write("skin preferences: " + ex.Message); }
        try { if (File.Exists(ListsFile)) p[Lists] = File.ReadAllText(ListsFile); }
        catch (Exception ex) { Log.Write("skin playlists: " + ex.Message); }
        return p;
    }

    /// <summary>Saves the skin's preferences now, e.g. before the same skin is opened again.</summary>
    public void SaveNow() { _savePrefs.Stop(); SavePrefs(); }

    void SavePrefs()
    {
        if (IsTest || _forgotten || _prefs.Count == 0) return;
        try { 
            Directory.CreateDirectory(Path.GetDirectoryName(_prefsFile)!);
            var own = (JsonObject)_prefs.DeepClone(); own.Remove(Lists); File.WriteAllText(_prefsFile, own.ToJsonString());
            if (_listsChanged && _prefs[Lists] is { } l) { File.WriteAllText(ListsFile, l.ToString()); _listsChanged = false; }
        }
        catch (Exception ex) { Log.Write("skin preferences: " + ex.Message); }
    }

    static void Restart(DispatcherTimer t) { t.Stop(); t.Start(); }
    static DispatcherTimer Debounce(int ms, Action a)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); a(); };
        return t;
    }
}
