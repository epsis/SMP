using SkinPlayer.Skins;
using SkinPlayer.Spotify;

namespace SkinPlayer.Library;

/// <summary>
/// One player for skins and the skinless player: Spotify, or your own files played in SMP. Whichever plays is the one
/// the buttons, seek bar, title and visualisers follow.
///
/// The queue holds both. Spotify songs go to Spotify about 12 seconds before the song playing ends, as before. A file waits
/// until then: just before the Spotify song ends (under a second left) Spotify is paused and the file plays here. That loses
/// at most the song's last moment, and nothing of the next one: letting Spotify move on and stopping it at once would play
/// a blip of its next song. After the files, the next queued Spotify song plays (or, with none, Spotify's album or playlist
/// goes on with its next song). Files played from the Library carry on through their album, artist, genre or folder.
/// </summary>
public sealed class MixedPlayer : ISkinPlayer, IDisposable
{
    readonly ISkinPlayer _sp;
    readonly LocalPlayer _local = new();
    public LocalLibrary Library { get; }
    readonly System.Threading.Timer _tick;
    List<Song> _ctx = []; int _at; string _ctxName = "";
    /// <summary>How Spotify was left when a file started: still to come back (paused in a song, or at its end), or not playing.</summary>
    enum Left { Idle, Middle, End }
    Left _left;
    DateTimeOffset _paused; string? _endKey;
    public LocalPlayer Local => _local;
    public bool LocalActive => _local.Song != null;
    public ISkinPlayer Spotify => _sp;

    public MixedPlayer(ISkinPlayer spotify, LocalLibrary library)
    {
        _sp = spotify; Library = library;
        _sp.StateChanged += () => StateChanged?.Invoke();
        _sp.QueueChanged += () => QueueChanged?.Invoke();
        _local.Changed += () => StateChanged?.Invoke();
        _local.Ended += () => _ = AdvanceAsync();
        _local.NextPressed += () => _ = NextAsync();
        _local.PreviousPressed += () => _ = PreviousAsync();
        Visuals.AudioFeed.ListenToMe = () => LocalActive;
        _tick = new System.Threading.Timer(_ => _ = TickAsync(), null, 250, 250);
        _browser = new MixedBrowse(_sp.Browser, new LibraryBrowse(library, this));
        library.Changed += () => QueueChanged?.Invoke();
    }

    // ---- what is playing ----

    byte[]? _art; string _artOf = "";
    public NowPlaying State
    {
        get
        {
            var s = _local.Song; if (s == null) return _sp.State;
            if (_artOf != s.Art) { _artOf = s.Art; _art = LocalLibrary.ArtBytes(s.Art); }
            var sp = _sp.State;
            return new NowPlaying
            {
                SpotifyFound = true, IsPlaying = _local.IsPlaying, Title = s.Title, Artist = s.ShownArtist, Album = s.Album, AlbumArt = _art,
                Position = _local.Position, Duration = _local.Duration, PositionSampledAt = DateTimeOffset.Now, Shuffle = sp.Shuffle, Repeat = sp.Repeat,
                TrackUri = s.Uri, Rate = Equaliser.Rate, Liked = null, AlbumUri = null, AlbumLiked = null, Volume = _local.Volume, Device = "", Remote = false,
            };
        }
    }

