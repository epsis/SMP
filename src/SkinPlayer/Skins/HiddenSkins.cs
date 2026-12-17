using System.Text.Json;

namespace SkinPlayer.Skins;

/// <summary>
/// Skins taken out of the library: content hash -> name. In a file of its own (hidden-skins.json), as an older SMP
/// would drop it from settings.json when saving. No skin file is changed by this.
/// </summary>
public static class HiddenSkins
{
    static readonly string FilePath = Path.Combine(Log.Folder, "hidden-skins.json");
    static readonly Dictionary<string, string> _all = Load();
    static bool _changed;

    public static IReadOnlyDictionary<string, string> All { get { lock (_all) return new Dictionary<string, string>(_all); } }
    public static bool Has(string hash) { lock (_all) return _all.ContainsKey(hash); }
    public static void Hide(SkinCard c) { lock (_all) { _all[c.Hash] = c.Name; Save(); } }
    public static void Show(string hash) { lock (_all) if (_all.Remove(hash)) { _changed = true; Save(); } }
    /// <summary>True once after a skin came back.</summary>
    public static bool TakeChanged() { var c = _changed; _changed = false; return c; }

    static Dictionary<string, string> Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? []; }
        catch (Exception ex) { Log.Write("hidden skins: " + ex.Message); }
        return [];
    }
    static void Save()
    {
        try { Directory.CreateDirectory(Log.Folder); File.WriteAllText(FilePath, JsonSerializer.Serialize(_all, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { Log.Write("hidden skins: " + ex.Message); }
    }
}
