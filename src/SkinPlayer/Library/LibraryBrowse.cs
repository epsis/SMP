using System.Text;
using System.Text.Json.Nodes;
using SkinPlayer.Spotify;

namespace SkinPlayer.Library;

/// <summary>
/// The Library pages (Songs, Albums, Artists, Genres, Folders, search) of the browse page, answered from your own music
/// files. Requests and answers have the same shape as Spotify's Browse, so the same page shows both.
/// </summary>
public sealed class LibraryBrowse(LocalLibrary lib, MixedPlayer player) : IBrowse
{
    const int Page = 200;
    static string Key(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    static string Unkey(string k) { var b = k.Replace('-', '+').Replace('_', '/'); b += new string('=', (4 - b.Length % 4) % 4); try { return Encoding.UTF8.GetString(Convert.FromBase64String(b)); } catch { return ""; } }
    static string Art(string name) => name == "" ? "" : "/libart/" + name;
    static string Len(int n) => n == 1 ? "1 song" : $"{n} songs";

    static JsonObject Track(Song s) => new()
    {
        ["kind"] = "track", ["lib"] = true, ["uri"] = s.Uri, ["name"] = s.Title, ["sub"] = s.ShownArtist + (s.Album != "" ? " · " + s.Album : ""),
        ["art"] = Art(s.Art), ["ms"] = s.Ms, ["album"] = "lib:album:" + Key(s.AlbumKey),
    };
    static JsonObject Group(string kind, string uri, string name, string sub, string art) => new() { ["kind"] = kind, ["lib"] = true, ["uri"] = uri, ["name"] = name, ["sub"] = sub, ["art"] = art };

    static IEnumerable<IGrouping<string, Song>> Albums(IEnumerable<Song> songs) => songs.GroupBy(s => s.AlbumKey, StringComparer.OrdinalIgnoreCase)
        .OrderBy(g => g.First().Album == "" ? 1 : 0).ThenBy(g => g.First().Album, StringComparer.CurrentCultureIgnoreCase);
    static JsonObject AlbumItem(IGrouping<string, Song> g)
    {
        var f = g.First(); var artist = f.AlbumArtist != "" ? f.AlbumArtist : g.Select(s => s.Artist).Distinct().Count() > 1 ? "Various artists" : f.ShownArtist;
        var year = g.Max(s => s.Year);
        return Group("album", "lib:album:" + Key(g.Key), f.Album != "" ? f.Album : Path.GetFileName(f.Folder), artist + (year > 0 ? $" · {year}" : "") + " · " + Len(g.Count()), Art(g.FirstOrDefault(s => s.Art != "")?.Art ?? ""));
    }

    /// <summary>The songs a "lib:…" address stands for, in playing order.</summary>
    public IReadOnlyList<Song> SongsOf(string uri)
    {
        var all = lib.Songs;
        if (LocalLibrary.IsLocal(uri)) return lib.Find(uri) is { } one ? [one] : [];
        var parts = uri.Split(':', 3); if (parts.Length < 3 || parts[0] != "lib") return [];
        var v = Unkey(parts[2]);
        return parts[1] switch
        {
            "album" => [.. LocalLibrary.InOrder(all.Where(s => s.AlbumKey.Equals(v, StringComparison.OrdinalIgnoreCase)))],
            "artist" => [.. LocalLibrary.InOrder(all.Where(s => s.ShownArtist.Equals(v, StringComparison.CurrentCultureIgnoreCase) || s.AlbumArtist.Equals(v, StringComparison.CurrentCultureIgnoreCase)))],
            "genre" => [.. LocalLibrary.InOrder(all.Where(s => (s.Genre == "" ? "Unknown genre" : s.Genre).Equals(v, StringComparison.CurrentCultureIgnoreCase)))],
            "folder" => [.. all.Where(s => s.Path.StartsWith(v.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.Path, StringComparer.CurrentCultureIgnoreCase)],
            "songs" => [.. AllSongs(all)],
            _ => [],
        };
    }
    static IEnumerable<Song> AllSongs(IEnumerable<Song> all) => all.OrderBy(s => s.ShownArtist, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Album, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Track).ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase);

    static JsonObject Paged(IEnumerable<JsonObject> items, string more, string? context = null, JsonObject? head = null, string? note = null)
    {
        var list = items.ToList(); int at = int.TryParse(more, out var n) ? n : 0;
        var o = new JsonObject { ["items"] = new JsonArray([.. list.Skip(at).Take(Page)]), ["more"] = at + Page < list.Count ? (at + Page).ToString() : null, ["total"] = list.Count };
        if (context != null) o["context"] = context; if (head != null) o["head"] = head; if (note != null) o["note"] = note;
        return o;
    }

    string? Empty()
    {
        if (lib.Count > 0) return null;
        var folders = Settings.Current.MusicFolders;
        return lib.Progress != "" ? lib.Progress : folders.Count == 0 ? "Choose your music folders in Options > Local." : "No songs found in " + string.Join(", ", folders) + ". Choose other folders in Options > Local.";
    }

    public Task<JsonObject> AskAsync(JsonObject q)
    {
        string S(string k) => q[k]?.ToString() ?? "";
        try { return Task.FromResult(Answer(S("op"), S, q)); }
        catch (Exception ex) { Log.Write("library browse: " + ex.Message); return Task.FromResult(new JsonObject { ["error"] = "Your music couldn't be shown: " + ex.Message }); }
    }

    JsonObject Answer(string op, Func<string, string> S, JsonObject q)
    {
        var all = lib.Songs; string more = S("more");
        switch (op)
        {
            case "list":
                var note = Empty();
                return S("what") switch
                {
                    "songs" => Paged(AllSongs(all).Select(Track), more, "lib:songs:", note: note),
                    "albums" => Paged(Albums(all).Select(AlbumItem), more, note: note),
                    "artists" => Paged(all.GroupBy(s => s.ShownArtist, StringComparer.CurrentCultureIgnoreCase).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                        .Select(g => Group("artist", "lib:artist:" + Key(g.Key), g.Key, $"{g.Select(s => s.AlbumKey).Distinct().Count()} album(s) · " + Len(g.Count()), Art(g.FirstOrDefault(s => s.Art != "")?.Art ?? ""))), more, note: note),
                    "genres" => Paged(all.GroupBy(s => s.Genre == "" ? "Unknown genre" : s.Genre, StringComparer.CurrentCultureIgnoreCase).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                        .Select(g => Group("playlist", "lib:genre:" + Key(g.Key), g.Key, Len(g.Count()), Art(g.FirstOrDefault(s => s.Art != "")?.Art ?? ""))), more, note: note),
                    "folders" => Paged(Settings.Current.MusicFolders.Select(f => Group("playlist", "lib:folder:" + Key(f), Path.GetFileName(f.TrimEnd('\\')) is { Length: > 0 } n ? n : f, f + " · " + Len(all.Count(s => s.Path.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))), "")), more, note: note),
                    _ => new JsonObject { ["error"] = "Unknown list" },
                };
            case "open":
            {
                var uri = S("uri"); var songs = SongsOf(uri); var kind = uri.Split(':')[1];
                var name = Unkey(uri.Split(':', 3)[2]);
                JsonObject head; IEnumerable<JsonObject> items = songs.Select(Track);
                if (kind == "album" && songs.Count > 0) head = AlbumItem(songs.GroupBy(s => s.AlbumKey).First());
                else if (kind == "folder")
                {
                    head = Group("playlist", uri, Path.GetFileName(name.TrimEnd('\\')), name + " · " + Len(songs.Count), "");
                    // the folders inside come first, then the songs right in it
                    var subs = songs.Select(s => s.Folder).Where(f => !f.Equals(name.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        .Select(f => Path.Combine(name.TrimEnd('\\'), f[(name.TrimEnd('\\').Length + 1)..].Split('\\')[0])).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase);
                    items = subs.Select(f => Group("playlist", "lib:folder:" + Key(f), Path.GetFileName(f), Len(songs.Count(s => s.Path.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase))), Art(songs.FirstOrDefault(s => s.Path.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase) && s.Art != "")?.Art ?? "")))
                        .Concat(songs.Where(s => s.Folder.Equals(name.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).Select(Track));
                }
                else if (kind == "artist")
                {
                    head = Group("artist", uri, name, Len(songs.Count), Art(songs.FirstOrDefault(s => s.Art != "")?.Art ?? ""));
                    items = Albums(songs).Select(AlbumItem).Concat(songs.Select(Track)); // the albums, then every song
                }
                else head = Group("playlist", uri, name, Len(songs.Count), Art(songs.FirstOrDefault(s => s.Art != "")?.Art ?? ""));
                return Paged(items, more, uri, head);
            }
            case "search":
            {
                var words = S("q").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool Has(string text) => words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
                return S("type") switch
                {
                    "album" => Paged(Albums(all.Where(s => Has(s.Album + " " + s.AlbumArtist + " " + s.Artist))).Select(AlbumItem), more),
                    "artist" => Paged(all.Where(s => Has(s.ShownArtist)).GroupBy(s => s.ShownArtist, StringComparer.CurrentCultureIgnoreCase).OrderBy(g => g.Key)
                        .Select(g => Group("artist", "lib:artist:" + Key(g.Key), g.Key, Len(g.Count()), Art(g.FirstOrDefault(s => s.Art != "")?.Art ?? ""))), more),
                    _ => Paged(AllSongs(all.Where(s => Has(s.Title + " " + s.ShownArtist + " " + s.Album + " " + s.Genre + " " + Path.GetFileNameWithoutExtension(s.Path)))).Select(Track), more),
                };
            }
            case "play":
            {
                var uri = S("uri"); var ctx = S("context");
                IReadOnlyList<Song> list; int at = 0;
                if (LocalLibrary.IsLocal(uri))
                {
                    list = ctx.StartsWith("lib:") ? SongsOf(ctx) : q["uris"] is JsonArray us ? [.. us.Select(u => lib.Find(u?.ToString() ?? "")).OfType<Song>()] : SongsOf(uri);
                    at = Math.Max(0, list.ToList().FindIndex(s => s.Uri == uri));
                    if (list.Count == 0 || list[at].Uri != uri) { list = SongsOf(uri); at = 0; }
                }
                else list = SongsOf(uri);
                if (list.Count == 0) return new JsonObject { ["error"] = "That song isn't in your library any more." };
                player.PlayLocal(list, at, S("name"));
                return new JsonObject { ["ok"] = true };
            }
            case "queue":
            {
                var songs = SongsOf(S("uri"));
                if (songs.Count == 0) return new JsonObject { ["error"] = "Nothing to add." };
                player.Held.Add(songs.Select(s => new QueueItem(s.Title, s.ShownArtist, s.Uri, true)));
                return new JsonObject { ["n"] = songs.Count };
            }
            case "like": return new JsonObject { ["error"] = "Your own files can't be liked on Spotify." };
            default: return new JsonObject { ["error"] = "Unknown request" };
        }
    }
}

/// <summary>Spotify's Browse and your own Library behind one door: library requests are marked "lib".</summary>
public sealed class MixedBrowse(IBrowse spotify, LibraryBrowse library) : IBrowse
{
    public Task<JsonObject> AskAsync(JsonObject q)
    {
        var uri = q["uri"]?.ToString() ?? "";
        bool mine = q["lib"]?.GetValue<bool>() == true || uri.StartsWith("lib:") || LocalLibrary.IsLocal(uri);
        return mine ? library.AskAsync(q) : spotify.AskAsync(q);
    }
}