    /// <summary>
    /// What plays next, in the order it will play. While a file plays: the queue, then the rest of its album (or folder…),
    /// then what Spotify goes on with afterwards. While Spotify plays: its own list, but with your files in the queue first
    /// when Spotify can't tell for sure which of its songs were queued (they're played next whatever Spotify does).
    /// </summary>
    public IReadOnlyList<QueueItem> Queue
    {
        get
        {
            var held = Held.Items; var sp = _sp.Queue;
            if (!LocalActive)
            {
                if (_sp.QueueIsSure || !held.Any(h => LocalLibrary.IsLocal(h.Uri))) return sp;
                return [.. held, .. sp.Where(q => !q.Held).Select(q => q with { Queued = false })];
            }
            bool spotifyQueued = held.Any(h => !LocalLibrary.IsLocal(h.Uri));
            var rest = spotifyQueued ? [] : _ctx.Skip(_at + 1).Take(100).Select(s => new QueueItem(s.Title, s.ShownArtist, s.Uri)).ToList();
            // Spotify carries on afterwards when it was playing before, or when one of its songs is queued
            var after = _left != Left.Idle || spotifyQueued ? sp.Where(q => !q.Held).Take(100).Select(q => q with { Queued = false }) : [];
            return [.. held, .. rest, .. after];
        }
    }
    public string ContextName => !LocalActive ? _sp.ContextName : _ctx.Count > _at + 1 && !Held.Items.Any(h => !LocalLibrary.IsLocal(h.Uri)) ? _ctxName : _left != Left.Idle || Held.Items.Count > 0 ? _sp.ContextName : _ctxName;
    public bool QueueIsSure => LocalActive || _sp.QueueIsSure;
    public bool IsSignedIn => _sp.IsSignedIn;
    public event Action? StateChanged;
    public event Action? QueueChanged;
    readonly IBrowse _browser;
    public IBrowse Browser => _browser;
    public HeldQueue Held => _sp.Held;

    // ---- starting files ----

    /// <summary>Plays songs from the Library (an album, a folder, search results…) from the one chosen, here.</summary>
    public void PlayLocal(IReadOnlyList<Song> songs, int at, string name)
    {
        _ctx = [.. songs]; _at = Math.Clamp(at, 0, songs.Count - 1); _ctxName = name;
        _ = StartAsync(_ctx[_at], LocalActive ? _left : _sp.State.IsPlaying ? Left.Middle : Left.Idle);
    }

    async Task StartAsync(Song song, Left left)
    {
        if (!LocalActive) _left = left;
        if (_sp.State.IsPlaying) { _paused = DateTimeOffset.Now; try { await _sp.PauseAsync(); } catch (Exception ex) { Log.Write("pause Spotify: " + ex.Message); } }
        _local.Play(song);
        QueueChanged?.Invoke();
    }

    /// <summary>The first queued song, when it is one of your files.</summary>
    Song? HeldFile() => Held.Items.FirstOrDefault() is { } q && LocalLibrary.IsLocal(q.Uri) ? Library.Find(q.Uri) ?? new Song { Path = LocalLibrary.PathOf(q.Uri) ?? "", Title = q.Title, Artist = q.Artist } : null;
    bool TakeHeldFile(out Song song)
    {
        song = HeldFile()!; if (song == null) return false;
        Held.Remove(0); _ctx = [song]; _at = 0; _ctxName = "Queue"; return true;
    }

