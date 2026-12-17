using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SkinPlayer.Library;

/// <summary>A song file found in the library folders, with what its tags say.</summary>
public sealed record Song
{
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public long Changed { get; init; } // last write time, in ticks: a file that changed is read again
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public string Album { get; init; } = "";
    public string Genre { get; init; } = "";
    public int Track { get; init; }
    public int Year { get; init; }
    public long Ms { get; init; }
    /// <summary>The name of its cover picture in the library's picture folder, or "" when it has none.</summary>
    public string Art { get; init; } = "";

    public string Uri => LocalLibrary.UriOf(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string ShownArtist => Artist != "" ? Artist : AlbumArtist != "" ? AlbumArtist : "Unknown artist";
    public string AlbumKey => (Album == "" ? "\u0001" + Folder : Album) + "\u0000" + (AlbumArtist != "" ? AlbumArtist : Album == "" ? "" : Artist);
}

/// <summary>
/// Your own music files (WMP's library): the folders chosen in Options are looked through for songs, their tags and cover
/// pictures are read (by Windows) and kept in a small index, so the next start only reads what changed. Files are never
/// changed, moved or deleted; only read.
/// </summary>
public sealed class LocalLibrary
{
    public static readonly string[] Kinds = [".mp3", ".flac", ".m4a", ".aac", ".wma", ".wav", ".ogg", ".opus"];
    public static LocalLibrary Current { get; } = new();

    readonly object _lock = new();
    Dictionary<string, Song> _songs = new(StringComparer.OrdinalIgnoreCase);
    readonly List<FileSystemWatcher> _watchers = [];
    CancellationTokenSource? _scan;
    System.Threading.Timer? _later;
    public string Index => Path.Combine(Log.Folder, "library.json");
    public static string ArtFolder => Path.Combine(Log.Folder, "library-art");

    /// <summary>Something was added, changed or taken out.</summary>
    public event Action? Changed;
    /// <summary>"Looking through … (120 songs)" while scanning, "" when done.</summary>
    public string Progress { get; private set; } = "";
    public event Action? ProgressChanged;

    public IReadOnlyList<Song> Songs { get { lock (_lock) return [.. _songs.Values]; } }
    public int Count { get { lock (_lock) return _songs.Count; } }
    public Song? Find(string pathOrUri) { var p = PathOf(pathOrUri) ?? pathOrUri; lock (_lock) return _songs.GetValueOrDefault(p); }

    public static string UriOf(string path) => new Uri(path).AbsoluteUri;
    /// <summary>The file of a "file:///…" address, or null when it isn't one.</summary>
    public static string? PathOf(string uri) { try { return uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? new Uri(uri).LocalPath : null; } catch { return null; } }
    public static bool IsLocal(string? uri) => uri != null && uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the index, then looks through the folders in the background and watches them.</summary>
    public void Start()
    {
        try
        {
            if (File.Exists(Index))
            {
                var saved = JsonSerializer.Deserialize<List<Song>>(File.ReadAllText(Index)) ?? [];
                lock (_lock) _songs = saved.Where(s => s.Path != "").GroupBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) { Log.Write("library: " + ex.Message); }
        Rescan();
    }

    /// <summary>Looks through the folders again (after they were changed in Options, or when asked).</summary>
    public void Rescan()
    {
        _scan?.Cancel(); var stop = _scan = new CancellationTokenSource();
        Watch();
        _ = Task.Run(() => ScanAsync(stop.Token));
    }

    async Task ScanAsync(CancellationToken stop)
    {
        var folders = Settings.Current.MusicFolders.Where(Directory.Exists).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); int read = 0, found = 0; var t = DateTime.UtcNow;
        Say("Looking through your music…");
        try
        {
            foreach (var folder in folders)
                foreach (var f in Files(folder))
                {
                    if (stop.IsCancellationRequested) return;
                    seen.Add(f); found++;
                    if (await ReadAsync(f, false)) read++;
                    if ((DateTime.UtcNow - t).TotalMilliseconds > 400) { t = DateTime.UtcNow; Say($"Looking through your music… {found} songs"); if (read > 0) Changed?.Invoke(); }
                }
            int gone;
            lock (_lock) { var old = _songs.Keys.Where(k => !seen.Contains(k)).ToList(); foreach (var k in old) _songs.Remove(k); gone = old.Count; }
            Log.Write($"library: {found} songs in {folders.Count} folder(s), {read} read, {gone} gone");
            if (read > 0 || gone > 0) { Save(); Changed?.Invoke(); }
        }
        catch (Exception ex) { Log.Write("library scan: " + ex.Message); }
        finally { if (!stop.IsCancellationRequested) Say(""); }
    }

    void Say(string s) { Progress = s; ProgressChanged?.Invoke(); }

