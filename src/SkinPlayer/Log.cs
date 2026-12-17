namespace SkinPlayer;

/// <summary>Tiny append-only log in %LOCALAPPDATA%\SkinPlayer\log.txt, for troubleshooting.</summary>
public static class Log
{
    static readonly object Gate = new();
    public static readonly string Folder = Environment.GetEnvironmentVariable("SKINPLAYER_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkinPlayer");
    public static event Action<string>? Written;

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
