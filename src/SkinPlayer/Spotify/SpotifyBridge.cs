using System.Diagnostics;

namespace SkinPlayer.Spotify;

/// <summary>
/// The one object the rest of the app (and later the skin engine's fake WMP "player") talks to.
/// Windows media controls handle the fast, frequent stuff; the Web API fills in the rest.
/// Events fire on whatever thread produced them: UI code must marshal.
/// </summary>
public sealed class SpotifyBridge : Skins.ISkinPlayer, IDisposable
{
    readonly MediaControls _mc = new();
    public SpotifyAuth Auth { get; } = new();
    public bool IsSignedIn => Auth.IsSignedIn;
    readonly SpotifyWebApi _api;
    readonly System.Threading.Timer _poll;

    string? _trackUri; bool? _liked; int? _volume;
    string? _albumUri; bool? _albumLiked;
    /// <summary>Learns whether a new album is in the library: asked once per album, not per song.</summary>
    async Task NoticeAlbumAsync(string? uri)
    {
        if (uri == _albumUri) return;
        _albumUri = uri; _albumLiked = null; if (uri == null) return;
        var v = await _api.IsLikedAsync(uri); if (uri == _albumUri) _albumLiked = v;
    }
    public async Task<bool> SetAlbumLikedAsync(bool on)
    {
        var uri = _albumUri; if (uri == null) return false;
        void Show(bool v) { if (uri == _albumUri) _albumLiked = v; StateChanged?.Invoke(); }
        Show(on);
        bool ok = await _api.SetLikedAsync(uri, on);
        Log.Write($"{(on ? "like album" : "remove album")}: {(ok ? "done" : "refused")}");
        if (!ok) Show(!on);
        return ok;
    }
    bool? _apiShuffle; RepeatMode? _apiRepeat;
    readonly UpNext _upNext;
    readonly Likes _likes;
    bool _uriIsOld = true; // the song has changed, but its address isn't known yet: a like now would go to the wrong song
    string? _contextUri;
    bool? _seenShuffle;
    bool _skipping;
    int _trackGeneration, _queueRequest;
    DateTimeOffset _queueReadAt;
    int _volumeRequest;
    DateTimeOffset _volumeHoldUntil;

    public event Action? StateChanged;
    public event Action? QueueChanged;

    public IBrowse Browser { get; }
    public HeldQueue Held { get; }
    readonly System.Threading.Timer _heldTick;

