namespace SkinPlayer.Spotify;

public enum RepeatMode { Off, Context, Track }

/// <summary>Snapshot of what Spotify is doing, merged from Windows media controls and the Web API.</summary>
public sealed record NowPlaying
{
    public bool SpotifyFound { get; init; }
    public bool IsPlaying { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public byte[]? AlbumArt { get; init; }
    public TimeSpan Position { get; init; }
    public TimeSpan Duration { get; init; }
    public DateTimeOffset PositionSampledAt { get; init; }
    /// <summary>Play speed: your own files can play faster or slower.</summary>
    public double Rate { get; init; } = 1;
    public bool? Shuffle { get; init; }
    public RepeatMode? Repeat { get; init; }
    public string? TrackUri { get; init; }
    public bool? Liked { get; init; }
    /// <summary>The album of the song, and whether it is saved in the library ("Like album"); null when not known.</summary>
    public string? AlbumUri { get; init; }
    public bool? AlbumLiked { get; init; }
    public int? Volume { get; init; }
    /// <summary>Where it plays: empty for this PC's Spotify app.</summary>
    public string Device { get; init; } = "";
    /// <summary>Controlled through Spotify's servers, as the Spotify app on this PC isn't there: no sound here for visualisers.</summary>
    public bool Remote { get; init; }

    /// <summary>Position extrapolated to now while playing, so a seek bar moves smoothly between updates.</summary>
    public TimeSpan LivePosition
    {
        get
        {
            if (!IsPlaying || PositionSampledAt == default) return Position;
            var p = Position + (DateTimeOffset.Now - PositionSampledAt) * Rate;
            return Duration > TimeSpan.Zero && p > Duration ? Duration : p;
        }
    }
}

/// <summary>An upcoming song. Queued: the user put it in the queue, it isn't just the next one of the album or playlist.</summary>
public sealed record QueueItem(string Title, string Artist, string Uri, bool Queued = false)
{
    /// <summary>Queued from SMP and still held by it (see <see cref="HeldQueue"/>): it can be moved or taken out.</summary>
    public bool Held { get; init; }
}
