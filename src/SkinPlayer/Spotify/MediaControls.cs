using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace SkinPlayer.Spotify;

/// <summary>
/// Talks to the Spotify desktop app through Windows' system media controls (the same thing the
/// volume flyout uses). Fast, local, no sign-in. Gives title/artist/album/art, play state, position.
/// </summary>
public sealed class MediaControls : IDisposable
{
    GlobalSystemMediaTransportControlsSessionManager? _manager;
    GlobalSystemMediaTransportControlsSession? _session;

    public event Action? Changed;
    public event Action? TrackChanged;

    public bool HasSession => _session != null;
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public string Album { get; private set; } = "";
    public byte[]? AlbumArt { get; private set; }
    public PlaybackClock.Snapshot Clock => _clock.Current;
    public bool IsPlaying => Clock.IsPlaying;
    public bool? Shuffle { get; private set; }
    public RepeatMode? Repeat { get; private set; }
    public bool CanShuffle { get; private set; }
    public bool CanRepeat { get; private set; }

    readonly PlaybackClock _clock = new(Log.Write);
    int _seekRequest;
    string? _loggedRepeat;

    public async Task StartAsync()
    {
        _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        _manager.SessionsChanged += (_, _) => _ = AttachAsync();
        await AttachAsync();
    }

    static bool IsSpotify(GlobalSystemMediaTransportControlsSession s) =>
        s.SourceAppUserModelId.Contains("spotify", StringComparison.OrdinalIgnoreCase);

    async Task AttachAsync()
    {
        var found = _manager?.GetSessions().FirstOrDefault(IsSpotify);
        if (found?.SourceAppUserModelId == _session?.SourceAppUserModelId && found != null) return;

        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnMedia;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnTimeline;
        }
        _session = found;
        if (_session == null) { Title = Artist = Album = ""; AlbumArt = null; _clock.Reset(); Changed?.Invoke(); return; }

        _session.MediaPropertiesChanged += OnMedia;
        _session.PlaybackInfoChanged += OnPlayback;
        _session.TimelinePropertiesChanged += OnTimeline;
        ReadPlayback(); ReadTimeline();
        await ReadMediaAsync();
    }

    void OnMedia(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => _ = ReadMediaAsync();
    void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) { ReadPlayback(); Changed?.Invoke(); }
    void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e) { ReadTimeline(isNew: true); Changed?.Invoke(); }

    async Task ReadMediaAsync()
    {
        var s = _session; if (s == null) return;
        try
        {
            var p = await s.TryGetMediaPropertiesAsync();
            bool newTrack = p.Title != Title || p.Artist != Artist;
            if (newTrack) { _clock.NewTrack(DateTimeOffset.Now); ReadTimeline(); }
            Title = p.Title ?? ""; Artist = p.Artist ?? ""; Album = p.AlbumTitle ?? "";
            AlbumArt = p.Thumbnail != null ? await ReadAllAsync(p.Thumbnail) : null;
            Changed?.Invoke();
            if (newTrack) TrackChanged?.Invoke();
        }
        catch (Exception ex) { Log.Write("media properties: " + ex.Message); }
    }

    static async Task<byte[]> ReadAllAsync(IRandomAccessStreamReference r)
    {
        using var stream = await r.OpenReadAsync();
        using var net = stream.AsStreamForRead();
        using var ms = new MemoryStream();
        await net.CopyToAsync(ms);
        return ms.ToArray();
    }

    void ReadPlayback()
    {
        var info = _session?.GetPlaybackInfo(); if (info == null) return;
        _clock.SetPlaying(info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, DateTimeOffset.Now);
        CanShuffle = info.Controls.IsShuffleEnabled;
        CanRepeat = info.Controls.IsRepeatEnabled;
        var repeat = $"{info.AutoRepeatMode?.ToString() ?? "not reported"} (can change: {CanRepeat})";
        if (repeat != _loggedRepeat) { _loggedRepeat = repeat; Log.Write("windows repeat mode: " + repeat); }
        Shuffle = info.IsShuffleActive;
        Repeat = info.AutoRepeatMode switch
        {
            MediaPlaybackAutoRepeatMode.None => RepeatMode.Off,
            MediaPlaybackAutoRepeatMode.List => RepeatMode.Context,
            MediaPlaybackAutoRepeatMode.Track => RepeatMode.Track,
            _ => null
        };
    }

    void ReadTimeline(bool isNew = false)
    {
        var t = _session?.GetTimelineProperties(); if (t == null) return;
        _clock.Report(t.Position, t.EndTime - t.StartTime, t.LastUpdatedTime, DateTimeOffset.Now, isNew);
    }

    public Task<bool> PlayPauseAsync() => Do(s => s.TryTogglePlayPauseAsync());
    public Task<bool> PlayAsync() => Do(s => s.TryPlayAsync());
    public Task<bool> PauseAsync() => Do(s => s.TryPauseAsync());
    public Task<bool> NextAsync() { _clock.NewTrack(DateTimeOffset.Now); return Do(s => s.TrySkipNextAsync()); }
    public Task<bool> PreviousAsync() { _clock.NewTrack(DateTimeOffset.Now); return Do(s => s.TrySkipPreviousAsync()); }

    public async Task<bool> SeekAsync(TimeSpan to)
    {
        if (_session == null) return false;
        int request = Interlocked.Increment(ref _seekRequest);
        _clock.SeekTo(to, DateTimeOffset.Now);
        Changed?.Invoke();

        bool ok = await Do(s => s.TryChangePlaybackPositionAsync(to.Ticks));
        if (ok) await Task.Delay(PlaybackClock.SeekHold);
        else Log.Write("seek was refused by Spotify");
        if (request != _seekRequest) return ok; // a newer seek took over
        if (!ok) _clock.ReleaseSeek();
        ReadTimeline(); Changed?.Invoke(); // pick up any report that was ignored while waiting
        return ok;
    }

    public Task<bool> SetShuffleAsync(bool on) => Do(s => s.TryChangeShuffleActiveAsync(on));
    public Task<bool> SetRepeatAsync(RepeatMode m) => Do(s => s.TryChangeAutoRepeatModeAsync(m switch
    {
        RepeatMode.Track => MediaPlaybackAutoRepeatMode.Track,
        RepeatMode.Context => MediaPlaybackAutoRepeatMode.List,
        _ => MediaPlaybackAutoRepeatMode.None
    }));

    async Task<bool> Do(Func<GlobalSystemMediaTransportControlsSession, Windows.Foundation.IAsyncOperation<bool>> op)
    {
        var s = _session; if (s == null) return false;
        try { return await op(s); } catch (Exception ex) { Log.Write("media control: " + ex.Message); return false; }
    }

    public void Dispose() { _session = null; _manager = null; }
}
