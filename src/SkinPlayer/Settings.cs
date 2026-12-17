using System.Text.Json;

namespace SkinPlayer;

/// <summary>The app's own settings, in settings.json next to the log.</summary>
public sealed class Settings
{
    public List<string> SkinFolders { get; set; } = [];
    public string? LastSkin { get; set; }
    public List<string> VisualFolders { get; set; } = [];
    public List<string> VisualFavourites { get; set; } = [];
    public string? LastVisual { get; set; }
    /// <summary>Seconds after which the next favourite comes by itself; 0 for never.</summary>
    public int VisualSeconds { get; set; }
    /// <summary>A heart next to the song title of a skin while the mouse is over it.</summary>
    public bool TitleHeart { get; set; } = true;
    public bool LikeHotkey { get; set; } = true;
    /// <summary>Open Spotify, minimised, when SMP starts and it isn't running.</summary>
    public bool StartSpotify { get; set; } = true;
    /// <summary>Songs queued from SMP go straight into Spotify's own queue (as before Vis4: no reordering or removing).</summary>
    public bool SpotifyQueue { get; set; }
    /// <summary>The Spotify device last played on from here, to start on when none is active.</summary>
    public string? LastDevice { get; set; }
    /// <summary>Text size everywhere: 0.9 small, 1 normal, 1.15 large, 1.3 larger. A skin may have its own.</summary>
    public double TextScale { get; set; } = 1;
    public static readonly (string Name, double Scale)[] TextSizes = [("Small", 0.9), ("Normal", 1), ("Large", 1.15), ("Larger", 1.3)];
    /// <summary>For skins that have no choice of their own yet.</summary>
    public bool AlwaysOnTop { get; set; } = true;
    public bool LockWindows { get; set; }
    /// <summary>Visualisers change by themselves among the favourites only (when there are any).</summary>
    public bool CycleFavouritesOnly { get; set; } = true;
    /// <summary>The SMP window: where it was (left, top, width, height) and the page it was on.</summary>
    public double[]? WindowBounds { get; set; }
    public string? WindowPage { get; set; }
    /// <summary>First-time setup is finished once a skin has loaded; until then the setup guide shows at start.</summary>
    public bool SetupDone { get; set; }
    /// <summary>Look for a new version once a day (Updates.cs); when it last did, and the newest version the user was told about.</summary>
    public bool CheckUpdates { get; set; } = true;
    public DateTimeOffset UpdateCheckedAt { get; set; }
    public string? UpdateTold { get; set; }
    /// <summary>Closing SMP (from a skin, or Exit) closes the Spotify app on this PC too.</summary>
    public bool CloseSpotifyOnExit { get; set; } = true;
    public List<string> SkinFavourites { get; set; } = [];
    /// <summary>Where your own music is (the Library): Windows' Music folder unless changed in Options.</summary>
    public List<string> MusicFolders { get; set; } = Environment.GetEnvironmentVariable("SKINPLAYER_DATA") == null ? [Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)]
        : Environment.GetEnvironmentVariable("SKINPLAYER_MUSIC") is { Length: > 0 } t ? [t] : []; // tests never look through your real music
    /// <summary>The equaliser for your own files (Library/Equaliser.cs): dB for each of the ten bands, the preset, and switched off.</summary>
    public double[]? Equaliser { get; set; }
    public int EqualiserPreset { get; set; }
    public bool EqualiserOff { get; set; }
    public string? EqualiserPresetName { get; set; }
    /// <summary>The bands as the user last set them by hand: the preset "Custom".</summary>
    public double[]? EqualiserCustom { get; set; }
    /// <summary>WMP's SRS effects (our own version), on your own files: on, width, bass (0-100), and the kind of speaker.</summary>
    public bool Enhance { get; set; }
    public int WowLevel { get; set; } = 50;
    public int BassLevel { get; set; } = 50;
    public int SpeakerSize { get; set; }
    public bool CrossFade { get; set; }
    public int CrossFadeMs { get; set; } = 5000;
    public bool VolumeLevelling { get; set; }
    public int QuietMode { get; set; }
    public int Balance { get; set; }
    /// <summary>Options: how the equaliser's sliders move together (0 alone, 2 loose, 10 tight).</summary>
    public int EqualiserLink { get; set; }
    /// <summary>Tabs of the playlist window beside "Up next".</summary>
    public bool ShowBrowseTab { get; set; } = true;
    public bool ShowLocalTab { get; set; } = true;
    public event Action? Changed;

    static readonly string FilePath = Path.Combine(Log.Folder, "settings.json");
    public static Settings Current { get; } = Load();

    static Settings Load()
    {
        Settings s = new(); bool had = File.Exists(FilePath);
        try { if (had) s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) { Log.Write("settings: " + ex.Message); }
        if (had && !s.SetupDone && s.LastSkin != null) s.SetupDone = true; // used before the setup guide existed: already set up
        if (s.SkinFolders.Count == 0 && FindSkinsFolder() is { } found) s.SkinFolders.Add(found);
        if (s.VisualFolders.Count == 0 && s.SkinFolders.Count > 0 && Path.GetDirectoryName(s.SkinFolders[0]) is { } beside && Directory.Exists(Path.Combine(beside, "Visualisers"))) s.VisualFolders.Add(Path.Combine(beside, "Visualisers"));
        // the program's own Skins and Visualisers folders come first: added files go there; other folders stay as they are
        // an empty Skins/Visualisers folder of another copy of the program (an older build) isn't worth listing
        bool OtherCopy(string f, string mine) => !f.Equals(mine, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(f) is { } d && File.Exists(Path.Combine(d, "SkinPlayer.exe"))
            && (!Directory.Exists(f) || !Directory.EnumerateFileSystemEntries(f).Any());
        s.SkinFolders.RemoveAll(f => OtherCopy(f, AppSkins)); s.VisualFolders.RemoveAll(f => OtherCopy(f, AppVisualisers));
        if (!s.SkinFolders.Contains(AppSkins, StringComparer.OrdinalIgnoreCase)) s.SkinFolders.Insert(0, AppSkins);
        if (!s.VisualFolders.Contains(AppVisualisers, StringComparer.OrdinalIgnoreCase)) s.VisualFolders.Insert(0, AppVisualisers);
        return s;
    }

    /// <summary>"Skins" in the program's folder, or in %LOCALAPPDATA%\SkinPlayer when that can't be written to (Program Files).</summary>
    public static string AppSkins => _appSkins ??= Own("Skins");
    public static string AppVisualisers => _appVisualisers ??= Own("Visualisers");
    static string? _appSkins, _appVisualisers;
    static string Own(string name)
    {
        var p = Path.Combine(AppContext.BaseDirectory, name);
        try { if (File.Exists(Path.Combine(AppContext.BaseDirectory, "installed.txt"))) throw new IOException(); /* put there by the installer: its folder is only for the program */ Directory.CreateDirectory(p); var t = Path.Combine(p, ".write-test"); File.WriteAllText(t, ""); File.Delete(t); return p; }
        catch
        {
            var q = Path.Combine(Log.Folder, name);
            try { Directory.CreateDirectory(q); } catch (Exception ex) { Log.Write($"folder {q}: {ex.Message}"); }
            return q;
        }
    }

    /// <summary>Looks for a folder called Skins with .wmz files in it, beside the program or further up.</summary>
    static string? FindSkinsFolder()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory).Parent; d != null; d = d.Parent) // the program's own one is added anyway
        {
            var p = Path.Combine(d.FullName, "Skins");
            try { if (Directory.Exists(p) && Directory.EnumerateFiles(p, "*.wmz").Any()) return p; } catch { }
        }
        return null;
    }

    public void Save()
    {
        Changed?.Invoke();
        try { Directory.CreateDirectory(Log.Folder); File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { Log.Write("settings: " + ex.Message); }
    }
}
