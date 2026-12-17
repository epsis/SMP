using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace SkinPlayer;

/// <summary>What became of one dropped file.</summary>
/// <param name="Where">The new file or folder, when something was added.</param>
public sealed record Imported(string Name, bool Added, string Note, string? Where = null, bool Skin = false);

/// <summary>
/// Puts dropped files where they belong: skins into the first skin folder, visualisers into the first visualiser folder.
/// Everything is checked first, nothing is overwritten (a clash gets a new name), and nothing is run.
/// </summary>
public static class Importer
{
    const long MostBytes = 300L << 20, MostUnpacked = 600L << 20; const int MostEntries = 20000;

    public static string SkinFolder => Folder(Settings.Current.SkinFolders, "Skins");
    public static string VisualFolder => Folder(Settings.Current.VisualFolders, "Visualisers");
    static string Folder(List<string> list, string name)
    {
        var f = list.FirstOrDefault(Directory.Exists);
        if (f == null) { f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WMP-Spotify", name); Directory.CreateDirectory(f); list.Insert(0, f); Settings.Current.Save(); }
        return f;
    }

    public static List<Imported> Add(IEnumerable<string> paths)
    {
        var done = new List<Imported>();
        foreach (var p in paths)
            try { done.AddRange(Directory.Exists(p) ? AddFolder(p) : AddFile(p)); }
            catch (Exception ex) { Log.Write($"adding {p}: {ex.Message}"); done.Add(new(Path.GetFileName(p), false, "couldn't be added: " + ex.Message)); }
        return done;
    }

    static IEnumerable<Imported> AddFile(string path)
    {
        var name = Path.GetFileName(path); var info = new FileInfo(path);
        if (!info.Exists) return [new(name, false, "not found")];
        if (info.Length > MostBytes) return [new(name, false, "too big")];
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".wmz": return [Skin(name, File.ReadAllBytes(path))];
            case ".wms": return [SkinFromFolder(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path))];
            case ".zip": return FromZip(name, File.ReadAllBytes(path));
            case ".milk": return [Milk(name, File.ReadAllBytes(path), VisualFolder)];
            case ".avs": return [Avs(name, File.ReadAllBytes(path))];
            case ".dll": return [PlugIn(name, File.ReadAllBytes(path))];
            default: return [new(name, false, "not recognised: skins are .wmz, visualisers .milk")];
        }
    }

    /// <summary>A folder can be an unpacked skin, a pack of presets, or just hold such files.</summary>
    static IEnumerable<Imported> AddFolder(string folder)
    {
        var name = Path.GetFileName(folder.TrimEnd('\\', '/'));
        if (Directory.EnumerateFiles(folder, "*.wms").FirstOrDefault() is { } wms) return [SkinFromFolder(folder, Path.GetFileNameWithoutExtension(wms))];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var files = Directory.EnumerateFiles(folder, "*", options).Take(MostEntries + 1).ToList(); if (files.Count > MostEntries) return [new(name, false, "has too many files")];
        var done = new List<Imported>(); var milk = files.Where(f => f.EndsWith(".milk", StringComparison.OrdinalIgnoreCase)).ToList();
        if (milk.Count > 0)
        {
            var target = Path.Combine(VisualFolder, Clean(name)); var tally = new Tally(); // the same pack again lands in the same place, file by file
            foreach (var f in milk) tally.Count(Milk(Path.GetFileName(f), File.ReadAllBytes(f), Path.Combine(target, Path.GetDirectoryName(Path.GetRelativePath(folder, f)) ?? "")));
            CopyPictures(files, folder, target); done.Add(tally.Result(name, target));
        }
        foreach (var f in files.Where(f => !f.EndsWith(".milk", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(f, @"\.(wmz|zip|avs)$", RegexOptions.IgnoreCase))) done.AddRange(AddFile(f));
        return done.Count > 0 ? done : [new(name, false, "has no skins or visualisers")];
    }

    // ---- skins ----

    static Imported Skin(string name, byte[] bytes)
    {
        string? why = SkinProblem(bytes); if (why != null) return new(name, false, why);
        Skins.HiddenSkins.Show(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..32].ToLowerInvariant()); // added again: it's wanted after all
        var target = Path.Combine(SkinFolder, Clean(Path.GetFileNameWithoutExtension(name)) + ".wmz");
        var same = Same(target, bytes); if (same != null) return new(name, false, "is already there", same, true);
        target = Unique(target, ".wmz"); File.WriteAllBytes(target, bytes);
        return new(name, true, Path.GetFileName(target) == Clean(name) ? "added to skins" : $"added to skins as {Path.GetFileName(target)}", target, true);
    }

    static string? SkinProblem(byte[] bytes)
    {
        var temp = Path.Combine(Path.GetTempPath(), "skinplayer-check-" + Guid.NewGuid().ToString("N") + ".wmz");
        try { File.WriteAllBytes(temp, bytes); _ = new Skins.SkinPackage(temp); return null; }
        catch (Exception ex) { return "isn't a working skin: " + ex.Message; }
        finally { try { File.Delete(temp); } catch { } }
    }

    static Imported SkinFromFolder(string folder, string name)
    {
        var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Take(MostEntries + 1).ToList();
        if (files.Count > MostEntries || files.Sum(f => new FileInfo(f).Length) > MostBytes) return new(name, false, "is too big for a skin");
        return Skin(name + ".wmz", Pack(files.Select(f => (Path.GetRelativePath(folder, f), File.ReadAllBytes(f)))));
    }

    static byte[] Pack(IEnumerable<(string Name, byte[] Data)> files)
    {
        var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) foreach (var (n, d) in files) { using var s = z.CreateEntry(n.Replace('\\', '/')).Open(); s.Write(d); }
        return m.ToArray();
    }

    // ---- zip files: a skin, a pack of skins, a pack of presets, or a mixture ----

    static IEnumerable<Imported> FromZip(string name, byte[] bytes)
    {
        ZipArchive zip; try { zip = new ZipArchive(new MemoryStream(bytes)); } catch { return [new(name, false, "isn't a readable zip file")]; }
        using (zip)
        {
            var entries = zip.Entries.Where(e => e.Name.Length > 0).ToList();
            if (entries.Count > MostEntries || entries.Sum(e => e.Length) > MostUnpacked) return [new(name, false, "is too big when unpacked")];
            byte[] Read(ZipArchiveEntry e) { using var s = e.Open(); var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }
            var done = new List<Imported>();
            var skinFolders = entries.Where(e => e.Name.EndsWith(".wms", StringComparison.OrdinalIgnoreCase)).Select(e => Dir(e.FullName)).Distinct().ToList();
            foreach (var d in skinFolders) // an unpacked skin inside the zip
            {
                var own = entries.Where(e => Dir(e.FullName).StartsWith(d, StringComparison.OrdinalIgnoreCase)).Select(e => (e.FullName[d.Length..], Read(e)));
                var skinName = d.Length > 0 && skinFolders.Count > 1 ? Path.GetFileName(d.TrimEnd('/')) : Path.GetFileNameWithoutExtension(name); // one skin: named like the zip
                done.Add(Skin(skinName + ".wmz", Pack(own)));
            }
            foreach (var e in entries.Where(e => e.Name.EndsWith(".wmz", StringComparison.OrdinalIgnoreCase))) done.Add(Skin(e.Name, Read(e)));
            var milk = entries.Where(e => e.Name.EndsWith(".milk", StringComparison.OrdinalIgnoreCase)).ToList();
            if (milk.Count > 0)
            {
                var target = Path.Combine(VisualFolder, Clean(Path.GetFileNameWithoutExtension(name))); var tally = new Tally();
                foreach (var e in milk) tally.Count(Milk(e.Name, Read(e), Path.Combine(target, SafeDir(Dir(e.FullName)))));
                foreach (var e in entries.Where(e => Regex.IsMatch(e.Name, @"\.(jpe?g|png|bmp|tga|dds)$", RegexOptions.IgnoreCase)).Take(2000)) // presets' own textures
                { var to = Path.Combine(target, SafeDir(Dir(e.FullName)), Clean(e.Name)); Directory.CreateDirectory(Path.GetDirectoryName(to)!); if (!File.Exists(to)) File.WriteAllBytes(to, Read(e)); }
                done.Add(tally.Result(name, target));
            }
            foreach (var e in entries.Where(e => e.Name.EndsWith(".avs", StringComparison.OrdinalIgnoreCase))) done.Add(Avs(e.Name, Read(e)));
            return done.Count > 0 ? done : [new(name, false, "has no skins or visualisers in it")];
        }
    }
    static string Dir(string entry) { int i = entry.Replace('\\', '/').LastIndexOf('/'); return i < 0 ? "" : entry[..(i + 1)].Replace('\\', '/'); }
    /// <summary>A folder path from a zip, without ways out of the target folder.</summary>
    static string SafeDir(string d) => Path.Combine(d.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "." && p != "..").Select(Clean).ToArray());

    sealed class Tally
    {
        int _new, _there, _bad;
        public void Count(Imported r) { if (r.Added) _new++; else if (r.Where != null) _there++; else _bad++; }
        public Imported Result(string name, string folder)
        {
            var parts = new List<string>(); if (_new > 0) parts.Add($"{_new} {(_new == 1 ? "preset" : "presets")} added"); if (_there > 0) parts.Add($"{_there} already there"); if (_bad > 0) parts.Add($"{_bad} weren't presets");
            return new(name, _new > 0, parts.Count > 0 ? string.Join(", ", parts) : "has no usable presets", _new + _there > 0 ? folder : null);
        }
    }

    // ---- visualisers ----

    static Imported Milk(string name, byte[] bytes, string folder)
    {
        var text = Encoding.Latin1.GetString(bytes);
        if (bytes.Length > 4 << 20 || text.Contains('\0') || Regex.Matches(text, @"^\s*\w+\s*=", RegexOptions.Multiline).Count < 5) return new(name, false, "isn't a MilkDrop preset");
        Directory.CreateDirectory(folder); var target = Path.Combine(folder, Clean(name));
        var same = Same(target, bytes); if (same != null) return new(name, false, "is already there", same);
        target = Unique(target, ".milk"); File.WriteAllBytes(target, bytes); return new(name, true, "added to the WinAmp visualisers", target);
    }

    static Imported Avs(string name, byte[] bytes)
    {
        if (!Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 32)).StartsWith("Nullsoft AVS Preset")) return new(name, false, "isn't an AVS preset");
        var folder = Path.Combine(VisualFolder, "AVS"); Directory.CreateDirectory(folder); var target = Path.Combine(folder, Clean(name));
        if (Same(target, bytes) is { } same) return new(name, false, "is already there", same);
        target = Unique(target, ".avs"); File.WriteAllBytes(target, bytes); return new(name, true, "kept in Visualisers\\AVS, but AVS presets can't be shown yet", target);
    }

    /// <summary>Visualiser plug-ins of Windows Media Player and Winamp. They are old programs: they run in the helper's sandbox only.</summary>
    static Imported PlugIn(string name, byte[] bytes)
    {
        int machine = Visuals.PlugIns.Machine(bytes); if (machine is not (0x14C or 0x8664)) return new(name, false, "isn't a Windows plug-in");
        var folder = Path.Combine(VisualFolder, "Plug-ins"); Directory.CreateDirectory(folder); var target = Path.Combine(folder, Clean(name));
        if (Same(target, bytes) is { } same) return new(name, false, "is already there", same);
        target = Unique(target, ".dll"); File.WriteAllBytes(target, bytes);
        var info = Visuals.PlugIns.Ask(target); // starts it, in the sandbox
        if (info?.Error is { } why) { File.Delete(target); return new(name, false, "doesn't work as a visualiser plug-in: " + why); }
        return new(name, true, info == null ? "added to the plug-ins" : $"added to the plug-ins: {info.Title}" + (info.Names.Length > 1 ? $", {info.Names.Length} visualisers" : ""), target);
    }

    static void CopyPictures(List<string> files, string from, string to)
    {
        foreach (var f in files.Where(f => Regex.IsMatch(f, @"\.(jpe?g|png|bmp|tga|dds)$", RegexOptions.IgnoreCase)).Take(2000))
        { var t = Path.Combine(to, Path.GetRelativePath(from, f)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); if (!File.Exists(t)) File.Copy(f, t); }
    }

    // ---- names ----

    static string Clean(string n) { foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_'); n = n.Trim().TrimEnd('.'); return n.Length == 0 ? "unnamed" : n; }
    /// <summary>The same file under this name, or with " (2)" and so on: then nothing new is needed.</summary>
    static string? Same(string target, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(target)!; if (!Directory.Exists(dir)) return null; var ext = Path.GetExtension(target); var stem = Path.GetFileNameWithoutExtension(target);
        foreach (var f in Directory.EnumerateFiles(dir, Glob(stem) + "*" + ext))
            if ((Path.GetFileNameWithoutExtension(f) == stem || Regex.IsMatch(Path.GetFileNameWithoutExtension(f), "^" + Regex.Escape(stem) + @" \(\d+\)$")) && new FileInfo(f).Length == bytes.Length && File.ReadAllBytes(f).AsSpan().SequenceEqual(bytes)) return f;
        return null;
    }
    static string Glob(string s) => Regex.Replace(s, @"[*?\[\]]", "?");
    static string Unique(string target, string ext)
    {
        if (!File.Exists(target) && !Directory.Exists(target)) return target;
        var stem = ext.Length > 0 ? target[..^ext.Length] : target;
        for (int i = 2; ; i++) { var t = $"{stem} ({i}){ext}"; if (!File.Exists(t) && !Directory.Exists(t)) return t; }
    }
}
