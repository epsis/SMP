using System.Net.Http;
using System.Text.Json;

namespace SkinPlayer.Spotify;

/// <summary>
/// Counts the requests sent to Spotify's Web API, by type, and remembers which types Spotify has asked us to stop for a while.
/// Spotify publishes neither its limits nor how it groups requests, so the types here are our own. Both are kept across
/// restarts. The count is one line per request in a shared file, so several copies of SMP add up instead of overwriting.
/// </summary>
public sealed class WebUsage
{
    public const string Everything = "*";
    static string CountFile => Path.Combine(Log.Folder, "spotify-requests.txt");
    static string WaitsFile => Path.Combine(Log.Folder, "spotify-waits.json");
    static string OldWaitFile => Path.Combine(Log.Folder, "spotify-wait.txt"); // up to Lib3: one wait, for everything
    readonly object _lock = new();
    readonly Dictionary<string, DateTimeOffset> _waits = [];

    public WebUsage()
    {
        try { if (File.Exists(WaitsFile)) foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(WaitsFile)) ?? []) _waits[k] = v; }
        catch (Exception ex) { Log.Write("web usage: " + ex.Message); }
        try { if (File.Exists(OldWaitFile) && DateTimeOffset.TryParse(File.ReadAllText(OldWaitFile), out var t) && t > DateTimeOffset.Now) _waits.TryAdd(Everything, t); } // it didn't say which type
        catch (Exception ex) { Log.Write("web usage: " + ex.Message); }
        Prune();
    }

    public static string Kind(HttpMethod m, string path)
    {
        var p = path.Split('?')[0];
        if (p == "me/player/queue" && m == HttpMethod.Get) return "Up next";
        if (p == "me/player/devices") return "Devices";
        if (p == "me/player" && m == HttpMethod.Get) return "What's playing";
        if (p.StartsWith("me/player") && m != HttpMethod.Get) return "Playing and queueing";
        if (p.StartsWith("me/library")) return "Likes";
        return p == "search" ? "Search" : "Albums, playlists and library";
    }

    // ---- waits ----
    /// <summary>Until when this type of request has to wait; null when it may go ahead.</summary>
    public DateTimeOffset? WaitFor(string kind)
    {
        lock (_lock)
        {
            DateTimeOffset until = default;
            foreach (var k in new[] { Everything, kind }) if (_waits.TryGetValue(k, out var t) && t > until) until = t;
            return until > DateTimeOffset.Now ? until : null;
        }
    }
    public IReadOnlyList<(string Kind, DateTimeOffset Until)> Waits { get { lock (_lock) return [.. _waits.Where(w => w.Value > DateTimeOffset.Now).Select(w => (w.Key, w.Value))]; } }
    public void Wait(string kind, TimeSpan time)
    {
        lock (_lock)
        {
            _waits[kind] = DateTimeOffset.Now + time;
            try { File.WriteAllText(WaitsFile, JsonSerializer.Serialize(_waits.Where(w => w.Value > DateTimeOffset.Now).ToDictionary(w => w.Key, w => w.Value))); }
            catch (Exception ex) { Log.Write("web usage: " + ex.Message); }
        }
    }
    /// <summary>"6:22 pm", "6:22 pm tomorrow", or with the date when it's later still.</summary>
    public static string Clock(DateTimeOffset t)
    {
        var l = t.LocalDateTime; int days = (l.Date - DateTime.Today).Days;
        return days <= 0 ? $"{l:t}" : days == 1 ? $"{l:t} tomorrow" : $"{l:t} on {l:d MMMM}";
    }

    // ---- the count ----
    public void Count(string kind)
    {
        lock (_lock)
            for (int i = 0; i < 4; i++)
                try { using var f = new FileStream(CountFile, FileMode.Append, FileAccess.Write, FileShare.Read); using var w = new StreamWriter(f); w.WriteLine(DateTimeOffset.Now.ToUnixTimeSeconds() + " " + kind); return; }
                catch (IOException) { Thread.Sleep(5); } // another copy is writing
                catch (Exception ex) { Log.Write("web usage: " + ex.Message); return; }
    }
    static IEnumerable<(DateTimeOffset At, string Kind)> Read()
    {
        if (!File.Exists(CountFile)) yield break;
        using var r = new StreamReader(new FileStream(CountFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (r.ReadLine() is { } line)
            if (line.Split(' ', 2) is [var at, var kind] && long.TryParse(at, out var s)) yield return (DateTimeOffset.FromUnixTimeSeconds(s), kind);
    }
    /// <summary>Requests by type, the most used first: in the last 60 minutes, and since midnight.</summary>
    public static IReadOnlyList<(string Kind, int Hour, int Today)> Totals()
    {
        try
        {
            var hour = DateTimeOffset.Now.AddHours(-1); var today = new DateTimeOffset(DateTime.Today);
            return [.. Read().Where(r => r.At >= hour || r.At >= today).GroupBy(r => r.Kind).Select(g => (g.Key, g.Count(r => r.At >= hour), g.Count(r => r.At >= today))).OrderByDescending(g => g.Item3).ThenByDescending(g => g.Item2)];
        }
        catch (Exception ex) { Log.Write("web usage: " + ex.Message); return []; }
    }
    /// <summary>At start: lines from before yesterday go.</summary>
    static void Prune()
    {
        try
        {
            var from = new DateTimeOffset(DateTime.Today.AddDays(-1)); var all = Read().ToList();
            if (all.Any(r => r.At < from)) File.WriteAllLines(CountFile, all.Where(r => r.At >= from).Select(r => r.At.ToUnixTimeSeconds() + " " + r.Kind));
        }
        catch (Exception ex) { Log.Write("web usage: " + ex.Message); }
    }
}

/// <summary>
/// How often to ask what plays when Spotify isn't open on this PC. While a song plays elsewhere: every 15 s, and just after it
/// should end (the position runs on by itself in between). With nothing playing: 15 s, 30 s, then once a minute. After
/// something was done here, a few times quickly, as Spotify's servers lag behind.
/// </summary>
public sealed class PollPace
{
    DateTimeOffset _due; int _idle, _quick;
    public bool Due(DateTimeOffset now) => now >= _due;
    public void Soon() { _due = default; _idle = 0; _quick = 2; }
    public void Asked(DateTimeOffset now, bool playing, TimeSpan left)
    {
        double s;
        if (playing) { _idle = 0; s = left > TimeSpan.Zero ? Math.Clamp(left.TotalSeconds + 1.5, 2, 15) : 5; }
        else s = _idle++ switch { 0 => 15, 1 => 30, _ => 60 };
        if (_quick > 0) { _quick--; s = Math.Min(s, 4); _idle = 0; }
        _due = now.AddSeconds(s);
    }
}