    string? _lastKey; TimeSpan _lastLeft = TimeSpan.MaxValue; bool _ticking, _lastWaits;
    /// <summary>Spotify plays and a file is next in the queue: wait for the end of Spotify's song.</summary>
    async Task TickAsync()
    {
        if (_ticking) return; _ticking = true;
        try
        {
            var s = _sp.State;
            if (LocalActive)
            {
                // Spotify was started some other way (its app, a phone, Browse): it takes over
                if (s.IsPlaying && DateTimeOffset.Now - _paused > TimeSpan.FromSeconds(4)) { Log.Write("local: Spotify plays again, stopping the file"); _local.Stop(); _ctx = []; QueueChanged?.Invoke(); return; }
                // crossfade: the next file starts while this one fades out
                if (Equaliser.Fade is > 0 and var fade && _local.IsPlaying && _local.Duration.TotalSeconds > fade * 2 + 1 && (_local.Duration - _local.Position).TotalSeconds / Equaliser.Rate <= fade && (HeldFile() != null || (_at + 1 < _ctx.Count && Held.Items.Count == 0)))
                { Log.Write($"local: crossfade, {fade:0.0} s"); await AdvanceAsync(fade); }
                return;
            }
            var key = s.TrackUri + "|" + s.Title; var left = s.Duration - s.LivePosition;
            // a Spotify song was handed over during this one (it plays next), or songs queued in Spotify itself come first
            bool waits = Held.HandedDuring(s) || (_sp.QueueIsSure && _sp.Queue.FirstOrDefault() is { Queued: true, Held: false });
            var (lastKey, lastLeft, lastWaits) = (_lastKey, _lastLeft, _lastWaits); _lastKey = key; _lastLeft = s.Duration > TimeSpan.Zero ? left : TimeSpan.MaxValue; _lastWaits = waits;
            if (!s.IsPlaying || HeldFile() == null || waits) return;
            if (s.Duration > TimeSpan.Zero && left <= TimeSpan.FromMilliseconds(1000) && key != _endKey && TakeHeldFile(out var song))
            {
                _endKey = key; Log.Write($"local: Spotify's song ends, a queued file plays ({left.TotalSeconds:0.0} s left)"); await StartAsync(song, Left.End);
            }
            else if (lastKey != null && key != lastKey && !lastWaits && lastLeft < TimeSpan.FromSeconds(4) && lastKey != _endKey && TakeHeldFile(out var late))
            {
                // Spotify moved on before its song was seen ending (its clock runs a little ahead at times): stop the new song at
                // once, play the file, and come back to the new song from its start
                _endKey = lastKey; Log.Write("local: Spotify moved on before the end was seen; back to the start of its new song after the file");
                _paused = DateTimeOffset.Now; try { await _sp.PauseAsync(); await _sp.SeekAsync(TimeSpan.Zero); } catch (Exception ex) { Log.Write("pause Spotify: " + ex.Message); }
                await StartAsync(late, Left.Middle);
            }
        }
        catch (Exception ex) { Log.Write("mixed tick: " + ex.Message); }
        finally { _ticking = false; }
    }

