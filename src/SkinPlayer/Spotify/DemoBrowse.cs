using System.Text.Json.Nodes;

namespace SkinPlayer.Spotify;

/// <summary>Made-up library and search results for tests and previews, so browsing never touches Spotify.</summary>
public sealed class DemoBrowse : IBrowse
{
    readonly Skins.DemoPlayer player;
    /// <summary>Pictures go the same way as real ones (through the app), but are made up here.</summary>
    public DemoBrowse(Skins.DemoPlayer player)
    {
        this.player = player; var art = player.State.AlbumArt!;
        Covers.Fetch = url => url.StartsWith("https://i.scdn.co/image/demo") ? Task.FromResult(art) : Task.FromException<byte[]>(new InvalidOperationException("no internet in tests"));
    }
    static readonly string Art = Covers.Address("https://i.scdn.co/image/demo1");
    public List<string> Done { get; } = []; // what was played and queued, for tests

    static JsonObject Song(string uri, string name, string sub, string? album = null, bool? liked = false) =>
        new() { ["kind"] = "track", ["uri"] = uri, ["name"] = name, ["sub"] = sub, ["art"] = Art, ["ms"] = 180000 + name.Length * 7000, ["liked"] = liked, ["album"] = album, ["albumName"] = "Demo Album", ["no"] = 1 };
    /// <summary>Albums saved in the pretend library (Like album).</summary>
    static readonly HashSet<string> SavedAlbums = ["spotify:album:a1", "spotify:album:a2", "spotify:album:a3", "spotify:album:a4", "spotify:album:s3"];
    static JsonObject Thing(string kind, string uri, string name, string sub, bool mine = false)
    {
        var o = new JsonObject { ["kind"] = kind, ["uri"] = uri, ["name"] = name, ["sub"] = sub, ["art"] = Art, ["mine"] = mine };
        if (kind == "album") o["liked"] = SavedAlbums.Contains(uri);
        return o;
    }
    static JsonObject Page(IEnumerable<JsonObject> all, string more, int size, string? context = null)
    {
        var list = all.ToList(); int at = int.TryParse(more, out var n) ? n : 0;
        var page = new JsonObject { ["items"] = new JsonArray([.. list.Skip(at).Take(size)]), ["more"] = at + size < list.Count ? (at + size).ToString() : null, ["total"] = list.Count };
        if (context != null) page["context"] = context; return page;
    }

    public async Task<JsonObject> AskAsync(JsonObject q)
    {
        await Task.Delay(120); // like a real request
        string S(string k) => q[k]?.ToString() ?? "";
        string more = S("more");
        switch (S("op"))
        {
            case "list":
                return S("what") switch
                {
                    "playlists" => Page([Thing("playlist", "spotify:playlist:mine1", "Road Trip", "Yours · 12 songs", true), Thing("playlist", "spotify:playlist:mine2", "Rainy Days", "Yours · 30 songs", true),
                        Thing("playlist", "spotify:playlist:other", "Someone's Mix", "By a friend · 40 songs")], more, 50),
                    "liked" => Page(Enumerable.Range(1, 64).Select(i => Song($"spotify:track:liked{i}", $"Liked Song {i}", "Demo Artist", liked: true)), more, 50, "liked"),
                    "albums" => Page(Enumerable.Range(1, 4).Select(i => Thing("album", $"spotify:album:a{i}", $"Demo Album {i}", $"Demo Artist · 200{i}")), more, 50),
                    "artists" => Page(Enumerable.Range(1, 3).Select(i => Thing("artist", $"spotify:artist:r{i}", $"Demo Artist {i}", "Artist")), more, 50),
                    "recent" => Page(Enumerable.Range(1, 6).Select(i => Song($"spotify:track:recent{i}", $"Recent Song {i}", "Demo Artist", "spotify:album:a1")), more, 50),
                    _ => new() { ["error"] = "unknown list" },
                };
            case "search":
            {
                var t = S("q").Trim(); var type = S("type");
                if (t == "") return new() { ["items"] = new JsonArray() };
                IEnumerable<JsonObject> found = type switch
                {
                    "album" => Enumerable.Range(1, 23).Select(i => Thing("album", $"spotify:album:s{i}", $"{t} Album {i}", "Someone · 2019")),
                    "artist" => Enumerable.Range(1, 7).Select(i => Thing("artist", $"spotify:artist:s{i}", $"{t} Artist {i}", "Artist")),
                    "playlist" => Enumerable.Range(1, 12).Select(i => Thing("playlist", $"spotify:playlist:s{i}", $"{t} Playlist {i}", "By someone · 25 songs")),
                    _ => Enumerable.Range(1, 26).Select(i => Song($"spotify:track:s{i}", $"{t} Song {i}", "Someone", "spotify:album:s1", liked: i % 5 == 0)),
                };
                return Page(found, more, 10);
            }
            case "open":
            {
                var uri = S("uri"); var kind = uri.Split(':').ElementAtOrDefault(1);
                if (kind == "album") { var p = Page(Enumerable.Range(1, 11).Select(i => Song($"{uri}-t{i}".Replace("album", "track"), $"Album Song {i}", "Demo Artist", uri)), more, 50, uri); p["head"] = Thing("album", uri, "Demo Album", "Demo Artist · 2004"); return p; }
                if (kind == "artist") { var p = Page(Enumerable.Range(1, 14).Select(i => Thing("album", $"spotify:album:ar{i}", $"Artist Album {i}", $"Demo Artist · {1990 + i}")), more, 10); p["head"] = Thing("artist", uri, "Demo Artist", "Artist"); return p; }
                if (uri == "spotify:playlist:other") return new() { ["head"] = Thing("playlist", uri, "Someone's Mix", "By a friend · 40 songs"), ["items"] = new JsonArray(), ["note"] = "Spotify doesn't let apps list the songs of this playlist, but you can play it as a whole." };
                { var p = Page(Enumerable.Range(1, 12).Select(i => Song($"spotify:track:{uri[17..]}-{i}", $"Playlist Song {i}", "Demo Artist", liked: i == 2)), more, 50, uri); p["head"] = Thing("playlist", uri, "Road Trip", "Yours · 12 songs", true); return p; }
            }
            case "play":
                Done.Add($"play {S("uri")} in {S("context")}" + (q["uris"] is JsonArray u ? $" ({u.Count} songs)" : ""));
                await player.PlayFromBrowseAsync(q["name"]?.ToString() ?? S("uri"), q["sub"]?.ToString() ?? "", S("uri"));
                return new() { ["ok"] = true };
            case "queue":
            {
                var uri = S("uri"); int n = uri.Contains(":album:") ? 11 : uri.Contains(":playlist:") ? 12 : 1;
                if (uri == "spotify:playlist:other") return new() { ["error"] = "Spotify doesn't list the songs of this playlist, so they can't be queued one by one." };
                Done.Add($"queue {uri} ({n} songs)");
                await player.QueueFromBrowseAsync(q["name"]?.ToString() ?? uri, uri, n);
                return new() { ["ok"] = true, ["n"] = n };
            }
            case "like":
                Done.Add($"like {S("uri")} {S("on")}");
                if (S("uri").StartsWith("spotify:album:")) { if (q["on"]?.GetValue<bool>() == true) SavedAlbums.Add(S("uri")); else SavedAlbums.Remove(S("uri")); }
                return new() { ["ok"] = true };
        }
        return new() { ["error"] = "unknown request" };
    }
}