    static IEnumerable<string> Files(string folder)
    {
        var todo = new Stack<string>(); todo.Push(folder);
        while (todo.Count > 0)
        {
            var d = todo.Pop(); string[] files = [], dirs = [];
            try { files = Directory.GetFiles(d); dirs = Directory.GetDirectories(d); } catch { } // a folder that can't be read is passed over
            foreach (var f in files.Order(StringComparer.OrdinalIgnoreCase)) if (Kinds.Contains(Path.GetExtension(f).ToLowerInvariant())) yield return f;
            foreach (var s in dirs.OrderDescending(StringComparer.OrdinalIgnoreCase))
                try { if ((File.GetAttributes(s) & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0) todo.Push(s); } catch { }
        }
    }

    /// <summary>Reads a file's tags and picture when it is new or changed. True when it was read.</summary>
    async Task<bool> ReadAsync(string path, bool force)
    {
        FileInfo info; try { info = new FileInfo(path); if (!info.Exists) return false; } catch { return false; }
        long changed = info.LastWriteTimeUtc.Ticks;
        lock (_lock) if (!force && _songs.TryGetValue(path, out var had) && had.Size == info.Length && had.Changed == changed) return false;
        var song = new Song { Path = path, Size = info.Length, Changed = changed, Title = Path.GetFileNameWithoutExtension(path) };
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            var m = await file.Properties.GetMusicPropertiesAsync();
            song = song with
            {
                Title = string.IsNullOrWhiteSpace(m.Title) ? song.Title : m.Title.Trim(), Artist = (m.Artist ?? "").Trim(), AlbumArtist = (m.AlbumArtist ?? "").Trim(),
                Album = (m.Album ?? "").Trim(), Genre = m.Genre?.FirstOrDefault()?.Trim() ?? "", Track = (int)m.TrackNumber, Year = (int)m.Year, Ms = (long)m.Duration.TotalMilliseconds,
            };
            song = song with { Art = await ArtAsync(file, song) };
        }
        catch (Exception ex) { Log.Write($"library: {Path.GetFileName(path)}: {ex.Message}"); }
        lock (_lock) _songs[path] = song;
        return true;
    }

    /// <summary>The cover: the picture in the file, else folder.jpg (or cover.jpg, front.jpg) beside it. Kept once per album.</summary>
    static async Task<string> ArtAsync(Windows.Storage.StorageFile file, Song s)
    {
        var name = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s.AlbumKey.ToLowerInvariant())))[..16] + ".jpg";
        var to = Path.Combine(ArtFolder, name);
        if (File.Exists(to)) return name;
        Directory.CreateDirectory(ArtFolder);
        foreach (var n in new[] { "folder.jpg", "cover.jpg", "front.jpg", "albumart.jpg", "folder.png", "cover.png" })
        {
            var p = Path.Combine(s.Folder, n);
            if (File.Exists(p)) { try { File.Copy(p, to, true); return name; } catch { } }
        }
        try
        {
            // the picture in the file itself; Windows makes up a generic one when there is none, which isn't wanted
            using var thumb = await file.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.MusicView, 300, Windows.Storage.FileProperties.ThumbnailOptions.UseCurrentScale);
            if (thumb != null && thumb.Type == Windows.Storage.FileProperties.ThumbnailType.Image && thumb.Size > 0)
            {
                using var input = thumb.AsStreamForRead(); using var output = File.Create(to); await input.CopyToAsync(output); return name;
            }
        }
        catch { }
        return "";
    }

    public static byte[]? ArtBytes(string name)
    {
        if (name == "" || name.Contains('/') || name.Contains('\\') || name.Contains("..")) return null;
        try { var p = Path.Combine(ArtFolder, name); return File.Exists(p) ? File.ReadAllBytes(p) : null; } catch { return null; }
    }

    void Save()
    {
        try { File.WriteAllText(Index, JsonSerializer.Serialize(Songs)); } catch (Exception ex) { Log.Write("library: " + ex.Message); }
    }

    // ---- watching the folders: songs added, changed or taken away while SMP runs ----

    readonly HashSet<string> _touched = new(StringComparer.OrdinalIgnoreCase);
    void Watch()
    {
        foreach (var w in _watchers) w.Dispose(); _watchers.Clear();
        foreach (var folder in Settings.Current.MusicFolders.Where(Directory.Exists))
            try
            {
                var w = new FileSystemWatcher(folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
                FileSystemEventHandler on = (_, e) => Touch(e.FullPath);
                w.Created += on; w.Changed += on; w.Deleted += on; w.Renamed += (_, e) => { Touch(e.OldFullPath); Touch(e.FullPath); };
                w.EnableRaisingEvents = true; _watchers.Add(w);
            }
            catch (Exception ex) { Log.Write("library watch: " + ex.Message); }
    }

    void Touch(string path)
    {
        lock (_touched) _touched.Add(path);
        _later ??= new System.Threading.Timer(_ => _ = TouchedAsync());
        _later.Change(1500, Timeout.Infinite); // copying an album changes many files: wait until it settles
    }

    async Task TouchedAsync()
    {
        List<string> all; lock (_touched) { all = [.. _touched]; _touched.Clear(); }
        bool any = false;
        foreach (var p in all)
        {
            if (Directory.Exists(p)) { foreach (var f in Files(p)) any |= await ReadAsync(f, false); continue; }
            if (File.Exists(p)) { if (Kinds.Contains(Path.GetExtension(p).ToLowerInvariant())) any |= await ReadAsync(p, false); continue; }
            lock (_lock) { var gone = _songs.Keys.Where(k => k.Equals(p, StringComparison.OrdinalIgnoreCase) || k.StartsWith(p.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)).ToList(); foreach (var k in gone) _songs.Remove(k); any |= gone.Count > 0; }
        }
        if (any) { Save(); Changed?.Invoke(); }
    }

    // ---- what the views show ----

    /// <summary>The songs of an album, in its order.</summary>
    public static IEnumerable<Song> InOrder(IEnumerable<Song> songs) => songs.OrderBy(s => s.Album == "" ? 1 : 0, Comparer<int>.Default).ThenBy(s => s.Album, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(s => s.Track == 0 ? int.MaxValue : s.Track).ThenBy(s => Path.GetFileName(s.Path), StringComparer.CurrentCultureIgnoreCase);
}
