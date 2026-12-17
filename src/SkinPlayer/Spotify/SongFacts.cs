using System.Collections.Concurrent;
using System.Text.Json;

namespace SkinPlayer.Spotify;

/// <summary>
/// What is known about songs beyond title and artist (album, length, track number, whether it can be played), for the columns of
/// skins' playlists. Picked up from answers Spotify gives anyway; nothing is ever asked just for this.
/// </summary>
public static class SongFacts
{
    public sealed record Fact(string Album = "", long Ms = 0, int Track = 0, bool Playable = true);
    static readonly ConcurrentDictionary<string, Fact> Known = new();

    public static void Forget() => Known.Clear();
    public static Fact? Get(string uri) => Known.GetValueOrDefault(uri);

    public static void Learn(string uri, string album = "", long ms = 0, int track = 0, bool? playable = null)
    {
        if (uri == "") return;
        if (Known.Count > 20000) Known.Clear();
        Known.AddOrUpdate(uri, _ => new Fact(album, ms, track, playable ?? true),
            (_, f) => new Fact(album != "" ? album : f.Album, ms > 0 ? ms : f.Ms, track > 0 ? track : f.Track, playable ?? f.Playable));
    }

    /// <summary>A song or episode as Spotify describes it. <paramref name="album"/>: for the songs of an album, which don't name it.</summary>
    public static void Learn(JsonElement t, string album = "")
    {
        if (t.ValueKind != JsonValueKind.Object || Text(t, "uri") is not { Length: > 0 } uri) return;
        if (t.TryGetProperty("album", out var al) && Text(al, "name") is { Length: > 0 } name) album = name;
        else if (t.TryGetProperty("show", out var sh) && Text(sh, "name") is { Length: > 0 } show) album = show;
        // songs from someone's own disk inside a Spotify playlist can't be started by apps
        bool? playable = uri.StartsWith("spotify:local:") ? false : t.TryGetProperty("is_playable", out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : null;
        Learn(uri, album, Number(t, "duration_ms"), (int)Number(t, "track_number"), playable);
    }

    static string Text(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    static long Number(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}
