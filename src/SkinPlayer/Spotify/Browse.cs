using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SkinPlayer.Spotify;

/// <summary>
/// What the browse pages (Engine\browse.html, in its own window or inside a skin's playlist) ask for. A request is a JSON object
/// with "op" and a few values; the answer is a JSON object with "items" (and "more" for the next page), or "error".
/// Items look alike whatever they are: kind (track, album, artist, playlist), uri, name, sub, art, and for songs ms and liked.
/// </summary>
public interface IBrowse
{
    Task<JsonObject> AskAsync(JsonObject request);
}

/// <summary>Browsing Spotify through its Web API, as it is since February 2026 (Personal tier): answers are kept for a while, as there are quotas.</summary>
public sealed class SpotifyBrowse(SpotifyWebApi api, Func<bool> signedIn, Action played, Action<IEnumerable<QueueItem>> hold) : IBrowse
{
    readonly Dictionary<string, (DateTime At, string Body)> _cache = [];
    string? _me;
    const int Page = 50, SearchPage = 10, ArtistPage = 10;

    public async Task<JsonObject> AskAsync(JsonObject q)
    {
        if (!signedIn()) return Error("Link Spotify in Options > Account to browse it. Your own music is under Local.");
        string S(string k) => q[k]?.ToString() ?? "";
        bool fresh = q["fresh"]?.GetValue<bool>() == true;
        try
        {
            switch (S("op"))
            {
                case "list": return await ListAsync(S("what"), S("more"), fresh);
                case "search": return await SearchAsync(S("q"), S("type"), S("more"));
                case "open": return await OpenAsync(S("uri"), S("more"), fresh);
                case "play": return await PlayAsync(q);
                case "queue": return await QueueAsync(q);
                case "like":
                {
                    bool on = q["on"]?.GetValue<bool>() == true, album = S("uri").StartsWith("spotify:album:");
                    if (!await api.SetLikedAsync(S("uri"), on)) return Error(album ? "Spotify didn't take that." : "Spotify didn't take the like.");
                    foreach (var k in _cache.Keys.Where(k => k.StartsWith("liked:") || (album && k.StartsWith("me/albums"))).ToList()) _cache.Remove(k); // so pages show it
                    AlbumLiked?.Invoke(S("uri"), on);
                    return Ok();
                }
                default: return Error("unknown request");
            }
        }
        catch (Exception ex) { Log.Write("browse: " + ex.Message); return Error("Something went wrong talking to Spotify."); }
    }

    /// <summary>An album was saved to the library or taken out, from Browse.</summary>
    public event Action<string, bool>? AlbumLiked;
    static JsonObject Ok() => new() { ["ok"] = true };
    static JsonObject Error(string why) => new() { ["error"] = why };

    /// <summary>A GET, from the cache when it's recent enough. Null when Spotify said no; Status says why.</summary>
    async Task<JsonElement?> GetAsync(string path, TimeSpan keep, bool fresh = false)
    {
        if (!fresh && _cache.TryGetValue(path, out var c) && (DateTime.UtcNow - c.At < keep || api.WaitFor(HttpMethod.Get, path) != null)) return JsonDocument.Parse(c.Body).RootElement; // while Spotify makes us wait, older is better than nothing
        LastPath = path; var (status, body) = await api.CallAsync(HttpMethod.Get, path); LastStatus = status;
        if (status != 200 || body == "") return null;
        if (_cache.Count > 400) _cache.Clear();
        _cache[path] = (DateTime.UtcNow, body); return JsonDocument.Parse(body).RootElement;
    }
    int LastStatus; string LastPath = "me";
    static readonly TimeSpan Short = TimeSpan.FromSeconds(60), Long = TimeSpan.FromMinutes(15);

    async Task<string> MeAsync() => _me ??= (await GetAsync("me", TimeSpan.FromDays(1)))?.GetProperty("id").GetString() ?? "";

    /// <summary>Spotify has made SMP wait: say until when, and what still works.</summary>
    string? Waiting(HttpMethod m, string path) => api.WaitFor(m, path) is { } t
        ? $"Spotify limits how many requests an app may make, and has asked SMP to wait until {WebUsage.Clock(t)} before asking for this again. It comes back then by itself. Your own music still works, and so do play, pause and skip when Spotify is open on this PC."
        : null;
    JsonObject Failed(string what) => Error(Waiting(HttpMethod.Get, LastPath) ?? LastStatus switch
    {
        0 => "No answer from Spotify (offline, or too many requests for a moment).",
        401 or 403 => $"Spotify won't share {what}. Signing out and in again from the main window may help.",
        404 => $"Spotify doesn't let apps see {what}.",
        429 => "Spotify asks to slow down for a moment.",
        _ => $"Spotify couldn't give {what} ({LastStatus}).",
    });