    /// <summary>A file ended (or Next): the next file, or back to Spotify.</summary>
    async Task AdvanceAsync(double fade = 0)
    {
        if (TakeHeldFile(out var queued)) { _local.Play(queued, fade); QueueChanged?.Invoke(); return; }
        if (_at + 1 < _ctx.Count && Held.Items.Count == 0) { _at++; _local.Play(_ctx[_at], fade); QueueChanged?.Invoke(); return; }
        // back to Spotify: the next queued song, else Spotify's album or playlist carries on (unless it wasn't playing before)
        var left = _left; bool spotifyNext = Held.Items.Count > 0;
        _paused = DateTimeOffset.Now; _local.Pause(); // Spotify first, so its old song doesn't show for a moment
        try
        {
            if (spotifyNext || left == Left.End) await BackToSpotifyAsync(next: true);
            else if (left == Left.Middle) await BackToSpotifyAsync(next: false);
        }
        catch (Exception ex) { Log.Write("back to Spotify: " + ex.Message); }
        _local.Stop(); _ctx = []; _lastKey = null; QueueChanged?.Invoke();
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Back to Spotify after files: its next song (or the one it was in), always from 0:00, never the rest of where it stopped.
    /// Skipping a paused Spotify takes a moment to show, so playing waits for the new song (else the old one's last second plays).
    /// </summary>
    async Task BackToSpotifyAsync(bool next)
    {
        string Key() => _sp.State.TrackUri + "|" + _sp.State.Title;
        var before = Key(); bool moved = false;
        if (next)
        {
            await _sp.NextAsync();
            for (int i = 0; i < 25 && !(moved = Key() != before); i++) await Task.Delay(100);
        }
        if ((moved || !next) && _sp.State.LivePosition > TimeSpan.FromSeconds(1)) await _sp.SeekAsync(TimeSpan.Zero);
        if (!_sp.State.IsPlaying) await _sp.PlayAsync();
        await Task.Delay(700);
        if ((moved || !next) && _sp.State.LivePosition > TimeSpan.FromSeconds(3)) { Log.Write("back to Spotify: it went on from where it was, so from the start"); await _sp.SeekAsync(TimeSpan.Zero); }
        Log.Write($"back to Spotify: \"{_sp.State.Title}\" at {_sp.State.LivePosition.TotalSeconds:0.0} s");
    }

    // ---- the buttons ----

    public Task PlayAsync() { if (LocalActive) { _local.Resume(); return Task.CompletedTask; } return _sp.PlayAsync(); }
    public Task PauseAsync() { if (LocalActive) { _local.Pause(); return Task.CompletedTask; } return _sp.PauseAsync(); }
    public async Task NextAsync()
    {
        if (LocalActive) { await AdvanceAsync(); return; }
        if (_sp.Queue.FirstOrDefault() is not { Queued: true, Held: false } && TakeHeldFile(out var song)) { await StartAsync(song, Left.End); return; } // the song playing is skipped: coming back goes on after it
        await _sp.NextAsync();
    }
    public Task PreviousAsync()
    {
        if (!LocalActive) return _sp.PreviousAsync();
        if (_local.Position > TimeSpan.FromSeconds(3) || _at == 0) _local.Seek(TimeSpan.Zero); else { _at--; _local.Play(_ctx[_at]); QueueChanged?.Invoke(); }
        return Task.CompletedTask;
    }
    public Task SeekAsync(TimeSpan to) { if (LocalActive) { _local.Seek(to); return Task.CompletedTask; } return _sp.SeekAsync(to); }
    public Task SetShuffleAsync(bool on) => _sp.SetShuffleAsync(on);
    public Task SetRepeatAsync(RepeatMode mode) => _sp.SetRepeatAsync(mode);
    public Task SetVolumeAsync(int percent) { if (LocalActive) { _local.Volume = percent; return Task.CompletedTask; } return _sp.SetVolumeAsync(percent); }
    public async Task<bool?> ToggleLikeAsync() => LocalActive ? null : await _sp.ToggleLikeAsync();
    public bool? IsLiked(string uri) => LocalLibrary.IsLocal(uri) ? null : _sp.IsLiked(uri);
    public Task<bool> SetLikedAsync(string uri, bool on) => LocalLibrary.IsLocal(uri) ? Task.FromResult(false) : _sp.SetLikedAsync(uri, on);
    public Task<bool> SetAlbumLikedAsync(bool on) => LocalActive ? Task.FromResult(false) : _sp.SetAlbumLikedAsync(on);

    public async Task PlayItemAsync(int index, string uri)
    {
        if (LocalLibrary.IsLocal(uri))
        {
            int held = Held.Items.ToList().FindIndex(h => h.Uri == uri);
            if (held >= 0)
            {
                var q = Held.Items[held]; Held.Remove(held);
                var song = Library.Find(uri) ?? new Song { Path = LocalLibrary.PathOf(uri) ?? "", Title = q.Title, Artist = q.Artist };
                _ctx = [song]; _at = 0; _ctxName = "Queue";
                await StartAsync(song, LocalActive ? _left : _sp.State.IsPlaying ? Left.Middle : Left.Idle);
                return;
            }
            int i = _ctx.FindIndex(s => s.Uri == uri); if (i >= 0) { _at = i; _local.Play(_ctx[i]); QueueChanged?.Invoke(); }
            return;
        }
        if (LocalActive) { _local.Stop(); _ctx = []; _paused = DateTimeOffset.Now; } // a Spotify song chosen: Spotify takes over
        await _sp.PlayItemAsync(-1, uri);
        await Task.Delay(300); if (!_sp.State.IsPlaying) await _sp.PlayAsync();
    }
    public Task MoveHeldAsync(int from, int to) => _sp.MoveHeldAsync(from, to);
    public Task RemoveHeldAsync(int index) => _sp.RemoveHeldAsync(index);
    public void QueueWatched() => _sp.QueueWatched();
    public Task<IReadOnlyList<SpotifyWebApi.Device>> GetDevicesAsync() => _sp.GetDevicesAsync();
    public async Task TransferAsync(string id) { if (LocalActive) { _local.Stop(); _ctx = []; } await _sp.TransferAsync(id); }

    public void Dispose() { _tick.Dispose(); _local.Dispose(); }
}
