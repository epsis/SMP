using SkinPlayer.Spotify;

namespace SkinPlayer.Skins;

/// <summary>What a skin needs from whatever is playing the music.</summary>
public interface ISkinPlayer
{
    NowPlaying State { get; }
    IReadOnlyList<QueueItem> Queue { get; }
    /// <summary>The album or playlist being played, if known.</summary>
    string ContextName { get; }
    /// <summary>All queued songs are marked as such, so the others do come from the context.</summary>
    bool QueueIsSure { get; }
    bool IsSignedIn { get; }
    event Action? StateChanged;
    event Action? QueueChanged;

    Task PlayAsync();
    Task PauseAsync();
    Task NextAsync();
    Task PreviousAsync();
    Task SeekAsync(TimeSpan to);
    Task SetShuffleAsync(bool on);
    Task SetRepeatAsync(RepeatMode mode);
    Task SetVolumeAsync(int percent);
    /// <summary>Likes the current song or takes it back. Returns how it is now, or null when that didn't work.</summary>
    Task<bool?> ToggleLikeAsync();
    /// <summary>Null when not known, or when it can't be liked.</summary>
    bool? IsLiked(string uri);
    Task<bool> SetLikedAsync(string uri, bool on);
    /// <summary>Saves the album of the song playing to the library, or takes it out ("Like album").</summary>
    Task<bool> SetAlbumLikedAsync(bool on);
    /// <summary>Plays a song of the queue (counted from 0).</summary>
    Task PlayItemAsync(int index, string uri);
    /// <summary>Moves a song queued from SMP (counted from 0 among those).</summary>
    Task MoveHeldAsync(int from, int to);
    Task RemoveHeldAsync(int index);
    /// <summary>Told now and then while a playlist is on screen, and when the mouse moves over it.</summary>
    void QueueWatched();
    /// <summary>Looking through Spotify: library, search, albums, artists and playlists.</summary>
    IBrowse Browser { get; }
    /// <summary>Songs queued from SMP: held by the app until just before they play (see <see cref="HeldQueue"/>).</summary>
    HeldQueue Held { get; }
    /// <summary>Where Spotify can play ("Play on"), and moving playback there.</summary>
    Task<IReadOnlyList<SpotifyWebApi.Device>> GetDevicesAsync();
    Task TransferAsync(string id);
}