    async Task<JsonObject> ListAsync(string what, string more, bool fresh)
    {
        int at = int.TryParse(more, out var n) ? n : 0;
        switch (what)
        {
            case "playlists":
            {
                var me = await MeAsync();
                var r = await GetAsync($"me/playlists?limit={Page}&offset={at}", Short, fresh); if (r is not { } p) return Failed("your playlists");
                return Paged(p, at, Page, i => Playlist(i, me));
            }
            case "liked":
            {
                var r = await GetAsync($"me/tracks?limit={Page}&offset={at}", Short, fresh); if (r is not { } p) return Failed("your liked songs");
                var page = Paged(p, at, Page, i => Track(i.GetProperty("track"), liked: true)); page["context"] = "liked"; return page;
            }
            case "albums":
            {
                var r = await GetAsync($"me/albums?limit={Page}&offset={at}", Short, fresh); if (r is not { } p) return Failed("your saved albums");
                return Paged(p, at, Page, i => { var a = Album(i.GetProperty("album")); a["liked"] = true; return a; });
            }
            case "artists":
            {
                var r = await GetAsync("me/following?type=artist&limit=50" + (more != "" ? "&after=" + Uri.EscapeDataString(more) : ""), Short, fresh); if (r is not { } p) return Failed("the artists you follow");
                var a = p.GetProperty("artists"); var items = new JsonArray(); string? last = null;
                foreach (var i in a.GetProperty("items").EnumerateArray()) { items.Add(Artist(i)); last = Text(i, "id"); }
                return new() { ["items"] = items, ["more"] = Text(a, "next") != "" ? last : null };
            }
            case "recent":
            {
                var r = await GetAsync("me/player/recently-played?limit=50", Short, fresh); if (r is not { } p) return Failed("what you played recently");
                var items = new JsonArray(); var seen = new HashSet<string>();
                foreach (var i in p.GetProperty("items").EnumerateArray())
                {
                    var t = Track(i.GetProperty("track")); if (!seen.Add(t["uri"]!.ToString())) continue;
                    if (i.TryGetProperty("context", out var c) && c.ValueKind == JsonValueKind.Object && Text(c, "uri") is { Length: > 0 } cu && !cu.Contains(":collection")) t["ctx"] = cu;
                    items.Add(t);
                }
                await MarkLikedAsync(items); return new() { ["items"] = items };
            }
        }
        return Error("unknown list");
    }

    async Task<JsonObject> SearchAsync(string text, string type, string more)
    {
        text = text.Trim(); if (text == "") return new() { ["items"] = new JsonArray() };
        if (type is not ("track" or "album" or "artist" or "playlist")) type = "track";
        int at = int.TryParse(more, out var n) ? n : 0; if (at + SearchPage > 1000) return new() { ["items"] = new JsonArray() };
        var r = await GetAsync($"search?q={Uri.EscapeDataString(text)}&type={type}&limit={SearchPage}&offset={at}", Long); if (r is not { } p) return Failed("search results");
        var me = type == "playlist" ? await MeAsync() : "";
        var page = Paged(p.GetProperty(type + "s"), at, SearchPage, i => type switch { "album" => Album(i), "artist" => Artist(i), "playlist" => Playlist(i, me), _ => Track(i) });
        if (type is "track" or "album") await MarkLikedAsync((JsonArray)page["items"]!);
        return page;
    }

