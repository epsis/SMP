using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SkinPlayer.Skins;

/// <summary>
/// A rough picture of a skin in a few milliseconds: the pictures of its main view laid on top of each other, without running
/// any of its scripts. Shown in the gallery until the real preview is ready. Safe on any thread.
/// </summary>
public static partial class QuickPicture
{
    [GeneratedRegex(@"<!--.*?-->|<(/?)(\w+)((?:[^>""']|""[^""]*""|'[^']*')*?)(/?)>", RegexOptions.Singleline)] private static partial Regex Tags();
    [GeneratedRegex(@"([\w]+)\s*=\s*(?:""([^""]*)""|'([^']*)')")] private static partial Regex Attributes();

    /// <summary>Strips with all the digits of a clock, of which a skin shows one at a time.</summary>
    [GeneratedRegex(@"num|digit|timer|clock|lcd", RegexOptions.IgnoreCase)] private static partial Regex Digits();

    sealed record Piece(int X, int Y, int Z, int Order, string Image, string? Key, string? Clip);

    public static BitmapSource? Make(SkinPackage skin)
    {
        BitmapSource? first = null;
        foreach (var view in Views(skin.Definition).OrderByDescending(v => v.Main))
            if (Draw(skin, view.Pieces) is { } b) { if (view.Main || b.PixelWidth * b.PixelHeight > 20000) return b; first ??= b; }
        return first;
    }

    static List<(bool Main, List<Piece> Pieces)> Views(string wms)
    {
        var views = new List<(bool, List<Piece>)>(); List<Piece>? now = null;
        var stack = new Stack<(string Tag, int X, int Y, int Z, bool Shown)>();
        foreach (Match m in Tags().Matches(wms))
        {
            var tag = m.Groups[2].Value.ToLowerInvariant(); if (tag == "") continue;
            if (m.Groups[1].Value != "") { if (stack.Any(s => s.Tag == tag)) while (stack.Pop().Tag != tag) { } if (tag == "view") now = null; continue; }
            var a = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match t in Attributes().Matches(m.Groups[3].Value)) a.TryAdd(t.Groups[1].Value, t.Groups[2].Value + t.Groups[3].Value);
            if (tag == "view") { now = []; views.Add((a.GetValueOrDefault("id", "").Contains("main", StringComparison.OrdinalIgnoreCase), now)); stack.Clear(); }
            if (now == null) continue;
            var up = stack.Count > 0 ? stack.Peek() : ("", 0, 0, 0, true);
            bool placed = Number(a, "left", out int x) & Number(a, "top", out int y), shown = up.Item5 && placed && !a.GetValueOrDefault("visible", "true").Equals("false", StringComparison.OrdinalIgnoreCase) && a.GetValueOrDefault("alphaBlend", "255") != "0";
            Number(a, "zIndex", out int z); if (tag == "view") { x = y = 0; shown = true; }
            x += up.Item2; y += up.Item3; z = up.Item4 * 10 + Math.Clamp(z, -9, 9);
            var image = tag is "view" or "subview" ? a.GetValueOrDefault("backgroundImage") : tag is "button" or "buttongroup" ? a.GetValueOrDefault("image") : null;
            if (shown && !string.IsNullOrEmpty(image) && !Digits().IsMatch(image)) now.Add(new(x, y, tag == "view" ? int.MinValue : z, now.Count, image, a.GetValueOrDefault("transparencyColor"), a.GetValueOrDefault("clippingColor")));
            if (m.Groups[4].Value == "") stack.Push((tag, x, y, z, shown));
        }
        return views;
    }

    static bool Number(Dictionary<string, string> a, string name, out int v)
    {
        v = 0; if (!a.TryGetValue(name, out var s)) return true;
        bool ok = double.TryParse(s, CultureInfo.InvariantCulture, out var d); v = ok ? (int)Math.Clamp(d, -5000, 5000) : 0; return ok;
    }

    static BitmapSource? Draw(SkinPackage skin, List<Piece> pieces)
    {
        var parts = pieces.OrderBy(p => p.Z).ThenBy(p => p.Order).Take(80).Select(p => (p, b: Load(skin, p))).Where(x => x.b != null).Select(x => (x.p.X, x.p.Y, b: x.b!, W: x.b!.PixelWidth, H: x.b!.PixelHeight)).ToList();
        if (parts.Count == 0) return null;
        var main = parts.MaxBy(p => p.W * p.H); // the biggest picture sets the frame; hidden drawers often lie outside it
        int w = main.W, h = main.H; if (w is < 20 or > 2400 || h is < 20 or > 2400) return null;
        var o = new byte[w * h * 4];
        foreach (var (X, Y, b, W, H) in parts)
        {
            var px = new byte[W * H * 4]; b.CopyPixels(px, W * 4, 0); int dx = X - main.X, dy = Y - main.Y;
            for (int y = Math.Max(0, -dy); y < H && y + dy < h; y++)
                for (int x = Math.Max(0, -dx); x < W && x + dx < w; x++)
                {
                    int s = (y * W + x) * 4, d = ((y + dy) * w + x + dx) * 4, al = px[s + 3]; if (al == 0) continue;
                    int under = o[d + 3] * (255 - al) / 255, sum = al + under;
                    for (int c = 0; c < 3; c++) o[d + c] = (byte)((px[s + c] * al + o[d + c] * under) / sum);
                    o[d + 3] = (byte)sum;
                }
        }
        var r = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, o, w * 4); r.Freeze(); return r;
    }

    static Color? Read(string? s) { try { return string.IsNullOrEmpty(s) || s == "auto" ? null : (Color)ColorConverter.ConvertFromString(s); } catch { return null; } }
    static bool Same(Color? c, byte[] px, int i) => c is { } k && px[i] == k.B && px[i + 1] == k.G && px[i + 2] == k.R;

    static BitmapSource? Load(SkinPackage skin, Piece p)
    {
        try
        {
            if (skin.Get(p.Image) is not { } bytes) return null;
            var b = new FormatConvertedBitmap(BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0], PixelFormats.Bgra32, null, 0);
            var px = new byte[b.PixelWidth * b.PixelHeight * 4]; b.CopyPixels(px, b.PixelWidth * 4, 0);
            Color? key = Read(p.Key), clip = Read(p.Clip);
            for (int i = 0; i < px.Length; i += 4)
                if ((px[i] == 255 && px[i + 1] == 0 && px[i + 2] == 255) || Same(key, px, i) || Same(clip, px, i)) px[i + 3] = 0;
            return BitmapSource.Create(b.PixelWidth, b.PixelHeight, 96, 96, PixelFormats.Bgra32, null, px, b.PixelWidth * 4);
        }
        catch { return null; }
    }
}