/// <summary>A pretend player, so skins can be tested without touching Spotify.</summary>
public sealed class DemoPlayer : ISkinPlayer
{
    public NowPlaying State { get; private set; } = new()
    {
        SpotifyFound = true, IsPlaying = true, Title = "Demo Song", Artist = "Demo Artist", Album = "Demo Album", AlbumArt = DemoArt(),
        Position = TimeSpan.FromSeconds(83), Duration = TimeSpan.FromSeconds(245), PositionSampledAt = DateTimeOffset.Now,
        Shuffle = false, Repeat = RepeatMode.Off, Liked = false, Volume = 60, TrackUri = "demo", AlbumUri = "spotify:album:demo", AlbumLiked = false,
    };
    static IReadOnlyList<QueueItem> Coming(bool shuffled) => [.. new[] { 21, 22 }.Concat(shuffled ? [9, 3, 12, 5, 2, 11, 7, 4, 10, 6, 8] : Enumerable.Range(2, 11)).Select(i => new QueueItem(i > 20 ? $"Queued Song {i - 20}" : $"Demo Song {i}", "Demo Artist", "demo" + i, i > 20))];
    /// <summary>What the pretend Spotify has coming: its own queue, then the playlist.</summary>
    IReadOnlyList<QueueItem> _sq = Coming(false);
    // Spotify plays its own queue first, so that is shown first; then ours; then the rest of the playlist
    public IReadOnlyList<QueueItem> Queue => [.. _sq.Where(q => q.Queued), .. Held.Items, .. _sq.Where(q => !q.Queued)];
    public HeldQueue Held { get; }
    readonly System.Threading.Timer _tick;
    public DemoPlayer()
    {
        foreach (var i in Enumerable.Range(1, 12).Concat([21, 22])) SongFacts.Learn("demo" + i, i % 3 == 0 ? "Another Demo Album" : "Demo Album", 150000 + i * 7000, i, i != 7); // one that can't be played
        SongFacts.Learn("demo", "Demo Album", 245000, 1);
        Held = new HeldQueue(uri =>
        {
            if (Offline) return Task.FromResult(false);
            var song = Held.Items.FirstOrDefault(h => h.Uri == uri) ?? new QueueItem(uri, "Demo Artist", uri);
            int queued = _sq.Count(q => q.Queued); _sq = [.. _sq.Take(queued), song with { Held = false, Queued = true }, .. _sq.Skip(queued)];
            Handed.Add(song.Title); return Task.FromResult(!Offline);
        }, () => _sq.Any(q => q.Queued), null);
        Held.Changed += () => QueueChanged?.Invoke();
        Rejoin = new Rejoin(uri => Task.FromResult(Insert(new QueueItem(uri, "Demo Artist", uri), "way back " + uri)),
            (ctx, uri, at) =>
            {
                var all = Coming(State.Shuffle == true).Where(q => !q.Queued).ToList();
                int i = uri == null ? 0 : all.FindIndex(q => q.Uri == uri); if (i < 0) return Task.FromResult(false);
                Plays.Add("back in playlist at " + all[i].Title); _ctx = ctx;
                _sq = [.. _sq.Where(q => q.Queued && q.Uri != all[i].Uri), .. all.Skip(i + 1)]; QueueChanged?.Invoke();
                return Set(Now with { Title = all[i].Title, TrackUri = all[i].Uri, Position = at, IsPlaying = true }).ContinueWith(_ => true);
            });
        _tick = new System.Threading.Timer(_ => _ = TickAsync(), null, 300, 300);
    }
    bool Insert(QueueItem song, string note)
    {
        if (Offline) return false;
        int queued = _sq.Count(q => q.Queued); _sq = [.. _sq.Take(queued), song with { Held = false, Queued = true }, .. _sq.Skip(queued)];
        Handed.Add(note); QueueChanged?.Invoke(); return true;
    }
    /// <summary>The pretend Spotify's playlist, or null once a song was started on its own.</summary>
    string? _ctx = "spotify:playlist:demo";
    public Rejoin Rejoin { get; }
    bool QueuesEmpty(NowPlaying now) => Held.Items.Count == 0 && !_sq.Any(q => q.Queued) && !Held.HandedDuring(now);
    int _ticking;
    async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            var now = State;
            if (now.IsPlaying && now.Duration > TimeSpan.Zero && now.LivePosition >= now.Duration) { await SkipAsync(); return; } // the song ended
            Rejoin.Context(_ctx);
            bool empty = QueuesEmpty(now);
            if (Held.Items.Count > 0) await Held.TickAsync(now);
            if (Rejoin.Waiting) await Rejoin.TickAsync(now, empty);
        }
        finally { _ticking = 0; }
    }
    /// <summary>For tests: Spotify's own queue emptied, as when nothing was queued in Spotify itself.</summary>
    public void ClearSpotifyQueue() { _sq = [.. _sq.Where(q => !q.Queued)]; QueueChanged?.Invoke(); }
    /// <summary>For tests: what was handed to the pretend Spotify, and whether it is "closed".</summary>
    public List<string> Handed { get; } = [];
    /// <summary>Songs started straight away ("play" requests), for tests.</summary>
    public List<string> Plays { get; } = [];
    public bool Offline { get; set; }
    public string ContextName => "Demo Playlist";
    public bool QueueIsSure => true;
    public bool IsSignedIn => true;
    public event Action? StateChanged;
    public event Action? QueueChanged;
    public int Watched { get; private set; }
    DemoBrowse? _browser;
    public IBrowse Browser => _browser ??= new DemoBrowse(this);
    public DemoBrowse DemoBrowser => (DemoBrowse)Browser;
    public Task PlayFromBrowseAsync(string title, string artist, string uri) => Set(Now with { Title = title, Artist = artist == "" ? "Demo Artist" : artist, TrackUri = uri, Position = TimeSpan.Zero, IsPlaying = true, Liked = false });
    public Task QueueFromBrowseAsync(string title, string uri, int n)
    {
        Held.Add(Enumerable.Range(1, n).Select(i => new QueueItem(n == 1 ? title : $"{title} song {i}", "Demo Artist", n == 1 ? uri : uri.Replace(":album:", ":track:").Replace(":playlist:", ":track:") + "-" + i)));
        return Task.CompletedTask;
    }
    public void QueueWatched() => Watched++;
    public async Task PlayItemAsync(int index, string uri)
    {
        // Like the real one: one request straight to the song. Spotify keeps its queue; a song of the playlist drops the ones before it.
        var list = Queue; if (index < 0 || index >= list.Count || list[index].Uri != uri) index = list.ToList().FindIndex(x => x.Uri == uri);
        if (index < 0) return;
        // The same choices as the real one (SpotifyBridge.PlayItemAsync)
        var q = list[index]; int ahead = _sq.Count(x => x.Queued); var due = _sq.FirstOrDefault(x => !x.Queued);
        async Task Alone() { Plays.Add(q.Title + " (on its own)"); _ctx = null; _sq = [.. _sq.Where(x => x.Queued && x.Uri != q.Uri)]; QueueChanged?.Invoke(); await Set(Now with { Title = q.Title, TrackUri = q.Uri, Position = TimeSpan.Zero, IsPlaying = true }); }
        if (q.Held)
        {
            int at = Held.Items.ToList().FindIndex(h => h.Uri == uri);
            if (ahead == 0) { if (!await Held.PlayNowAsync(at, State)) return; Plays.Add(q.Title + " (queued, one Next)"); await SkipAsync(); }
            else { Held.Remove(at); await Alone(); Rejoin.Set("spotify:playlist:demo", due); }
        }
        else if (index == 0) { Plays.Add(q.Title + " (one Next)"); await SkipAsync(); }
        else if (!q.Queued && _ctx != null) { Plays.Add(q.Title + " (in playlist)"); int at = _sq.ToList().FindIndex(x => x.Uri == uri); _sq = [.. _sq.Where((x, i) => x.Queued || i > at)]; QueueChanged?.Invoke(); await Set(Now with { Title = q.Title, TrackUri = q.Uri, Position = TimeSpan.Zero, IsPlaying = true }); Rejoin.Clear("a song of the playlist was chosen"); }
        else { await Alone(); Rejoin.Set("spotify:playlist:demo", due); }
    }
    public Task<IReadOnlyList<SpotifyWebApi.Device>> GetDevicesAsync() => Task.FromResult<IReadOnlyList<SpotifyWebApi.Device>>(
        [new("pc", "This PC", "Computer", State.Device == ""), new("kitchen", "Kitchen speaker", "Speaker", State.Device == "Kitchen speaker"), new("phone", "Phone", "Smartphone", State.Device == "Phone")]);
    public Task TransferAsync(string id) { var name = id == "kitchen" ? "Kitchen speaker" : id == "phone" ? "Phone" : ""; return Set(State with { Device = name, Remote = name != "" }); }
    public Task MoveHeldAsync(int from, int to) { Held.Move(from, to); return Task.CompletedTask; }
    public Task RemoveHeldAsync(int index) { Held.Remove(index); return Task.CompletedTask; }
    /// <summary>The next song of the pretend Spotify starts, as when a song ends.</summary>
    public Task SkipAsync()
    {
        if (_sq.Count == 0) return Set(Now with { Title = "(silence)", TrackUri = "", Position = TimeSpan.Zero, IsPlaying = false }); // like Spotify at the end with nothing more
        var q = _sq[0]; _sq = [.. _sq.Skip(1)]; QueueChanged?.Invoke();
        return Set(Now with { Title = q.Title, Artist = q.Artist, TrackUri = q.Uri, Position = TimeSpan.Zero, Liked = IsLiked(q.Uri) });
    }

    static byte[] DemoArt()
    {
        var v = new System.Windows.Media.DrawingVisual();
        using (var d = v.RenderOpen())
        {
            d.DrawRectangle(System.Windows.Media.Brushes.Crimson, null, new(0, 0, 200, 200));
            d.DrawEllipse(System.Windows.Media.Brushes.Gold, null, new(100, 100), 80, 80);
        }
        var b = new System.Windows.Media.Imaging.RenderTargetBitmap(200, 200, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); b.Render(v);
        var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b));
        using var m = new System.IO.MemoryStream(); e.Save(m); return m.ToArray();
    }

    /// <summary>Imitates Spotify: after a seek it reports the old position, then a wrong length, before settling.</summary>
    public bool Laggy { get; init; }
    Task Set(NowPlaying s) { State = s; StateChanged?.Invoke(); return Task.CompletedTask; }
    NowPlaying Now => State with { Position = State.LivePosition, PositionSampledAt = DateTimeOffset.Now };

    public Task PlayAsync() => Set(Now with { IsPlaying = true });
    public Task PauseAsync() => Set(Now with { IsPlaying = false });
    public async Task NextAsync() { if (await Rejoin.BeforeNextAsync(QueuesEmpty(State))) return; await Held.BeforeNextAsync(State); await SkipAsync(); }
    public Task PreviousAsync() => Set(Now with { Title = "Previous Song", Position = TimeSpan.Zero });
    public async Task SeekAsync(TimeSpan to)
    {
        if (Laggy)
        {
            var length = State.Duration;
            await Set(Now); await Task.Delay(300); await Set(Now with { Duration = TimeSpan.FromSeconds(100) }); await Task.Delay(300);
            await Set(Now with { Duration = length });
        }
        await Set(Now with { Position = to });
    }
    public async Task SetShuffleAsync(bool on) { await Set(State with { Shuffle = on }); _sq = Coming(on); QueueChanged?.Invoke(); }
    public Task SetRepeatAsync(RepeatMode mode) => Set(State with { Repeat = mode });
    public Task SetVolumeAsync(int percent) => Set(State with { Volume = percent });
    readonly HashSet<string> _liked = ["demo21", "demo3", "demo6"];
    public bool? IsLiked(string uri) => uri == "demo5" ? null : _liked.Contains(uri); // one that can't be liked, like a podcast
    public async Task<bool?> ToggleLikeAsync() { await SetLikedAsync(State.TrackUri!, State.Liked != true); return State.Liked; }
    public List<string> AlbumLikes { get; } = [];
    public async Task<bool> SetAlbumLikedAsync(bool on) { AlbumLikes.Add(on ? "like album" : "remove album"); await Set(State with { AlbumLiked = on }); return true; }
    public async Task<bool> SetLikedAsync(string uri, bool on)
    {
        if (on) _liked.Add(uri); else _liked.Remove(uri);
        if (uri == State.TrackUri) await Set(State with { Liked = on });
        QueueChanged?.Invoke(); return true;
    }
}