    async Task<JsonObject> OpenAsync(string uri, string more, bool fresh)
    {
        if (uri.Split(':') is not ["spotify", var kind, var id]) return Error("can't open that");
        int at = int.TryParse(more, out var n) ? n : 0;
        switch (kind)
        {
            case "album":
            {
                var head = await GetAsync($"albums/{id}", Long); if (head is not { } h) return Failed("this album");
                var r = await GetAsync($"albums/{id}/tracks?limit={Page}&offset={at}", Long); if (r is not { } p) return Failed("this album's songs");
                var art = Art(h); var page = Paged(p, at, Page, i => { var t = Track(i, album: Text(h, "name")); t["art"] = art; return t; });
                var hd = Album(h); var items = (JsonArray)page["items"]!; items.Add(hd); await MarkLikedAsync(items); items.Remove(hd); // one ask for songs and album
                page["head"] = hd; page["context"] = uri; return page;
            }
            case "artist":
            {
                var head = await GetAsync($"artists/{id}", Long); if (head is not { } h) return Failed("this artist");
                var r = await GetAsync($"artists/{id}/albums?include_groups=album,single,compilation&limit={ArtistPage}&offset={at}", Long); if (r is not { } p) return Failed("this artist's albums");
                var page = Paged(p, at, ArtistPage, Album); page["head"] = Artist(h); await MarkLikedAsync((JsonArray)page["items"]!); return page;
            }
            case "playlist":
            {
                var me = await MeAsync();
                var head = await GetAsync($"playlists/{id}?fields=name,uri,images,owner(id,display_name),items(total),tracks(total),description", Short, fresh); if (head is not { } h) return Failed("this playlist");
                var top = Playlist(h, me);
                var r = await GetAsync($"playlists/{id}/items?limit={Page}&offset={at}&additional_types=track,episode&fields=next,total,items(item(uri,name,duration_ms,track_number,is_playable,type,artists(name),album(name,images,uri),show(name,images)))", Short, fresh);
                if (r is not { } p) return new() { ["head"] = top, ["items"] = new JsonArray(), ["note"] = "Spotify doesn't let apps list the songs of this playlist, but you can play it as a whole." };
                var page = Paged(p, at, Page, i => i.TryGetProperty("item", out var t) && t.ValueKind == JsonValueKind.Object ? Track(t) : null);
                page["head"] = top; page["context"] = uri; await MarkLikedAsync((JsonArray)page["items"]!); return page;
            }
        }
        return Error("can't open that");
    }

    async Task<JsonObject> PlayAsync(JsonObject q)
    {
        string uri = q["uri"]?.ToString() ?? "", ctx = q["context"]?.ToString() ?? "";
        object body;
        if (!uri.StartsWith("spotify:track:") && !uri.StartsWith("spotify:episode:")) body = new { context_uri = uri }; // album, playlist or artist: all of it
        else if (ctx.StartsWith("spotify:album:") || ctx.StartsWith("spotify:playlist:")) body = new { context_uri = ctx, offset = new { uri } };
        else body = new { uris = (q["uris"] as JsonArray)?.Select(x => x!.ToString()).Where(x => x.StartsWith("spotify:")).Take(50).ToArray() is { Length: > 0 } list ? list : [uri] };
        var (status, text) = await api.CallAsync(HttpMethod.Put, "me/player/play", JsonSerializer.Serialize(body));
        if (status is 200 or 202 or 204) { played(); return Ok(); }
        if (Waiting(HttpMethod.Put, "me/player/play") is { } w) return Error(w);
        return Error(status == 404 ? "Spotify isn't open on this PC, and it couldn't be started. Open Spotify, or choose a device under Play on." : status == 403 ? "Spotify only lets apps start music for Premium accounts." : "Spotify didn't start it" + (status > 0 ? $" ({status})." : "."));
    }

    async Task<JsonObject> QueueAsync(JsonObject q)
    {
        // Songs are held by SMP (so they can be reordered) and handed to Spotify one at a time, just before they play.
        var songs = new List<QueueItem>();
        var uri = q["uri"]?.ToString() ?? "";
        if (uri.StartsWith("spotify:track:") || uri.StartsWith("spotify:episode:")) songs.Add(new(q["name"]?.ToString() ?? "", q["sub"]?.ToString() ?? "", uri));
        else if (uri.StartsWith("spotify:album:") || uri.StartsWith("spotify:playlist:"))
        {
            var page = await OpenAsync(uri, "", false);
            if (page["items"] is JsonArray items) songs.AddRange(items.OfType<JsonObject>().Select(i => new QueueItem(i["name"]?.ToString() ?? "", i["sub"]?.ToString() ?? "", i["uri"]?.ToString() ?? "")).Where(s => s.Uri.StartsWith("spotify:track:") || s.Uri.StartsWith("spotify:episode:")));
            if (songs.Count == 0) return Error("Spotify doesn't list the songs of this playlist, so they can't be queued one by one.");
        }
        else return Error("Only songs, albums and playlists can be queued.");
        hold(songs.Take(100)); return new() { ["ok"] = true, ["n"] = Math.Min(100, songs.Count) };
    }

