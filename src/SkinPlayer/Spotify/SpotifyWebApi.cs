using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SkinPlayer.Spotify;

/// <summary>
/// The few Web API calls Windows media controls can't do: like/unlike, repeat-track, shuffle,
/// volume, the track's Spotify URI, the upcoming queue and starting a given song. Called on demand and on
/// track change only, because the Personal tier has request quotas.
/// </summary>
public sealed class SpotifyWebApi(Func<Task<string?>> token, HttpMessageHandler? handler = null)
{
    readonly HttpClient _http = new(handler ?? new HttpClientHandler()) { BaseAddress = new Uri("https://api.spotify.com/v1/") };
    /// <summary>Counts requests, and keeps Spotify's waits (for one type of request, or for all).</summary>
    public WebUsage Usage { get; } = new();
    /// <summary>Until when Spotify wants no requests like this one; null when it may be asked.</summary>
    public DateTimeOffset? WaitFor(HttpMethod m, string path) => Usage.WaitFor(WebUsage.Kind(m, path));

    public sealed record PlayerState(string? TrackUri, bool? Shuffle, RepeatMode? Repeat, int? Volume, bool IsPlaying, TimeSpan Position, TimeSpan Duration, string? ContextUri = null, string Title = "")
    {
        public string Artist { get; init; } = "";
        public string Album { get; init; } = "";
        public string? AlbumUri { get; init; }
        public string? ArtUrl { get; init; }
        public string Device { get; init; } = "";
    }
    public sealed record Device(string Id, string Name, string Type, bool Active);

