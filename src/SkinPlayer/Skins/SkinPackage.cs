using System.Text.RegularExpressions;
using System.IO.Compression;
using System.Text;

namespace SkinPlayer.Skins;

/// <summary>
/// A .wmz skin read into memory. Nothing is unpacked to disk. Reads the zip's central directory itself because
/// some real skins have damaged local headers that System.IO.Compression refuses to open.
/// </summary>
public sealed class SkinPackage
{
    const long MaxTotal = 256L << 20;
    static readonly Encoding Ansi = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);

    public string Name { get; }
    public string FilePath { get; }
    public string Definition { get; }
    public string DefinitionName { get; }
    public IReadOnlyCollection<string> FileNames => _files.Keys;

    public SkinPackage(string path)
    {
        FilePath = path;
        Name = Path.GetFileNameWithoutExtension(path);
        ReadZip(File.ReadAllBytes(path));

        // A few archives carry two .wms files: prefer the one named like the skin, then the one whose pictures are all here.
        var wms = _files.Where(f => f.Key.EndsWith(".wms", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => Path.GetFileNameWithoutExtension(f.Key).Equals(Name, StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => Regex.Matches(Decode(f.Value), @"[\w\-. ]+\.(bmp|gif|png|jpe?g)", RegexOptions.IgnoreCase).Count(m => !_files.ContainsKey(m.Value.Trim())))
            .ThenByDescending(f => f.Value.Length).FirstOrDefault();
        if (wms.Value == null) throw new InvalidDataException("This file has no skin definition (.wms) in it.");
        Definition = Decode(wms.Value); DefinitionName = BaseName(wms.Key);
    }

    public byte[]? Get(string name) => _files.GetValueOrDefault(BaseName(name));

    public Dictionary<string, string> Scripts() =>
        _files.Where(f => f.Key.EndsWith(".js", StringComparison.OrdinalIgnoreCase)).ToDictionary(f => f.Key.ToLowerInvariant(), f => Decode(f.Value));

    static string BaseName(string n) => n[(n.LastIndexOfAny(['/', '\\']) + 1)..];

    static string Decode(byte[] b)
    {
        if (b.Length > 1 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
        if (b.Length > 1 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
        if (b.Length > 2 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
        if (b.Length > 3 && b[1] == 0 && b[3] == 0) return Encoding.Unicode.GetString(b);
        return Ansi.GetString(b);
    }

    void ReadZip(byte[] z)
    {
        int U16(long o) => BitConverter.ToUInt16(z, checked((int)o));
        long U32(long o) => BitConverter.ToUInt32(z, checked((int)o));

        int end = z.Length - 22;
        while (end >= 0 && U32(end) != 0x06054b50) end--;
        if (end < 0) throw new InvalidDataException("This isn't a valid .wmz file.");

        long p = U32(end + 16), total = 0;
        for (int i = 0, n = U16(end + 10); i < n && U32(p) == 0x02014b50; i++)
        {
            int method = U16(p + 10), nameLen = U16(p + 28);
            long packed = U32(p + 20), size = U32(p + 24), local = U32(p + 42);
            var name = BaseName(Ansi.GetString(z, (int)p + 46, nameLen));
            p += 46 + nameLen + U16(p + 30) + U16(p + 32);
            if (name == "" || size == 0) continue;
            if ((total += size) > MaxTotal) throw new InvalidDataException("This skin is too big.");

            try
            {
                long data = local + 30 + U16(local + 26) + U16(local + 28);
                var raw = new MemoryStream(z, checked((int)data), checked((int)packed));
                var content = new byte[size];
                using Stream src = method switch { 0 => raw, 8 => new DeflateStream(raw, CompressionMode.Decompress), _ => throw new InvalidDataException("method " + method) };
                src.ReadExactly(content);
                _files.TryAdd(name, content);
            }
            catch (Exception ex) { Log.Write($"skin {Name}: couldn't read {name}: {ex.Message}"); }
        }
    }
}
