using System.Security.Cryptography;
using System.Text.Json;

namespace SkinPlayer.Visuals;

/// <summary>
/// Visualiser plug-ins the user added (Visualisers\Plug-ins\*.dll): old programs made for Windows Media Player or Winamp. They run
/// only in the helper, in its sandbox. What is inside one has to be asked of the plug-in itself, so that is done once and remembered.
/// </summary>
public static class PlugIns
{
    /// <param name="Error">Why it can't be used; null when it can.</param>
    public sealed record Info(string Title, string[] Names, string Class, bool X64, string? Error);
    static readonly string Remembered = Path.Combine(Log.Folder, "visualiser-helper", "plug-ins.json");
    static readonly object Lock = new();
    static readonly HashSet<string> Asking = [];
    static Dictionary<string, Info>? _known;
    static List<(string Key, string File, Info Info)> _found = [];

    internal static IEnumerable<Originals.Kind> Kinds() { lock (Lock) return [.. _found.Where(f => f.Info.Error == null).Select(f => new Originals.Kind(f.Key, f.Info.Title, f.File, f.Info.Class, f.Info.X64))]; }

    /// <summary>The plug-ins in the user's folders. New ones are looked into in the background; the list is made again when that is done.</summary>
    public static IEnumerable<Visual> Visuals()
    {
        var found = new List<(string, string, Info)>(); var fresh = new List<string>();
        foreach (var folder in Settings.Current.VisualFolders)
            try
            {
                var at = Path.Combine(folder, "Plug-ins"); if (!Directory.Exists(at)) continue;
                foreach (var f in Directory.EnumerateFiles(at, "*.dll").Order(StringComparer.CurrentCultureIgnoreCase))
                { var key = Key(f); if (found.Any(x => x.Item1 == key)) continue; if (Known(key) is { } i) found.Add((key, f, i)); else fresh.Add(f); }
            }
            catch (Exception ex) { Log.Write($"plug-ins in {folder}: {ex.Message}"); }
        lock (Lock) _found = found;
        if (fresh.Count > 0) Task.Run(() => { if (fresh.Count(f => Ask(f) != null) > 0) VisualLibrary.Scan(); });
        foreach (var (key, _, i) in found.Where(f => f.Item3.Error == null))
            for (int n = 0; n < i.Names.Length; n++) yield return new($"film/{key}/{n}", i.Names.Length == 1 ? i.Title : $"{i.Title}: {i.Names[n]}", "Plug-ins");
    }

    static string Key(string file) => "plug-" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))[..16].ToLowerInvariant();
    static Info? Known(string key)
    {
        lock (Lock)
        {
            if (_known == null) try { _known = JsonSerializer.Deserialize<Dictionary<string, Info>>(File.ReadAllText(Remembered)); } catch { }
            return (_known ??= []).GetValueOrDefault(key);
        }
    }

    /// <summary>What is in this plug-in. It is started for that, in the sandbox. Null when that is being done already.</summary>
    public static Info? Ask(string file)
    {
        var key = Key(file); if (Known(key) is { } had) return had;
        lock (Lock) if (!Asking.Add(key)) return null;
        Info info;
        try
        {
            bool x64 = Machine(file) == 0x8664;
            using var run = new Originals.Run(new(key, Path.GetFileName(file), file, "-", x64));
            var title = Clean(run.Titles.FirstOrDefault()); if (title == "") title = Path.GetFileNameWithoutExtension(file);
            info = new(title, [.. run.Titles.Skip(1).Select(Clean).DefaultIfEmpty(title)], run.Class, x64, null);
        }
        catch (Exception ex) { info = new(Path.GetFileNameWithoutExtension(file), [], "", false, ex is InvalidOperationException && ex.Message.StartsWith("no ") ? ex.Message[3..] : "it stopped right away"); }
        Log.Write($"plug-in {Path.GetFileName(file)}: {info.Error ?? $"{info.Title}, {info.Names.Length} visualiser(s)"}");
        lock (Lock)
        {
            Asking.Remove(key); _known![key] = info;
            try { Directory.CreateDirectory(Path.GetDirectoryName(Remembered)!); File.WriteAllText(Remembered, JsonSerializer.Serialize(_known)); } catch (Exception ex) { Log.Write("plug-ins: " + ex.Message); }
        }
        return info;
    }
    static string Clean(string? s) { s = new string([.. (s ?? "").Where(c => !char.IsControl(c))]).Trim(); return s.Length > 80 ? s[..80] : s; }

    /// <summary>0x14C for 32-bit and 0x8664 for 64-bit programs; 0 when it isn't a program.</summary>
    public static int Machine(string file) => Machine(File.ReadAllBytes(file));
    public static int Machine(byte[] b)
    {
        int pe = b.Length > 0x40 && b[0] == 'M' && b[1] == 'Z' ? BitConverter.ToInt32(b, 0x3C) : -1;
        return pe < 0 || pe > b.Length - 6 || BitConverter.ToUInt32(b, pe) != 0x4550 ? 0 : BitConverter.ToUInt16(b, pe + 4);
    }
}
