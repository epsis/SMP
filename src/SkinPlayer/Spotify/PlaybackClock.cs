namespace SkinPlayer.Spotify;

/// <summary>
/// Decides what track position to show. Spotify only reports its position every few seconds, and right after a seek
/// the report can be out of date, so a local clock runs in between and reports only correct it when they really differ.
/// </summary>
public sealed class PlaybackClock(Action<string>? log = null)
{
    public sealed record Snapshot(TimeSpan Position, TimeSpan Duration, DateTimeOffset SampledAt, bool IsPlaying)
    {
        public TimeSpan Live(DateTimeOffset now)
        {
            if (!IsPlaying || SampledAt == default) return Position;
            var p = Position + (now - SampledAt);
            return Duration > TimeSpan.Zero && p > Duration ? Duration : p;
        }
    }

    static readonly TimeSpan
        Jitter = TimeSpan.FromSeconds(1),          // smaller differences than this are ignored
        SeekTolerance = TimeSpan.FromSeconds(1.5), // a report this close to the seek target means Spotify caught up
        StaleReport = TimeSpan.FromSeconds(10);    // a new report claiming to be older than this has a bad timestamp
    public static readonly TimeSpan SeekHold = TimeSpan.FromSeconds(5);
    static readonly TimeSpan OddLength = TimeSpan.FromSeconds(2); // another length without another track has to last this long to be believed

    readonly object _gate = new();
    volatile Snapshot _current = new(default, default, default, false); // swapped whole, so readers never see half an update
    DateTimeOffset? _seekAt, _lastSeek, _trackAt;
    (TimeSpan Length, DateTimeOffset Since)? _odd;

    public Snapshot Current => _current;

    public void Reset() { lock (_gate) { _seekAt = _lastSeek = _trackAt = null; _odd = null; _current = new(default, default, default, false); } }

    /// <summary>Play/pause: carry on from the position on screen, not from the last report.</summary>
    public void SetPlaying(bool playing, DateTimeOffset now)
    {
        lock (_gate)
            if (playing != _current.IsPlaying)
                _current = _current with { Position = _current.Live(now), SampledAt = now, IsPlaying = playing };
    }

    public void SeekTo(TimeSpan target, DateTimeOffset now)
    {
        lock (_gate) { _seekAt = _lastSeek = now; _trackAt = null; _current = _current with { Position = target, SampledAt = now }; }
    }

    /// <summary>Stop waiting for Spotify to confirm a seek: it was refused.</summary>
    public void ReleaseSeek() { lock (_gate) _seekAt = null; }
    /// <summary>Another track comes, or is here: the next reports may have another length.</summary>
    public void NewTrack(DateTimeOffset now) { lock (_gate) { _seekAt = _lastSeek = null; _odd = null; _trackAt = now; } }

    /// <param name="isNew">True when Spotify just sent this report, false when re-reading the last one.</param>
    public void Report(TimeSpan position, TimeSpan duration, DateTimeOffset updatedAt, DateTimeOffset now, bool isNew)
    {
        lock (_gate)
        {
            var cur = _current;
            if (updatedAt > now || (isNew && now - updatedAt > StaleReport)) updatedAt = now;
            var next = new Snapshot(position, duration, updatedAt, cur.IsPlaying);
            var shown = cur.Live(now); var reported = next.Live(now);
            var off = (reported - shown).Duration();

            // Spotify can report a wrong length for a moment, mostly after a seek, and not only until it has confirmed the seek.
            // Taking it would change the scale of the seek bar, so that it jumps. Real track changes call NewTrack.
            if (duration == cur.Duration) _odd = null;
            else if (cur.Duration > TimeSpan.Zero && !(_trackAt is { } t && now - t < SeekHold))
            {
                if (_odd?.Length != duration) _odd = (duration, now);
                if ((_lastSeek is { } at && now - at < SeekHold) || now - _odd.Value.Since < OddLength) return;
            }

            // Otherwise a different duration means a different track: take the report as it is.
            if (duration == cur.Duration && cur.SampledAt != default)
            {
                if (_seekAt is { } seekAt)
                {
                    if (off <= SeekTolerance) _seekAt = null;
                    else if (now - seekAt < SeekHold || updatedAt < seekAt)
                    {
                        log?.Invoke($"position: waiting for seek, showing {shown:m\\:ss\\.f}, ignored {reported:m\\:ss\\.f}");
                        return;
                    }
                }
                if (off < Jitter) return;
            }
            _seekAt = null; _odd = null;
            _current = next;
            log?.Invoke($"position: resync {shown:m\\:ss\\.f} -> {reported:m\\:ss\\.f}");
        }
    }
}