    async Task MarkLikedAsync(JsonArray items)
    {
        // songs and albums alike: Spotify's library answers for up to 40 of any kind at once
        var songs = items.OfType<JsonObject>().Where(i => i["kind"]?.ToString() is "track" or "album" && i["liked"] == null && (i["uri"]?.ToString() ?? "") is var u && (u.StartsWith("spotify:track:") || u.StartsWith("spotify:album:"))).ToList();
        foreach (var part in songs.Chunk(40))
        {
            var key = "liked:" + string.Join(',', part.Select(p => p["uri"]));
            bool[]? got = _cache.TryGetValue(key, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromMinutes(5) ? JsonSerializer.Deserialize<bool[]>(c.Body) : await api.AreLikedAsync([.. part.Select(p => p["uri"]!.ToString())]);
            if (got == null || got.Length != part.Length) continue;
            _cache[key] = (DateTime.UtcNow, JsonSerializer.Serialize(got));
            for (int i = 0; i < part.Length; i++) part[i]["liked"] = got[i];
        }
    }

    // ---- turning Spotify's objects into the page's items ----

    static JsonObject Paged(JsonElement page, int at, int size, Func<JsonElement, JsonObject?> make)
    {
        var items = new JsonArray();
        foreach (var i in page.GetProperty("items").EnumerateArray()) if (i.ValueKind == JsonValueKind.Object && make(i) is { } o) items.Add(o);
        int count = page.GetProperty("items").GetArrayLength();
        return new() { ["items"] = items, ["more"] = Text(page, "next") != "" && count > 0 ? (at + count).ToString() : null, ["total"] = page.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : null };
    }

    static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    static string Names(JsonElement e) => e.TryGetProperty("artists", out var a) && a.ValueKind == JsonValueKind.Array ? string.Join(", ", a.EnumerateArray().Select(x => Text(x, "name"))) : "";

    /// <summary>The smallest picture that is still at least 64 pixels, served through the app (pages can't reach the internet).</summary>
    static string? Art(JsonElement e)
    {
        if (!e.TryGetProperty("images", out var im) || im.ValueKind != JsonValueKind.Array) return null;
        var best = im.EnumerateArray().Select(i => (Url: Text(i, "url"), W: i.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : 300))
            .Where(i => i.Url != "").OrderBy(i => i.W < 64 ? 10000 - i.W : i.W).FirstOrDefault();
        return best.Url == null ? null : Covers.Address(best.Url);
    }

    static JsonObject? Track(JsonElement t, string album = "")
    {
        if (t.ValueKind != JsonValueKind.Object || Text(t, "uri") == "") return null;
        SongFacts.Learn(t, album); var fact = SongFacts.Get(Text(t, "uri"));
        bool episode = Text(t, "type") == "episode";
        return new()
        {
            ["kind"] = "track", ["uri"] = Text(t, "uri"), ["name"] = Text(t, "name"),
            ["sub"] = episode && t.TryGetProperty("show", out var sh) ? Text(sh, "name") : Names(t),
            ["art"] = t.TryGetProperty("album", out var al) ? Art(al) : t.TryGetProperty("show", out var s2) ? Art(s2) : Art(t),
            ["ms"] = t.TryGetProperty("duration_ms", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : null,
            ["album"] = t.TryGetProperty("album", out var a2) ? Text(a2, "uri") : null,
            ["albumName"] = fact?.Album, ["no"] = fact?.Track, ["off"] = fact?.Playable == false,
        };
    }
    static JsonObject? Track(JsonElement t, bool liked) { var o = Track(t); if (o != null) o["liked"] = liked; return o; }
    static JsonObject Album(JsonElement a)
    {
        var year = Text(a, "release_date") is { Length: >= 4 } d ? d[..4] : "";
        var type = Text(a, "album_type") is "single" ? "Single" : Text(a, "album_type") is "compilation" ? "Compilation" : "";
        return new() { ["kind"] = "album", ["uri"] = Text(a, "uri"), ["name"] = Text(a, "name"), ["sub"] = string.Join(" · ", new[] { Names(a), year, type }.Where(x => x != "")), ["art"] = Art(a) };
    }
    static JsonObject Artist(JsonElement a) => new() { ["kind"] = "artist", ["uri"] = Text(a, "uri"), ["name"] = Text(a, "name"), ["sub"] = "Artist", ["art"] = Art(a) };
    static JsonObject? Playlist(JsonElement p, string me)
    {
        if (p.ValueKind != JsonValueKind.Object || Text(p, "uri") == "") return null;
        var owner = p.TryGetProperty("owner", out var o) ? o : default; string ownerId = Text(owner, "id"), who = Text(owner, "display_name");
        int? count = (p.TryGetProperty("items", out var it) && it.ValueKind == JsonValueKind.Object ? it : p.TryGetProperty("tracks", out var tr) && tr.ValueKind == JsonValueKind.Object ? tr : default) is { ValueKind: JsonValueKind.Object } c && c.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : null;
        bool mine = ownerId != "" && ownerId == me;
        return new()
        {
            ["kind"] = "playlist", ["uri"] = Text(p, "uri"), ["name"] = Text(p, "name"), ["art"] = Art(p), ["mine"] = mine,
            ["sub"] = string.Join(" · ", new[] { mine ? "Yours" : who != "" ? "By " + who : "", count is { } k ? $"{k} songs" : "" }.Where(x => x != "")),
        };
    }
}

/// <summary>
/// Cover pictures. Pages can't reach the internet, so the app fetches them from Spotify's picture servers (and only those)
/// and keeps the most recent ones in memory.
/// </summary>
public static class Covers
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    /// <summary>Where pictures come from; tests put made-up ones here.</summary>
    public static Func<string, Task<byte[]>> Fetch { get; set; } = url => Http.GetByteArrayAsync(url);
    static readonly Dictionary<string, byte[]> Kept = [];
    static readonly Queue<string> Order = new();

    public static void Clear() { lock (Kept) { Kept.Clear(); Order.Clear(); } }
    public static string Address(string url) => "/cover/" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(url)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    static string? Url(string key)
    {
        try
        {
            var b = key.Replace('-', '+').Replace('_', '/'); b += new string('=', (4 - b.Length % 4) % 4);
            var url = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b));
            var u = new Uri(url);
            return u.Scheme == "https" && (u.Host.EndsWith(".scdn.co") || u.Host.EndsWith(".spotifycdn.com")) ? url : null;
        }
        catch { return null; }
    }

    /// <summary>The picture for "/cover/…", or null when it isn't one of Spotify's or can't be had.</summary>
    public static async Task<byte[]?> GetAsync(string key)
    {
        lock (Kept) if (Kept.TryGetValue(key, out var b)) return b;
        if (Url(key) is not { } url) return null;
        try
        {
            var bytes = await Fetch(url);
            if (bytes.Length > 3_000_000) return null;
            lock (Kept) { if (Kept.TryAdd(key, bytes)) Order.Enqueue(key); while (Order.Count > 300) Kept.Remove(Order.Dequeue()); }
            return bytes;
        }
        catch (Exception ex) { Log.Write("cover: " + ex.Message); return null; }
    }

    /// <summary>Serves "/cover/…" requests of a web view; false when the request is something else.</summary>
    public static bool Serve(Microsoft.Web.WebView2.Core.CoreWebView2 core, Microsoft.Web.WebView2.Core.CoreWebView2WebResourceRequestedEventArgs e)
    {
        var uri = new Uri(e.Request.Uri);
        if (uri.Host == "skin.local" && uri.AbsolutePath.StartsWith("/libart/"))
        {   // the cover of one of your own albums (Library)
            var pic = Library.LocalLibrary.ArtBytes(uri.AbsolutePath[8..]);
            e.Response = pic == null ? core.Environment.CreateWebResourceResponse(null, 404, "Not found", "")
                : core.Environment.CreateWebResourceResponse(new MemoryStream(pic), 200, "OK", "Content-Type: " + (pic.Length > 3 && pic[0] == 0x89 ? "image/png" : "image/jpeg") + "\nCache-Control: max-age=3600");
            return true;
        }
        if (uri.Host != "skin.local" || !uri.AbsolutePath.StartsWith("/cover/")) return false;
        var later = e.GetDeferral(); var key = uri.AbsolutePath[7..];
        _ = Task.Run(async () =>
        {
            var bytes = await GetAsync(key);
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    e.Response = bytes == null ? core.Environment.CreateWebResourceResponse(null, 404, "Not found", "")
                        : core.Environment.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK", "Content-Type: " + (bytes.Length > 3 && bytes[0] == 0x89 ? "image/png" : "image/jpeg") + "\nCache-Control: max-age=86400");
                }
                catch { }
                later.Complete();
            });
        });
        return true;
    }

}
