namespace SkinPlayer;

/// <summary>Tiny append-only log in %LOCALAPPDATA%\SkinPlayer\log.txt, for troubleshooting.</summary>
public static class Log
{
    static readonly object Gate = new();
    public static readonly string Folder = Environment.GetEnvironmentVariable("SKINPLAYER_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkinPlayer");
    public static event Action<string>? Written;

    const int Most = 1_000_000;
    /// <summary>Cuts a log of more than 1 MB back to its newest fifth. At start.</summary>
    public static void Trim()
    {
        lock (Gate) try
        {
            var f = new FileInfo(Path.Combine(Folder, "log.txt")); if (!f.Exists || f.Length <= Most) return;
            var all = File.ReadAllText(f.FullName); var keep = all[^Math.Min(all.Length, Most / 5)..]; File.WriteAllText(f.FullName, keep[(keep.IndexOf('\n') + 1)..]);
        }
        catch { }
    }
    public static void Clear() { lock (Gate) try { File.Delete(Path.Combine(Folder, "log.txt")); } catch { } }

    public static void Write(string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss} {msg}";
        lock (Gate)
        {
            try { Directory.CreateDirectory(Folder); File.AppendAllText(Path.Combine(Folder, "log.txt"), line + Environment.NewLine); } catch { }
        }
        Written?.Invoke(line);
    }
}