    public SpotifyBridge()
    {
        _api = new SpotifyWebApi(Auth.GetAccessTokenAsync);
        Browser = new SpotifyBrowse(_api, () => Auth.IsSignedIn, () => _ = Task.Delay(700).ContinueWith(_ => RefreshFromWebAsync(trackChanged: true)), songs => Enqueue(songs));
        ((SpotifyBrowse)Browser).AlbumLiked += (uri, on) => { if (uri == _albumUri) { _albumLiked = on; StateChanged?.Invoke(); } }; // liked in Browse: the menu and main window agree
        Rejoin = new Rejoin(async uri => { bool ok = await _api.QueueAsync(uri); if (ok) _ = Task.Delay(900).ContinueWith(_ => ReadQueueAsync()); return ok; },
            async (ctx, uri, at) => { bool ok = await _api.PlayInAsync(ctx, uri, at); if (ok) _ = Task.Delay(700).ContinueWith(_ => RefreshFromWebAsync(trackChanged: true)); return ok; });
        Held = new HeldQueue(async uri =>
        {
            if (!Auth.IsSignedIn || (!_mc.HasSession && _remote == null)) return false; // Spotify not playing anywhere: keep the songs
            bool ok = await _api.QueueAsync(uri);
            if (ok) _ = Task.Delay(900).ContinueWith(_ => ReadQueueAsync());
            return ok;
        }, () => _upNext.Items.Any(q => q.Queued), Path.Combine(Log.Folder, "queue.json"));
        Held.Changed += () => QueueChanged?.Invoke();
        Auth.SignedOut += () => // as PRIVACY.md promises
        {
            Held.ForgetSpotify(); SongFacts.Forget(); Covers.Clear(); Settings.Current.LastDevice = null; Settings.Current.Save(); Log.Clear();
            Log.Write("signed out: the sign-in, Spotify's songs in the queue, the last device and the log were deleted");
        };
        _heldTick = new System.Threading.Timer(_ => _ = TickQueuesAsync(), null, 1000, 1000);
        _likes = new Likes(_api);
        _upNext = new UpNext(_api, _likes);
        _remotePoll = new System.Threading.Timer(_ => _ = PollRemoteAsync(), null, 3000, 1000); // PollPace says when to really ask
        _mc.Changed += () => { NoticeShuffle(); StateChanged?.Invoke(); };
        _mc.TrackChanged += () => { _uriIsOld = true; if (!_skipping) _ = RefreshFromWebAsync(trackChanged: true); };
        // Windows tells about songs, play and pause at once; this only picks up a volume or playlist changed in Spotify itself
        _poll = new System.Threading.Timer(_ => { if (_mc.IsPlaying) _ = RefreshFromWebAsync(false); }, null, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2));
    }

    public async Task StartAsync()
    {
        await _mc.StartAsync();
        await RefreshFromWebAsync(trackChanged: true);
    }

    public NowPlaying State => Remote && _remote is { } r ? RemoteState(r) : MakeState(_mc.Clock);

    /// <summary>Waits Spotify has asked for, by type of request ("*": everything).</summary>
    public IReadOnlyList<(string Kind, DateTimeOffset Until)> Waits => _api.Usage.Waits;

    // ---- without the Spotify app on this PC: everything through the Web API (Spotify on a phone, a speaker, the web player) ----
    SpotifyWebApi.PlayerState? _remote; DateTimeOffset _remoteAt; byte[]? _remoteArt; string? _remoteArtUrl;
    readonly System.Threading.Timer _remotePoll;
    int _remoteBusy; readonly PollPace _pace = new(); bool _missed;
    /// <summary>True when the Spotify app on this PC isn't running, so Spotify is followed and controlled through its servers.</summary>
    public bool Remote => !_mc.HasSession && Auth.IsSignedIn;
    NowPlaying RemoteState(SpotifyWebApi.PlayerState r) => new()
    {
        SpotifyFound = true, IsPlaying = r.IsPlaying, Title = r.Title, Artist = r.Artist, Album = r.Album, AlbumArt = _remoteArt,
        Position = r.Position, Duration = r.Duration, PositionSampledAt = _remoteAt, Shuffle = r.Shuffle, Repeat = r.Repeat,
        TrackUri = r.TrackUri, Liked = _liked, Volume = r.Volume, Device = r.Device, Remote = true, AlbumUri = _albumUri, AlbumLiked = _albumLiked,
    };
    /// <summary>Asks Spotify what is playing, as often as PollPace says (Spotify limits how many requests an app may make).</summary>
    async Task PollRemoteAsync()
    {
        if (!Remote) { _pace.Soon(); if (_remote != null) { _remote = null; StateChanged?.Invoke(); } return; }
        if (!_pace.Due(DateTimeOffset.Now) || Interlocked.Exchange(ref _remoteBusy, 1) == 1) return;
        try
        {
            var p = await _api.GetPlayerAsync(); var old = _remote;
            if (p == null && old is { IsPlaying: true } && !_missed) { _missed = true; _pace.Asked(DateTimeOffset.Now, true, TimeSpan.Zero); return; } // one missed answer doesn't mean it stopped: ask once more
            _missed = false; _pace.Asked(DateTimeOffset.Now, p is { IsPlaying: true }, p == null ? TimeSpan.Zero : p.Duration - p.Position);
            // an answer from before a seek says the old place: go on from where the user put it
            if (p != null && old != null && p.TrackUri == old.TrackUri && DateTimeOffset.Now - _remoteSeekAt < TimeSpan.FromSeconds(3)) p = p with { Position = old.IsPlaying ? old.Position + (DateTimeOffset.Now - _remoteAt) : old.Position };
            _remote = p; _remoteAt = DateTimeOffset.Now;
            if (p?.ArtUrl != _remoteArtUrl) { _remoteArtUrl = p?.ArtUrl; _remoteArt = p?.ArtUrl is { } u ? await Covers.GetAsync(Covers.Address(u)[7..]) : null; }
            if (p?.TrackUri != old?.TrackUri || p?.ContextUri != old?.ContextUri) { _trackUri = p?.TrackUri; _contextUri = p?.ContextUri; _uriIsOld = false; _liked = p?.TrackUri is { } t && Likes.CanLike(t) ? await _api.IsLikedAsync(t) : null; await NoticeAlbumAsync(p?.AlbumUri); _ = ReadQueueAsync(); }
            if (p != null) { _apiShuffle = p.Shuffle; _apiRepeat = p.Repeat; if (DateTimeOffset.Now > _volumeHoldUntil) _volume = p.Volume; }
            StateChanged?.Invoke();
        }
        catch (Exception ex) { _pace.Asked(DateTimeOffset.Now, false, TimeSpan.Zero); Log.Write("remote: " + ex.Message); }
        finally { _remoteBusy = 0; }
    }
    void SoonRemote() { if (Remote) _ = Task.Delay(600).ContinueWith(_ => { _pace.Soon(); return PollRemoteAsync(); }); }

    public Task<IReadOnlyList<SpotifyWebApi.Device>> GetDevicesAsync() => Auth.IsSignedIn ? _api.GetDevicesAsync() : Task.FromResult<IReadOnlyList<SpotifyWebApi.Device>>([]);
    public async Task TransferAsync(string id) { if (await _api.TransferAsync(id)) SoonRemote(); }

    NowPlaying MakeState(PlaybackClock.Snapshot clock) => new()
    {
        SpotifyFound = _mc.HasSession,
        IsPlaying = clock.IsPlaying,
        Title = _mc.Title, Artist = _mc.Artist, Album = _mc.Album, AlbumArt = _mc.AlbumArt,
        Position = clock.Position, Duration = clock.Duration, PositionSampledAt = clock.SampledAt,
        Shuffle = _mc.CanShuffle ? _mc.Shuffle : _apiShuffle,
        Repeat = _mc.CanRepeat ? _mc.Repeat : _apiRepeat,
        TrackUri = _trackUri, Liked = _uriIsOld ? null : _liked, Volume = _volume, AlbumUri = _uriIsOld ? null : _albumUri, AlbumLiked = _uriIsOld ? null : _albumLiked,
    };

    // Spotify plays its own queue first, so that is shown first; then ours; then the rest of the album or playlist
    public IReadOnlyList<QueueItem> Queue => [.. _upNext.Items.Where(q => q.Queued), .. Held.Items, .. _upNext.Items.Where(q => !q.Queued)];
    public string ContextName => _upNext.ContextName;
    public bool QueueIsSure => _upNext.Sure;

    // ---- upcoming songs ----

    /// <summary>Shuffle changes what comes next, whether it was switched here or in Spotify itself.</summary>
    void NoticeShuffle()
    {
        var now = State.Shuffle; if (now == null || now == _seenShuffle) return;
        bool first = _seenShuffle == null; _seenShuffle = now;
        if (!first && Auth.IsSignedIn) _ = AfterShuffleAsync();
    }

    async Task AfterShuffleAsync()
    {
        var before = string.Join('|', Queue.Select(q => q.Uri));
        await Task.Delay(700);
        await ReadQueueAsync();
        if (string.Join('|', Queue.Select(q => q.Uri)) != before) return;
        await Task.Delay(1500); // Spotify's server was still behind
        await ReadQueueAsync();
    }

    async Task ReadQueueAsync()
    {
        if (!Auth.IsSignedIn) return;
        int request = Interlocked.Increment(ref _queueRequest);
        _queueReadAt = DateTimeOffset.Now;
        try
        {
            if (!await _upNext.RefreshAsync(_contextUri, State.Shuffle == true, () => request == _queueRequest)) return;
            QueueChanged?.Invoke();
            if (await _likes.LearnComingAsync(Queue.Select(q => q.Uri))) QueueChanged?.Invoke(); // hearts for the first ones only, for the quota
        }
        catch (Exception ex) { Log.Write("queue: " + ex.Message); }
    }

    /// <summary>A playlist is on screen: make sure it isn't out of date (songs queued in Spotify don't announce themselves).</summary>
    // every 2 minutes at most: songs change the list anyway, and Spotify limits how many requests an app may make
    public void QueueWatched() { if (!_skipping && DateTimeOffset.Now - _queueReadAt > TimeSpan.FromMinutes(2)) _ = ReadQueueAsync(); }

    public Rejoin Rejoin { get; }
    bool QueuesEmpty(NowPlaying now) => Held.Items.Count == 0 && !_upNext.Items.Any(q => q.Queued) && !Held.HandedDuring(now);
    async Task TickQueuesAsync()
    {
        var now = State;
        if (!_skipping) Rejoin.Context(_contextUri);
        bool empty = QueuesEmpty(now); // before handing over, so the way back waits for the song handed over now
        if (Held.Items.Count > 0) await Held.TickAsync(now);
        if (Rejoin.Waiting && !_skipping) await Rejoin.TickAsync(now, empty);
    }

    /// <summary>Songs queued from SMP: held here, or (Spotify's queue chosen in Options) sent straight to Spotify.</summary>
    void Enqueue(IEnumerable<QueueItem> songs)
    {
        if (!Settings.Current.SpotifyQueue) { Held.Add(songs); return; }
        var list = songs.ToList();
        _ = Task.Run(async () => { foreach (var s in list) if (!await _api.QueueAsync(s.Uri)) { Log.Write("queue: Spotify didn't take \"" + s.Title + "\""); break; } await Task.Delay(900); await ReadQueueAsync(); });
    }
    /// <summary>Options: which queue songs go to. Moving to Spotify's queue sends the held songs there, in order.</summary>
    public async Task SetSpotifyQueueAsync(bool on)
    {
        Settings.Current.SpotifyQueue = on; Settings.Current.Save();
        if (!on) return;
        var all = Held.TakeAll(); int sent = 0;
        foreach (var s in all) { if (!await _api.QueueAsync(s.Uri)) break; sent++; }
        if (sent < all.Count) Held.Add(all.Skip(sent)); // Spotify wasn't there: the rest stay held
        Log.Write($"queue: {sent} of {all.Count} held songs moved to Spotify's queue");
        await Task.Delay(900); await ReadQueueAsync();
    }

    public Task MoveHeldAsync(int from, int to) { Held.Move(from, to); return Task.CompletedTask; }
    public Task RemoveHeldAsync(int index) { Held.Remove(index); return Task.CompletedTask; }

    public async Task PlayItemAsync(int index, string uri)
    {
        if (_skipping) return;
        _skipping = true;
        // Straight to the song, in one request: never by skipping, which would use up the songs queued before it.
        int held = Held.Items.Count, ahead = _upNext.Items.Count(q => q.Queued);
        try
        {
            var list = Queue; if (index < 0 || index >= list.Count || list[index].Uri != uri) index = list.ToList().FindIndex(q => q.Uri == uri);
            if (index < 0) { Log.Write("play song: it's no longer in the list"); return; }
            var song = list[index];
            if (!Auth.IsSignedIn && index > 0) { Log.Write("play song: needs signing in to jump to a song"); return; }
            var due = _upNext.Items.FirstOrDefault(q => !q.Queued); // the playlist's next song, to come back to
            if (song.Held)
            {
                int at = Held.Items.ToList().FindIndex(h => h.Uri == uri);
                if (ahead == 0) // the usual case: queue it in Spotify and move on once, so the playlist carries on after it
                {
                    if (!await Held.PlayNowAsync(at, State)) { Log.Write("play song: Spotify didn't take it"); return; }
                    await Task.Delay(400); await SkipOneAsync();
                    Log.Write("play song: queued in Spotify and moved on to it");
                }
                else // Spotify has songs of its own queued first: start it on its own, then come back to the playlist
                {
                    if (!await _upNext.PlayDirectAsync(uri)) return;
                    Held.Remove(at); Rejoin.Set(_contextUri, due);
                }
            }
            else if (index == 0) { await SkipOneAsync(); Log.Write("play song: the next one, by Next"); } // reaches it without using anything up
            else if (_upNext.InContext(uri)) { if (!await _upNext.PlayDirectAsync(uri)) return; Rejoin.Clear("a song of the playlist was chosen"); }
            else // queued in Spotify itself, further down: on its own, then back to the playlist
            {
                if (!await _upNext.PlayDirectAsync(uri)) return;
                Rejoin.Set(_contextUri, due);
                Log.Write("play song: it stays in Spotify's own queue (apps can't take songs out of it), so it will come again");
            }
        }
        finally { _skipping = false; }
        Log.Write("play song: now playing \"" + _mc.Title + "\"");
        await RefreshFromWebAsync(trackChanged: true);
    }

    /// <summary>Skips one song and waits until Spotify has really moved on, so several in a row don't get lost.</summary>
    async Task SkipOneAsync()
    {
        if (Remote) { await _api.NextAsync(); await Task.Delay(700); return; }
        string Now() => _mc.Title + "|" + _mc.Artist;
        var before = Now();
        await _mc.NextAsync();
        for (int i = 0; i < 30 && Now() == before; i++) await Task.Delay(50);
        await Task.Delay(120);
    }

    public async Task SignInAsync()
    {
        await Auth.SignInAsync();
        _upNext.Forget(); _likes.Forget();
        await RefreshFromWebAsync(trackChanged: true);
    }

    async Task RefreshFromWebAsync(bool trackChanged)
    {
        try { await RefreshFromWebCoreAsync(trackChanged); }
        catch (Exception ex) { Log.Write("web refresh: " + ex.Message); }
    }

    async Task RefreshFromWebCoreAsync(bool trackChanged)
    {
        if (!Auth.IsSignedIn) return;
        if (Remote) { if (trackChanged) SoonRemote(); return; } // PollRemoteAsync follows what plays elsewhere
        int gen = trackChanged ? Interlocked.Increment(ref _trackGeneration) : _trackGeneration;
        if (trackChanged) await Task.Delay(400); // let Spotify's server catch up with the local app
        if (gen != _trackGeneration) return;

        var p = await _api.GetPlayerAsync();
        bool Agrees() => p.Title == _mc.Title || _mc.Title == "" || Math.Abs((p.Duration - _mc.Clock.Duration).TotalSeconds) < 1.5; // titles can differ by language
        for (int n = 0; n < 2 && p != null && trackChanged && !Agrees(); n++) // Spotify's server still has the song before
        {
            await Task.Delay(900); if (gen != _trackGeneration) return;
            p = await _api.GetPlayerAsync();
        }
        if (gen != _trackGeneration) return;
        if (p != null)
        {
            _uriIsOld = !Agrees();
            _apiShuffle = p.Shuffle; _apiRepeat = p.Repeat;
            if (DateTimeOffset.Now > _volumeHoldUntil) _volume = p.Volume; // not while a change of ours is settling
            bool uriChanged = p.TrackUri != _trackUri, contextChanged = p.ContextUri != _contextUri;
            _trackUri = p.TrackUri; _contextUri = p.ContextUri;
            await NoticeAlbumAsync(p.AlbumUri);
            NoticeShuffle();
            if (uriChanged || trackChanged)
            {
                var uri = _trackUri; _liked = null;
                var liked = Likes.CanLike(uri) ? await _api.IsLikedAsync(uri!) : null;
                if (uri == _trackUri) _liked = liked; // not when yet another song has started
                if (liked is { } on) _likes.Set(uri!, on);
            }
            if (uriChanged || trackChanged || contextChanged) await ReadQueueAsync();
        }
        StateChanged?.Invoke();
    }

    // ---- commands ----
    public Task PlayPauseAsync() => Remote ? (State.IsPlaying ? PauseAsync() : PlayAsync()) : _mc.PlayPauseAsync();
    public async Task PlayAsync()
    {
        if (!_mc.HasSession && (!Auth.IsSignedIn || _api.WaitFor(System.Net.Http.HttpMethod.Put, "me/player/play") != null || !SpotifyLauncher.IsRunning))
        {
            // Spotify isn't open on this PC (or the Web API can't be asked just now): start it and play through Windows' media controls
            if (!SpotifyLauncher.IsRunning) { Log.Write("play: starting Spotify"); await SpotifyLauncher.StartAsync(); }
            for (int i = 0; i < 60 && !_mc.HasSession; i++) await Task.Delay(250);
            if (_mc.HasSession) { await _mc.PlayAsync(); return; }
        }
        if (Remote) { await _api.ResumeAsync(); SoonRemote(); } else await _mc.PlayAsync();
    }
    public async Task PauseAsync() { if (Remote) { await _api.PauseAsync(); SoonRemote(); } else await _mc.PauseAsync(); }
    public Task StopAsync() => PauseAsync(); // Spotify has no "stop"
    public async Task NextAsync()
    {
        if (await Rejoin.BeforeNextAsync(QueuesEmpty(State))) return; // the last queued song: back to the playlist
        if (await Held.BeforeNextAsync(State)) await Task.Delay(400); // so Spotify has it before the skip
        if (Remote) { await _api.NextAsync(); SoonRemote(); } else await _mc.NextAsync();
    }
    public async Task PreviousAsync() { if (Remote) { await _api.PreviousAsync(); SoonRemote(); } else await _mc.PreviousAsync(); }
    DateTimeOffset _remoteSeekAt;
    public async Task SeekAsync(TimeSpan to)
    {
        if (!Remote) { await _mc.SeekAsync(to); return; }
        if (_remote is { } r) { _remote = r with { Position = to }; _remoteAt = _remoteSeekAt = DateTimeOffset.Now; StateChanged?.Invoke(); } // the bar stays where it was put
        await _api.SeekAsync(to); SoonRemote();
    }

    public async Task SetShuffleAsync(bool on)
    {
        if (_mc.CanShuffle && await _mc.SetShuffleAsync(on)) return;
        if (await _api.SetShuffleAsync(on)) { _apiShuffle = on; NoticeShuffle(); StateChanged?.Invoke(); }
    }

    public async Task SetRepeatAsync(RepeatMode m)
    {
        if (_mc.CanRepeat && await _mc.SetRepeatAsync(m)) return;
        if (await _api.SetRepeatAsync(m)) { _apiRepeat = m; StateChanged?.Invoke(); }
    }

    /// <summary>Off → repeat all → repeat one → off, like Spotify's own button.</summary>
    public Task CycleRepeatAsync() => SetRepeatAsync(State.Repeat switch
    {
        RepeatMode.Off or null => RepeatMode.Context,
        RepeatMode.Context => RepeatMode.Track,
        _ => RepeatMode.Off,
    });

    public async Task<bool?> ToggleLikeAsync()
    {
        if (_uriIsOld || _liked is not { } was || !Likes.CanLike(_trackUri)) return null;
        return await SetLikedAsync(_trackUri!, !was) ? !was : null;
    }

    public bool? IsLiked(string uri) => _likes.Get(uri);

    public async Task<bool> SetLikedAsync(string uri, bool on)
    {
        if (!Likes.CanLike(uri)) return false;
        void Show(bool v) { _likes.Set(uri, v); if (uri == _trackUri) _liked = v; StateChanged?.Invoke(); QueueChanged?.Invoke(); }
        Show(on);
        bool ok = await _api.SetLikedAsync(uri, on);
        Log.Write($"{(on ? "like" : "remove like")}: {(ok ? "done" : "refused")}");
        if (!ok) Show(!on);
        return ok;
    }

    public async Task SetVolumeAsync(int percent)
    {
        int request = Interlocked.Increment(ref _volumeRequest);
        var before = _volume;
        _volume = percent; _volumeHoldUntil = DateTimeOffset.Now.AddSeconds(5);
        StateChanged?.Invoke();
        if (await _api.SetVolumeAsync(percent) || request != _volumeRequest) return;
        _volume = before; _volumeHoldUntil = default; // refused: show the real volume again
        StateChanged?.Invoke();
    }

    /// <summary>The address for "OPEN SPOTIFY": the song when it is one of Spotify's, else the app itself.</summary>
    internal static string LinkFor(string? uri) => uri != null && System.Text.RegularExpressions.Regex.IsMatch(uri, "^spotify:(track|episode):[A-Za-z0-9]+$") ? uri : "spotify:";
    public static void OpenOrGetSpotify(string? uri)
    {
        var to = SpotifyLauncher.Installed ? LinkFor(uri) : "https://www.spotify.com/download/windows/";
        if (Environment.GetEnvironmentVariable("SKINPLAYER_DATA") != null) { Log.Write("open spotify: would open " + to + " (not in a test folder)"); return; }
        try { Process.Start(new ProcessStartInfo(to) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("open spotify: " + ex.Message); }
    }

    public void Dispose() { _poll.Dispose(); _remotePoll.Dispose(); _heldTick.Dispose(); _mc.Dispose(); }
}
