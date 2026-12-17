using System.Text.Json;

namespace SkinPlayer.Spotify;

/// <summary>
/// Songs queued from SMP. Spotify's queue can't be reordered or edited by apps, so these are kept here, where they can be
/// dragged into another order or taken out, and handed to Spotify one at a time: when the song playing has about 12 seconds
/// left, or at once when Next is pressed. Each song playing hands over at most one, so a song is never queued twice. If Spotify
/// doesn't take it (closed, no device, offline), it stays here and is tried again later. The list is kept across restarts.
/// </summary>
public sealed class HeldQueue
{
    readonly Func<string, Task<bool>> _send;
    readonly Func<bool> _spotifyHasQueue;
    readonly string? _file;
    readonly object _lock = new();
    List<QueueItem> _items = [];
    string? _handedDuring; // the song that was playing when one was last handed over
    DateTimeOffset _handedAt;
    bool _busy;
    DateTimeOffset _retryAfter;
    public static readonly TimeSpan Lead = TimeSpan.FromSeconds(12);

    public event Action? Changed;

    /// <param name="spotifyHasQueue">True while songs queued in Spotify itself are still to come: they play first, so ours wait.</param>
    public HeldQueue(Func<string, Task<bool>> send, Func<bool> spotifyHasQueue, string? file)
    {
        _send = send; _spotifyHasQueue = spotifyHasQueue; _file = file;
        try { if (file != null && File.Exists(file)) _items = (JsonSerializer.Deserialize<List<Saved>>(File.ReadAllText(file)) ?? []).Select(s => { SongFacts.Learn(s.Uri, s.Album ?? "", s.Ms, s.Track); return new QueueItem(s.Title, s.Artist, s.Uri, true) { Held = true }; }).ToList(); }
        catch (Exception ex) { Log.Write("held queue: " + ex.Message); }
    }

    sealed record Saved(string Title, string Artist, string Uri, string? Album = null, long Ms = 0, int Track = 0);

    public IReadOnlyList<QueueItem> Items { get { lock (_lock) return [.. _items]; } }

    public void Add(IEnumerable<QueueItem> songs)
    {
        lock (_lock) _items.AddRange(songs.Where(s => s.Uri.StartsWith("spotify:track:") || s.Uri.StartsWith("spotify:episode:") || Library.LocalLibrary.IsLocal(s.Uri)).Select(s => s with { Queued = true, Held = true }));
        Save();
    }

    public bool Move(int from, int to)
    {
        lock (_lock)
        {
            if (from < 0 || from >= _items.Count || to < 0 || to >= _items.Count || from == to) return false;
            var s = _items[from]; _items.RemoveAt(from); _items.Insert(to, s);
        }
        Save(); return true;
    }

    public bool Remove(int index)
    {
        lock (_lock) { if (index < 0 || index >= _items.Count) return false; _items.RemoveAt(index); }
        Save(); return true;
    }

    /// <summary>Called every second or so: hands the first song over when the one playing is nearly done.</summary>
    public Task TickAsync(NowPlaying now)
    {
        if (!now.IsPlaying || now.Duration <= TimeSpan.Zero || string.IsNullOrEmpty(now.TrackUri)) return Task.CompletedTask;
        var left = now.Duration - now.LivePosition;
        return left <= Lead && left > TimeSpan.Zero && !_spotifyHasQueue() ? HandOverAsync(now) : Task.CompletedTask;
    }

    /// <summary>True when one was handed over while this song plays (so Spotify's queue isn't really empty yet).</summary>
    public bool HandedDuring(NowPlaying now) => _handedDuring != null && Key(now) == _handedDuring;
    List<QueueItem>? _cleared;
    /// <summary>Spotify was disconnected: its songs go, your own files stay.</summary>
    public void ForgetSpotify() { lock (_lock) { _items = [.. _items.Where(i => Library.LocalLibrary.IsLocal(i.Uri))]; _cleared = null; } Save(); }
    /// <summary>"Remove all": takes every song out, keeping them for Undo. The number taken out.</summary>
    public int Clear() { List<QueueItem> all; lock (_lock) { all = _items; _items = []; _cleared = all; } Save(); Log.Write($"held queue: removed all ({all.Count})"); return all.Count; }
    /// <summary>Puts back what "Remove all" took out, before anything added since.</summary>
    public bool UndoClear() { List<QueueItem>? back; lock (_lock) { back = _cleared; _cleared = null; if (back == null) return false; _items.InsertRange(0, back); } Save(); Log.Write("held queue: put back " + back.Count); return true; }

    /// <summary>Takes every song out (when switching to Spotify's own queue).</summary>
    public List<QueueItem> TakeAll() { List<QueueItem> all; lock (_lock) { all = _items; _items = []; } Save(); return all; }

    /// <summary>Before Next: hand the first song over now, so it is the one that comes. True when one was handed over.</summary>
    public Task<bool> BeforeNextAsync(NowPlaying now) => _spotifyHasQueue() ? Task.FromResult(false) : HandOverAsync(now);

    /// <summary>A held song chosen to play now: it goes first and is handed over at once, whatever was handed before.</summary>
    public async Task<bool> PlayNowAsync(int index, NowPlaying now)
    {
        lock (_lock) { if (index < 0 || index >= _items.Count) return false; var s = _items[index]; _items.RemoveAt(index); _items.Insert(0, s); _handedDuring = null; }
        Save(); return await HandOverAsync(now);
    }

    async Task<bool> HandOverAsync(NowPlaying now)
    {
        var key = Key(now);
        QueueItem first;
        lock (_lock)
        {
            if (_busy || _items.Count == 0 || DateTimeOffset.Now < _retryAfter) return false;
            if (Library.LocalLibrary.IsLocal(_items[0].Uri)) return false; // your own file is next: SMP plays it when this song ends (MixedPlayer)
            if (key == _handedDuring && DateTimeOffset.Now - _handedAt < now.Duration) return false; // one per song (a repeated song may hand over again)
            _busy = true; first = _items[0];
        }
        try
        {
            bool ok = await _send(first.Uri);
            lock (_lock)
            {
                if (ok) { _handedDuring = key; _handedAt = DateTimeOffset.Now; if (_items.Count > 0 && ReferenceEquals(_items[0], first)) _items.RemoveAt(0); else _items.Remove(first); }
                else _retryAfter = DateTimeOffset.Now.AddSeconds(5); // Spotify closed or busy: keep it, try again soon
            }
            Log.Write(ok ? $"held queue: handed \"{first.Title}\" to Spotify" : $"held queue: Spotify didn't take \"{first.Title}\", keeping it");
            if (ok) Save();
            return ok;
        }
        finally { lock (_lock) _busy = false; }
    }

    static string Key(NowPlaying n) => (n.TrackUri ?? "") + "|" + n.Title + "|" + n.Artist;

    void Save()
    {
        try { if (_file != null) File.WriteAllText(_file, JsonSerializer.Serialize(Items.Select(i => SongFacts.Get(i.Uri) is { } f ? new Saved(i.Title, i.Artist, i.Uri, f.Album, f.Ms, f.Track) : new Saved(i.Title, i.Artist, i.Uri)))); }
        catch (Exception ex) { Log.Write("held queue: " + ex.Message); }
        Changed?.Invoke();
    }
}
