using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace SkinPlayer.Skins;

/// <summary>
/// Pictures of skins for the gallery. Each skin is opened once, off screen and with the pretend player, and photographed;
/// the picture is kept in the thumbs folder under the skin file's hash, so a changed file gets a new one.
/// </summary>
public static class SkinThumbs
{
    const int Version = 2; // raise it when skins look different after an engine change
    static readonly string Folder = Path.Combine(Log.Folder, "thumbs"), IndexFile = Path.Combine(Folder, "index.json");
    // file name, size and date -> hash, so unchanged files needn't be read again
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Index = LoadIndex();
    static int _indexed;

    static System.Collections.Concurrent.ConcurrentDictionary<string, string> LoadIndex()
    {
        try { if (File.Exists(IndexFile)) return new(System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(IndexFile))!); } catch { }
        return new();
    }

    public static void SaveIndex()
    {
        if (Interlocked.Exchange(ref _indexed, 0) == 0) return;
        try { Directory.CreateDirectory(Folder); File.WriteAllText(IndexFile, System.Text.Json.JsonSerializer.Serialize(Index)); } catch (Exception ex) { Log.Write("preview index: " + ex.Message); }
    }

    public static string FileFor(string skin) => Path.Combine(Folder, $"{Hash(skin)}-v{Version}.png");

    /// <summary>What tells skins apart: the file's contents, or its path when it can't be read.</summary>
    public static string HashOf(string skin) { try { return Hash(skin); } catch (Exception ex) { Log.Write($"reading {Path.GetFileName(skin)}: {ex.Message}"); return skin; } }

    static string Hash(string skin)
    {
        var info = new FileInfo(skin);
        return Index.GetOrAdd($"{skin}|{info.Length}|{info.LastWriteTimeUtc.Ticks}", _ =>
        {
            _indexed = 1; using var f = File.OpenRead(skin); return Convert.ToHexString(SHA256.HashData(f))[..32].ToLowerInvariant();
        });
    }

    /// <summary>This skin was tried before and had nothing to show.</summary>
    public static bool HasNone(string file) => File.Exists(file + ".none");

    public static BitmapImage? Read(string file, int maxWidth = 0)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var b = new BitmapImage();
            var bytes = File.ReadAllBytes(file); // a .png says how wide it is in bytes 16 to 19
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = new MemoryStream(bytes);
            if (maxWidth > 0 && bytes.Length > 20 && ((bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19]) > maxWidth) b.DecodePixelWidth = maxWidth;
            b.EndInit(); b.Freeze();
            return b;
        }
        catch { return null; }
    }

    /// <summary>Photographs the skin's main window. UI thread only. False when there was nothing to see.</summary>
    public static async Task<bool> MakeAsync(string skin, string file)
    {
        SkinSession? session = null;
        try
        {
            var package = await Task.Run(() => new SkinPackage(skin));
            session = new SkinSession(package, new DemoPlayer()) { IsTest = true, Quiet = true }; // quiet: its clock runs Speed times faster
            bool ended = false; session.Ended += _ => ended = true;
            session.Start();
            for (int i = 0; i < 160 && !ended && !session.Windows.Any(w => w.EngineReady && w.IsPlaced); i++) await Task.Delay(50);
            BitmapSource? best = null;
            for (int look = 0; look < 6 && !ended; look++) // opening animations can take a while: wait until it holds still
            {
                await Task.Delay(look == 0 ? 1000 : 300);
                var w = session.Windows.Where(x => x.IsPlaced && x.EngineReady).OrderByDescending(x => x.ViewId.Equals(session.MainViewId, StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(x => x.ViewId.Contains("main", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
                if (w == null) continue;
                var now = await ShootAsync(w); if (now == null) continue;
                bool still = best != null && Alike(best, now); best = now; if (still) break;
            }
            Directory.CreateDirectory(Folder);
            if (best == null) { File.WriteAllText(file + ".none", ""); return false; }
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(best));
            using (var o = File.Create(file + ".tmp")) png.Save(o);
            File.Move(file + ".tmp", file, true);
            return true;
        }
        catch (Exception ex) { Log.Write($"preview of {Path.GetFileName(skin)}: {ex.Message}"); return false; }
        finally { session?.End(false); }
    }

    static async Task<BitmapSource?> ShootAsync(SkinWindow w)
    {
        using var ms = new MemoryStream();
        var shot = w.Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
        if (await Task.WhenAny(shot, Task.Delay(5000)) != shot) return null;
        await shot; ms.Position = 0;
        return Trim(new FormatConvertedBitmap(BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0));
    }

    /// <summary>Cuts off the see-through border; null when nothing is left.</summary>
    static BitmapSource? Trim(BitmapSource b)
    {
        int w = b.PixelWidth, h = b.PixelHeight, l = w, t = h, r = -1, d = -1; var px = new byte[w * h * 4]; b.CopyPixels(px, w * 4, 0);
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (px[(y * w + x) * 4 + 3] > 8) { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); d = Math.Max(d, y); }
        if (r - l < 8 || d - t < 8) return null;
        var c = new CroppedBitmap(b, new Int32Rect(l, t, r - l + 1, d - t + 1)); c.Freeze(); return c;
    }

    /// <summary>True when at most a fifth of the picture changed (the visualiser and texts always move a bit).</summary>
    static bool Alike(BitmapSource a, BitmapSource b)
    {
        if (Math.Abs(a.PixelWidth - b.PixelWidth) > 4 || Math.Abs(a.PixelHeight - b.PixelHeight) > 4) return false;
        int w = Math.Min(a.PixelWidth, b.PixelWidth), h = Math.Min(a.PixelHeight, b.PixelHeight), n = 0, diff = 0;
        byte[] p = new byte[w * h * 4], q = new byte[w * h * 4]; var area = new Int32Rect(0, 0, w, h); a.CopyPixels(area, p, w * 4, 0); b.CopyPixels(area, q, w * 4, 0);
        for (int i = 0; i < p.Length; i += 28) { if (p[i + 3] < 8 && q[i + 3] < 8) continue; n++; if (Math.Abs(p[i] - q[i]) + Math.Abs(p[i + 1] - q[i + 1]) + Math.Abs(p[i + 2] - q[i + 2]) > 60) diff++; }
        return diff * 5 < n;
    }
}
