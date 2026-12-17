namespace SkinPlayer.Spotify;

/// <summary>
/// After a song was started on its own (which makes Spotify leave the album or playlist), brings playback back into that
/// album or playlist, at the song that was due next, once the queued songs have played. Spotify can't queue a whole playlist,
/// so the song due next is queued about 12 s before the end; as soon as it starts, playback moves into its playlist at the same
/// place (a moment's hiccup), and the rest of the playlist follows as before. Next pressed on the last queued song goes there
/// at once. Forgotten when the user starts something else.
/// </summary>
public sealed class Rejoin(Func<string, Task<bool>> queue, Func<string, string?, TimeSpan, Task<bool>> playIn)
{
    sealed record Target(string Context, string? Song, string Title);
    Target? _to; bool _queued, _left;
    readonly object _lock = new();

    public bool Waiting => _to != null;
    public string Describe => _to is { } t ? $"back to {t.Context} at \"{t.Title}\"" + (_queued ? " (queued)" : "") : "nothing";

    /// <summary>Remembers where to come back to. <paramref name="next"/> is the song of the playlist that was due next (null: its start).</summary>
    public void Set(string? context, QueueItem? next)
    {
        lock (_lock) { _to = context != null && (context.StartsWith("spotify:album:") || context.StartsWith("spotify:playlist:")) ? new(context, next?.Uri, next?.Title ?? "") : null; _queued = false; _left = false; }
        Log.Write("rejoin: " + Describe);
    }
    public void Clear(string why) { lock (_lock) { if (_to == null) return; _to = null; } Log.Write("rejoin: forgotten (" + why + ")"); }

    /// <summary>What Spotify says is playing from: once it has left the playlist, a playlist again means the user chose something.</summary>
    public void Context(string? now)
    {
        if (_to == null) return;
        if (now == null) _left = true; else if (_left) Clear("something else was started");
    }

    /// <param name="queuesEmpty">Nothing left in SMP's queue or Spotify's own, and nothing handed over during this song.</param>
    public async Task TickAsync(NowPlaying now, bool queuesEmpty)
    {
        var t = _to; if (t == null || string.IsNullOrEmpty(now.TrackUri)) return;
        if (_queued && t.Song != null && (now.TrackUri == t.Song || (t.Title != "" && now.Title == t.Title)))
        {
            Clear("arrived"); // first, so a slow answer can't do it twice
            bool ok = await playIn(t.Context, t.Song, now.LivePosition);
            Log.Write("rejoin: " + (ok ? "back in the playlist" : "Spotify refused, playing on without it"));
            return;
        }
        if (_queued || !queuesEmpty || !now.IsPlaying || now.Duration <= TimeSpan.Zero) return;
        var left = now.Duration - now.LivePosition;
        if (left > HeldQueue.Lead || left <= TimeSpan.Zero) return;
        if (t.Song == null) { Clear("going back"); await playIn(t.Context, null, TimeSpan.Zero); return; } // no song known: its start, at the end of this one
        _queued = await queue(t.Song);
        Log.Write("rejoin: " + (_queued ? $"queued \"{t.Title}\" to come back" : "couldn't queue the way back yet"));
    }

    /// <summary>Next on the last queued song: straight back into the playlist. True when that was done instead of Next.</summary>
    public async Task<bool> BeforeNextAsync(bool queuesEmpty)
    {
        var t = _to; if (t == null || _queued || !queuesEmpty) return false;
        Clear("Next pressed");
        return await playIn(t.Context, t.Song, TimeSpan.Zero);
    }
}
