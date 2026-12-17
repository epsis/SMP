namespace SkinPlayer.Spotify;

/// <summary>
/// The upcoming songs, with the ones the user queued told apart from the ones that simply follow in the album or playlist.
/// Spotify's queue endpoint mixes them (queued ones first), so each list is compared with the songs of what is playing.
/// </summary>
public sealed class UpNext(SpotifyWebApi api, Likes likes)
{
    public sealed record Song(string Uri, string Title, string Artist)
    {
        // Spotify sometimes hands out another copy of the same recording, so title and artist count too
        public bool Is(QueueItem q) => Uri == q.Uri || (Title == q.Title && Artist == q.Artist);
    }
    /// <summary>An album or playlist. Songs is null when Spotify won't tell (other people's playlists, artists, radio).</summary>
    public sealed record Source(string Uri, string Name, IReadOnlyList<Song>? Songs, bool Complete);

    readonly Dictionary<string, (Source Source, DateTimeOffset Until)> _sources = [];
    (string? Uri, bool Shuffle, IReadOnlyList<QueueItem> Items)? _last;

    public IReadOnlyList<QueueItem> Items { get; private set; } = [];
    public string? ContextUri { get; private set; }
    public string ContextName { get; private set; } = "";
    /// <summary>True when every queued song is known to be marked, so the rest really does come from the context.</summary>
    public bool Sure { get; private set; }

    public void Forget() { _sources.Clear(); _last = null; }
    const int Longest = 100;

    /// <summary>Reads the queue again. False when Spotify didn't answer (the old list stays).</summary>
    public async Task<bool> RefreshAsync(string? contextUri, bool shuffle, Func<bool> stillWanted)
    {
        var queue = await api.GetQueueAsync();
        if (queue == null || !stillWanted()) return false;
        var source = contextUri == null ? null : await SourceAsync(contextUri, queue);
        if (!stillWanted()) return false;

        int? queued = source?.Songs is { } songs ? CountQueued(queue, songs, source.Complete, shuffle) : null;
        Sure = queued != null;
        if (queued == null && _last is { } l && l.Uri == contextUri && l.Shuffle == shuffle) queued = CountInserted(l.Items, queue);
        Items = [.. queue.Select((q, i) => q with { Queued = i < (queued ?? 0) })];
        // Spotify tells about 20; when the album or playlist is known and plays in order, the rest of it follows
        if (!shuffle && queued != null && source?.Songs is { } all && Items.LastOrDefault(q => !q.Queued) is { } last)
        {
            int at = -1; for (int i = 0; i < all.Count; i++) if (all[i].Is(last)) at = i; // the last one, should the list hold a song twice
            if (at >= 0) Items = [.. Items, .. all.Skip(at + 1).Take(Math.Max(0, Longest - Items.Count)).Select(s => new QueueItem(s.Title, s.Artist, s.Uri))];
        }
        ContextUri = contextUri; ContextName = source?.Name ?? "";
        _last = (contextUri, shuffle, Items);
        return true;
    }

    /// <summary>How many songs at the front were queued by the user; null when that can't be told.</summary>
    public static int? CountQueued(IReadOnlyList<QueueItem> queue, IReadOnlyList<Song> songs, bool complete, bool shuffle)
    {
        if (queue.Count == 0) return 0;
        if (!shuffle) // the rest must follow the list's own order (songs that can't be played are left out, so allow small gaps)
            for (int k = 0; k <= queue.Count - Math.Min(3, queue.Count); k++)
                for (int at = 0; at < songs.Count; at++)
                    if (songs[at].Is(queue[k]) && Follows(queue, k, songs, at)) return k;
        if (!complete) return null;
        int lead = 0; while (lead < queue.Count && !songs.Any(s => s.Is(queue[lead]))) lead++;
        return lead == queue.Count ? null : lead; // none of them belongs: probably Spotify's own suggestions after the end
    }

    static bool Follows(IReadOnlyList<QueueItem> queue, int k, IReadOnlyList<Song> songs, int at)
    {
        for (int i = k + 1; i < queue.Count; i++)
        {
            int next = -1;
            for (int skip = 1; skip <= 3 && next < 0; skip++)
                if (at + skip < songs.Count && songs[at + skip].Is(queue[i])) next = at + skip;
            if (next < 0 && at + 3 >= songs.Count - 1) return true; // past the end: repeats or suggestions follow
            if (next < 0) return false;
            at = next;
        }
        return true;
    }

    /// <summary>Without the list itself: whatever now stands in front of the songs that were coming up before was put there by the user.</summary>
    public static int? CountInserted(IReadOnlyList<QueueItem> before, IReadOnlyList<QueueItem> now)
    {
        var coming = before.Where(q => !q.Queued).Select(q => q.Uri).ToList();
        for (int s = 0; s < 6 && s + 3 <= coming.Count; s++)
            for (int j = 0; j + 3 <= now.Count; j++)
                if (now[j].Uri == coming[s] && now[j + 1].Uri == coming[s + 1] && now[j + 2].Uri == coming[s + 2]) return j;
        return null;
    }

    async Task<Source?> SourceAsync(string uri, IReadOnlyList<QueueItem> queue)
    {
        if (uri.Contains(":collection")) // Liked Songs can hold thousands, so only ask about the songs at hand
        {
            await likes.LearnAsync(queue.Select(q => q.Uri)); // only the ones not asked about lately
            bool told = queue.All(q => !Likes.CanLike(q.Uri) || likes.Get(q.Uri) != null);
            return new(uri, "Liked Songs", !told ? null : [.. queue.Where(q => likes.Get(q.Uri) == true).Select(q => new Song(q.Uri, q.Title, q.Artist))], true);
        }
        if (_sources.TryGetValue(uri, out var known) && DateTimeOffset.Now < known.Until) return known.Source;
        var source = await api.GetSourceAsync(uri);
        if (_sources.Count > 20) _sources.Clear();
        if (source != null) _sources[uri] = (source, DateTimeOffset.Now.AddMinutes(source.Songs == null ? 10 : 30));
        return source;
    }

    /// <summary>
    /// Plays an upcoming song. A song of the album or playlist is started there; a queued one can only be reached by
    /// skipping, as Spotify has no "jump to this one". <paramref name="next"/> skips one song.
    /// </summary>
    /// <summary>True when the song belongs to the album or playlist playing, so it can be started there and the rest follows.</summary>
    public bool InContext(string uri) =>
        ContextUri != null && (Items.Any(q => !q.Queued && q.Uri == uri) || (_sources.TryGetValue(ContextUri, out var s) && s.Source.Songs?.Any(x => x.Uri == uri) == true));

    /// <summary>
    /// Starts one song at once. Inside its album or playlist when it is part of it (Spotify keeps its own queue across that);
    /// otherwise on its own. Never by skipping: that would use up every queued song before it.
    /// </summary>
    public async Task<bool> PlayDirectAsync(string uri)
    {
        bool inside = InContext(uri) && (ContextUri!.StartsWith("spotify:album:") || ContextUri.StartsWith("spotify:playlist:"));
        bool ok = inside ? await api.PlayAsync(ContextUri!, uri) : await api.PlayUrisAsync([uri]);
        Log.Write($"play song: {(ok ? "started" : "Spotify refused it")} {(inside ? "in its " + ContextUri!.Split(':')[1] : "on its own")}");
        return ok;
    }
}
