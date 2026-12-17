using System.IO.Compression;
using System.Reflection;
using System.Text.Json.Nodes;

namespace SkinPlayer.Visuals;

/// <param name="Id">classic/…, milk/starter/…, milk/mine/… or film/…; what settings remember.</param>
public sealed record Visual(string Id, string Name, string Group, string? File = null)
{
    public JsonObject Json(bool star = false) => new() { ["id"] = Id, ["name"] = Name, ["group"] = Group, ["star"] = star };
}

/// <summary>All visualisers: remakes of WMP's own, the MilkDrop presets that come with the app, and what is in the user's folders.</summary>
public static class VisualLibrary
{
    static readonly string[] Classics = ["Bars/Bars", "Bars/Ocean Mist", "Bars/Fire Storm", "Bars/Scope", "Battery/Rings", "Battery/Embers", "Battery/Prism", "Battery/Pulse",
        "Ambience/Water", "Ambience/Swirl", "Ambience/Bubble", "Ambience/Warp", "Spikes/Spike", "Spikes/Amoeba"];
    static readonly object Lock = new();
    static ZipArchive? _starters;
    static List<Visual> _all = [];
    static Dictionary<string, Visual> _byId = [];

    /// <summary>The list or the favourites changed.</summary>
    public static event Action? Changed;
    public static IReadOnlyList<Visual> All { get { if (_all.Count == 0) Scan(); return _all; } }
    public static Visual? Find(string? id) { _ = All; return id != null ? _byId.GetValueOrDefault(id) : null; }
    public static bool IsFavourite(string id) => Settings.Current.VisualFavourites.Contains(id);

    /// <summary>What the next and previous buttons of skins go through: the favourites, or everything when there are none.</summary>
    public static IReadOnlyList<Visual> Cycle { get { var f = All.Where(v => IsFavourite(v.Id)).ToList(); return f.Count > 0 && Settings.Current.CycleFavouritesOnly ? f : All; } }

    public static void SetFavourite(string id, bool on, Action? quiet = null)
    {
        var f = Settings.Current.VisualFavourites; f.Remove(id); if (on) f.Add(id);
        Settings.Current.Save(); Tell(quiet);
    }
    /// <summary>Tells everyone about a change, except who made it.</summary>
    public static void Tell(Action? quiet = null) { foreach (var a in Changed?.GetInvocationList() ?? []) if (!a.Equals(quiet)) ((Action)a)(); }

    /// <summary>Looks through the folders again.</summary>
    public static void Scan()
    {
        var all = Classics.Select(c => new Visual("classic/" + c, c.Split('/')[1], c.Split('/')[0])).ToList();
        all.AddRange(Originals.Visuals());
        foreach (var folder in Settings.Current.VisualFolders)
            try
            {
                foreach (var f in Directory.EnumerateFiles(folder, "*.milk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
                {
                    var sub = Path.GetRelativePath(folder, f); var inside = Path.GetDirectoryName(sub);
                    all.Add(new("milk/mine/" + sub.Replace('\\', '/'), Tidy(Path.GetFileNameWithoutExtension(f)), string.IsNullOrEmpty(inside) ? "Added" : Path.GetFileName(inside), f));
                }
            }
            catch (Exception ex) { Log.Write($"visualiser folder {folder}: {ex.Message}"); }
        lock (Lock)
        {
            _starters ??= Assembly.GetExecutingAssembly().GetManifestResourceStream("Engine.starters.zip") is { } s ? new ZipArchive(s) : null;
            if (_starters != null) all.AddRange(_starters.Entries.Where(e => e.Name.EndsWith(".json")).Select(e => new Visual("milk/starter/" + e.Name[..^5], Tidy(e.Name[..^5]), "MilkDrop")).OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase));
        }
        _all = [.. all.DistinctBy(v => v.Id)]; _byId = _all.ToDictionary(v => v.Id); Changed?.Invoke();
    }

    static string Tidy(string n) => n.Replace('_', ' ').Trim();

    /// <summary>The text of a MilkDrop preset.</summary>
    public static byte[]? Read(string id)
    {
        if (Find(id) is not { } v) return null;
        try { return v.File != null ? File.ReadAllBytes(v.File) : id.StartsWith("milk/starter/") ? Starter(id["milk/starter/".Length..] + ".json") : null; }
        catch (Exception ex) { Log.Write($"visualiser {v.Name}: {ex.Message}"); return null; }
    }

    static byte[]? Starter(string name)
    {
        lock (Lock) { using var s = _starters?.GetEntry(name)?.Open(); if (s == null) return null; var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }
    }

    // ---- small pictures for the chooser ----

    static readonly string Thumbs = Path.Combine(Log.Folder, "visualiser-thumbs");
    static string ThumbFile(Visual v) => Path.Combine(Thumbs, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(v.Id + (v.File != null ? "|" + File.GetLastWriteTimeUtc(v.File).Ticks : ""))))[..32] + ".jpg");
    public static byte[]? Thumb(string id)
    {
        if (Find(id) is not { } v) return null;
        if (id.StartsWith("milk/starter/") && Starter(id["milk/starter/".Length..] + ".jpg") is { } b) return b;
        try { var f = ThumbFile(v); return File.Exists(f) ? File.ReadAllBytes(f) : null; } catch { return null; }
    }
    public static void SaveThumb(string id, byte[] jpg) { if (Find(id) is { } v) try { Directory.CreateDirectory(Thumbs); File.WriteAllBytes(ThumbFile(v), jpg); } catch (Exception ex) { Log.Write("visualiser picture: " + ex.Message); } }
}