    public async Task<PlayerState?> GetPlayerAsync()
    {
        using var doc = await SendAsync(HttpMethod.Get, "me/player");
        if (doc == null) { Log.Write("web api: no player state (no active Spotify device, or the request failed)"); return null; }
        var r = doc.RootElement;
        string? uri = null; TimeSpan dur = default;
        if (r.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object)
        {
            uri = item.GetProperty("uri").GetString();
            dur = TimeSpan.FromMilliseconds(item.GetProperty("duration_ms").GetInt64());
        }
        int? vol = r.TryGetProperty("device", out var d) && d.TryGetProperty("volume_percent", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
        RepeatMode? rep = r.GetProperty("repeat_state").GetString() switch { "track" => RepeatMode.Track, "context" => RepeatMode.Context, "off" => RepeatMode.Off, _ => null };
        var pos = r.TryGetProperty("progress_ms", out var p) && p.ValueKind == JsonValueKind.Number ? TimeSpan.FromMilliseconds(p.GetInt64()) : TimeSpan.Zero;
        var context = r.TryGetProperty("context", out var c) ? Text(c, "uri") : "";
        string album = "", art = "", albumUri = "";
        if (item.ValueKind == JsonValueKind.Object && (item.TryGetProperty("album", out var al) || item.TryGetProperty("show", out al)) && al.ValueKind == JsonValueKind.Object)
        {
            album = Text(al, "name"); albumUri = Text(al, "uri");
            if (al.TryGetProperty("images", out var im) && im.ValueKind == JsonValueKind.Array) art = im.EnumerateArray().Select(i => Text(i, "url")).FirstOrDefault(u => u != "") ?? ""; // the largest comes first
        }
        return new PlayerState(uri, r.GetProperty("shuffle_state").GetBoolean(), rep, vol, r.GetProperty("is_playing").GetBoolean(), pos, dur, context == "" ? null : context, item.ValueKind == JsonValueKind.Object ? Text(item, "name") : "")
        { Artist = item.ValueKind == JsonValueKind.Object ? Names(item) : "", Album = album, AlbumUri = albumUri.StartsWith("spotify:album:") ? albumUri : null, ArtUrl = art == "" ? null : art, Device = d.ValueKind == JsonValueKind.Object ? Text(d, "name") : "" };
    }

    static string Names(JsonElement e) => e.TryGetProperty("artists", out var a) && a.ValueKind == JsonValueKind.Array ? string.Join(", ", a.EnumerateArray().Select(x => Text(x, "name"))) : e.TryGetProperty("show", out var sh) ? Text(sh, "name") : "";

    // ---- playing on another device: what Windows' media controls do for the Spotify app on this PC ----
    public Task<bool> ResumeAsync() => SendOkAsync(HttpMethod.Put, "me/player/play");
    public Task<bool> PauseAsync() => SendOkAsync(HttpMethod.Put, "me/player/pause");
    public Task<bool> NextAsync() => SendOkAsync(HttpMethod.Post, "me/player/next");
    public Task<bool> PreviousAsync() => SendOkAsync(HttpMethod.Post, "me/player/previous");
    public Task<bool> SeekAsync(TimeSpan to) => SendOkAsync(HttpMethod.Put, "me/player/seek?position_ms=" + (long)Math.Max(0, to.TotalMilliseconds));
    public async Task<IReadOnlyList<Device>> GetDevicesAsync()
    {
        using var doc = await SendAsync(HttpMethod.Get, "me/player/devices");
        if (doc == null || !doc.RootElement.TryGetProperty("devices", out var list)) return [];
        return [.. list.EnumerateArray().Select(d => new Device(Text(d, "id"), Text(d, "name"), Text(d, "type"), d.TryGetProperty("is_active", out var a) && a.ValueKind == JsonValueKind.True)).Where(d => d.Id != "")];
    }
    public async Task<bool> TransferAsync(string deviceId)
    {
        bool ok = await SendOkAsync(HttpMethod.Put, "me/player", JsonSerializer.Serialize(new { device_ids = new[] { deviceId }, play = true }));
        if (ok) { Settings.Current.LastDevice = deviceId; Settings.Current.Save(); }
        return ok;
    }

    /// <summary>
    /// The device to play on when none is active: this PC's Spotify app (started if it isn't running, waiting up to about
    /// 15 s for it to appear), else the one used last, else the only one there is. Null when it can't be told (several others).
    /// </summary>
    public async Task<string?> PickDeviceAsync()
    {
        bool started = false;
        foreach (var wait in new[] { 0, 1000, 1500, 2000, 2500, 3000, 4000 })
        {
            if (wait > 0) await Task.Delay(wait);
            var all = await GetDevicesAsync();
            var pick = all.FirstOrDefault(d => d.Active)
                ?? all.FirstOrDefault(d => d.Type.Equals("Computer", StringComparison.OrdinalIgnoreCase) && d.Name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(d => d.Id == Settings.Current.LastDevice)
                ?? (all.Count(d => d.Type.Equals("Computer", StringComparison.OrdinalIgnoreCase)) == 1 ? all.First(d => d.Type.Equals("Computer", StringComparison.OrdinalIgnoreCase)) : null)
                ?? (all.Count == 1 ? all[0] : null);
            if (pick != null) { Log.Write($"web api: no device was active, playing on \"{pick.Name}\""); if (Settings.Current.LastDevice != pick.Id) { Settings.Current.LastDevice = pick.Id; Settings.Current.Save(); } return pick.Id; }
            if (all.Count > 1 || WaitFor(HttpMethod.Get, "me/player/devices") != null) return null; // several others: that's for the user to choose
            if (!started && !SpotifyLauncher.IsRunning) { started = true; Log.Write("web api: no device, starting Spotify"); await SpotifyLauncher.StartAsync(); }
        }
        Log.Write("web api: no Spotify device turned up");
        return null;
    }

    static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    static string FirstArtist(JsonElement e) => e.TryGetProperty("artists", out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0 ? Text(a[0], "name")
        : e.TryGetProperty("show", out var sh) ? Text(sh, "name") : "";

    public async Task<bool[]?> AreLikedAsync(string[] uris)
    {
        if (uris.Length == 0) return [];
        using var doc = await SendAsync(HttpMethod.Get, "me/library/contains?uris=" + Uri.EscapeDataString(string.Join(',', uris.Take(40))));
        return doc?.RootElement is { ValueKind: JsonValueKind.Array } r && r.GetArrayLength() == uris.Length ? [.. r.EnumerateArray().Select(x => x.GetBoolean())] : null;
    }

    /// <summary>Plays the given songs only (no album or playlist around them).</summary>
    public Task<bool> PlayUrisAsync(IEnumerable<string> uris) =>
        SendOkAsync(HttpMethod.Put, "me/player/play", JsonSerializer.Serialize(new { uris = uris.ToArray() }));

    /// <summary>Starts an album or playlist at a song (null: its start), at a place in it.</summary>
    public Task<bool> PlayInAsync(string contextUri, string? trackUri, TimeSpan at) =>
        SendOkAsync(HttpMethod.Put, "me/player/play", trackUri == null ? JsonSerializer.Serialize(new { context_uri = contextUri })
            : JsonSerializer.Serialize(new { context_uri = contextUri, offset = new { uri = trackUri }, position_ms = (long)Math.Max(0, at.TotalMilliseconds) }));

    /// <summary>Starts an album or playlist at the given song.</summary>
    public Task<bool> PlayAsync(string contextUri, string trackUri) =>
        SendOkAsync(HttpMethod.Put, "me/player/play", JsonSerializer.Serialize(new { context_uri = contextUri, offset = new { uri = trackUri } }));

    const int MaxPages = 10;

    /// <summary>
    /// Name and songs of an album or playlist. Since February 2026 Spotify only lists the songs of playlists the user owns
    /// or helps with; for others just the name comes back.
    /// </summary>
    public async Task<UpNext.Source?> GetSourceAsync(string uri)
    {
        if (uri.Split(':') is not ["spotify", var kind, var id]) return new(uri, "", null, false);
        if (kind is not ("album" or "playlist")) return new(uri, "", null, false);
        bool album = kind == "album";
        using var head = await SendAsync(HttpMethod.Get, album ? $"albums/{id}" : $"playlists/{id}?fields=name");
        if (head == null) return new(uri, "", null, false);
        var name = Text(head.RootElement, "name");

        var songs = new List<UpNext.Song>();
        bool Add(JsonElement page) // true when there is more
        {
            foreach (var it in page.GetProperty("items").EnumerateArray())
            {
                var t = it.TryGetProperty("item", out var i) && i.ValueKind == JsonValueKind.Object ? i : it.TryGetProperty("track", out var o) && o.ValueKind == JsonValueKind.Object ? o : it;
                SongFacts.Learn(t, album ? name : "");
                songs.Add(new(Text(t, "uri"), Text(t, "name"), FirstArtist(t)));
            }
            return Text(page, "next") != "" && page.GetProperty("items").GetArrayLength() > 0;
        }
        bool more = true;
        if (album && head.RootElement.TryGetProperty("tracks", out var first) && first.TryGetProperty("items", out _)) more = Add(first); // the first songs come with the album
        for (int n = 0; more && n < MaxPages; n++)
        {
            using var page = await SendAsync(HttpMethod.Get, album ? $"albums/{id}/tracks?limit=50&offset={songs.Count}" : $"playlists/{id}/items?limit=100&offset={songs.Count}&fields=next,items(item(uri,name,duration_ms,track_number,is_playable,artists(name),album(name)))");
            if (page == null || !page.RootElement.TryGetProperty("items", out _)) return new(uri, name, songs.Count > 0 ? songs : null, false);
            more = Add(page.RootElement);
        }
        return new(uri, name, songs, !more);
    }

    public async Task<bool?> IsLikedAsync(string trackUri)
    {
        using var doc = await SendAsync(HttpMethod.Get, "me/library/contains?uris=" + Uri.EscapeDataString(trackUri));
        return doc?.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement[0].GetBoolean() : null;
    }

    public async Task<bool> SetLikedAsync(string trackUri, bool liked) =>
        await SendOkAsync(liked ? HttpMethod.Put : HttpMethod.Delete, "me/library?uris=" + Uri.EscapeDataString(trackUri));

    /// <summary>Adds a song or episode to the end of Spotify's own queue.</summary>
    public Task<bool> QueueAsync(string uri) => SendOkAsync(HttpMethod.Post, "me/player/queue?uri=" + Uri.EscapeDataString(uri));

    public Task<bool> SetShuffleAsync(bool on) => SendOkAsync(HttpMethod.Put, "me/player/shuffle?state=" + (on ? "true" : "false"));

    public Task<bool> SetRepeatAsync(RepeatMode m) =>
        SendOkAsync(HttpMethod.Put, "me/player/repeat?state=" + (m switch { RepeatMode.Track => "track", RepeatMode.Context => "context", _ => "off" }));

    public Task<bool> SetVolumeAsync(int percent) =>
        SendOkAsync(HttpMethod.Put, "me/player/volume?volume_percent=" + Math.Clamp(percent, 0, 100));

    /// <summary>The upcoming songs, or null when Spotify didn't answer.</summary>
    public async Task<IReadOnlyList<QueueItem>?> GetQueueAsync(int max = 50)
    {
        using var doc = await SendAsync(HttpMethod.Get, "me/player/queue");
        var list = new List<QueueItem>();
        if (doc == null || !doc.RootElement.TryGetProperty("queue", out var q)) return null;
        foreach (var it in q.EnumerateArray().Take(max)) { SongFacts.Learn(it); list.Add(new QueueItem(Text(it, "name"), FirstArtist(it), Text(it, "uri"))); }
        return list;
    }

    /// <summary>For browsing: the status code (0 when there was no answer) and the text that came back.</summary>
    public async Task<(int Status, string Body)> CallAsync(HttpMethod m, string path, string? json = null)
    {
        using var resp = await RawAsync(m, path, json);
        return resp == null ? (0, "") : ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    async Task<bool> SendOkAsync(HttpMethod m, string path, string? json = null)
    {
        using var resp = await RawAsync(m, path, json);
        return resp is { IsSuccessStatusCode: true };
    }

    async Task<JsonDocument?> SendAsync(HttpMethod m, string path)
    {
        using var resp = await RawAsync(m, path);
        if (resp is not { IsSuccessStatusCode: true } || resp.StatusCode == HttpStatusCode.NoContent) return null;
        var s = await resp.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(s) ? null : JsonDocument.Parse(s);
    }

    async Task<HttpResponseMessage?> RawAsync(HttpMethod m, string path, string? json = null)
    {
        var kind = WebUsage.Kind(m, path);
        if (Usage.WaitFor(kind) is { } until) { Log.Write($"web api: skipped {path} (\"{kind}\" waits until {until.LocalDateTime:HH:mm:ss})"); return null; }
        var access = await token();
        if (access == null) { Log.Write($"web api: skipped {m} {path} (not signed in, or no token)"); return null; }
        try
        {
            var req = new HttpRequestMessage(m, path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            if (json != null) req.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            HttpResponseMessage resp;
            Usage.Count(kind);
            try { resp = await _http.SendAsync(req); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) // the network hiccuped (often just after starting): once more
            {
                Log.Write($"web api: {path}: {ex.Message}, trying again"); await Task.Delay(1500);
                var again = new HttpRequestMessage(m, path); again.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                if (json != null) again.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                Usage.Count(kind); resp = await _http.SendAsync(again);
            }
            if (resp.StatusCode == (HttpStatusCode)429)
            {
                // "QUOTA_EXCEEDED": this type of request has been used up, the others may go on. Without a reason: too fast, so all stop.
                var text = await resp.Content.ReadAsStringAsync(); bool quota = text.Contains("QUOTA_EXCEEDED");
                var wait = resp.Headers.RetryAfter?.Delta ?? (resp.Headers.RetryAfter?.Date is { } d ? d - DateTimeOffset.Now : quota ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(30));
                Usage.Wait(quota ? kind : WebUsage.Everything, wait);
                Log.Write($"web api: 429 on {path}, {(quota ? $"\"{kind}\"" : "everything")} waits {wait.TotalSeconds:0}s. {text}");
            }
            else if (resp.StatusCode == HttpStatusCode.NotFound && m != HttpMethod.Get && path.StartsWith("me/player/") && !path.Contains("device_id=")
                && (await resp.Content.ReadAsStringAsync()).Contains("NO_ACTIVE_DEVICE") && await PickDeviceAsync() is { } device)
            {
                // Spotify is open but idle (or was just started): play on this PC's Spotify instead of asking which device
                resp.Dispose();
                return await RawAsync(m, path + (path.Contains('?') ? "&" : "?") + "device_id=" + Uri.EscapeDataString(device), json);
            }
            else if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.NoContent)
                Log.Write($"web api: {(int)resp.StatusCode} on {m} {path}: {await resp.Content.ReadAsStringAsync()}");
            return resp;
        }
        catch (Exception ex) { Log.Write($"web api: {path}: {ex.Message}"); return null; }
    }
}
