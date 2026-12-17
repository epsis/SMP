using System.Collections.Concurrent;

namespace SkinPlayer.Spotify;

/// <summary>Remembers which songs are liked, so Spotify is only asked about songs it hasn't been asked about lately.</summary>
public sealed class Likes(SpotifyWebApi api)
{
    const int Batch = 40; // the most Spotify takes per question
    static readonly TimeSpan Fresh = TimeSpan.FromMinutes(30);
    bool Unknown(string uri) => !_known.TryGetValue(uri, out var k) || DateTimeOffset.Now - k.At > Fresh;

    /// <summary>For Up next: asks about the next 20 songs in one go, and not again until one of the next 5 is unknown (not once per song).</summary>
    public Task<bool> LearnComingAsync(IEnumerable<string> uris)
    {
        var next = uris.Where(CanLike).Take(20).ToList();
        return next.Take(5).Any(Unknown) ? LearnAsync(next) : Task.FromResult(false);
    }
    readonly ConcurrentDictionary<string, (bool On, DateTimeOffset At)> _known = [];

    /// <summary>Only songs can be liked: not podcasts, and not files from the user's own disk.</summary>
    public static bool CanLike(string? uri) => uri != null && uri.StartsWith("spotify:track:");

    public bool? Get(string? uri) => uri != null && _known.TryGetValue(uri, out var k) ? k.On : null;
    public void Set(string uri, bool on) => _known[uri] = (on, DateTimeOffset.Now);
    public void Forget() => _known.Clear();

    /// <summary>True when something was learned that changes what is shown.</summary>
    public async Task<bool> LearnAsync(IEnumerable<string> uris)
    {
        var asked = DateTimeOffset.Now; bool news = false;
        foreach (var some in uris.Where(CanLike).Distinct().Where(Unknown).ToList().Chunk(Batch))
        {
            if (await api.AreLikedAsync(some) is not { } liked) break;
            for (int i = 0; i < some.Length; i++)
            {
                if (_known.TryGetValue(some[i], out var k) && k.At > asked) continue; // the user clicked in the meantime
                news |= Get(some[i]) != liked[i]; Set(some[i], liked[i]);
            }
        }
        return news;
    }
}
