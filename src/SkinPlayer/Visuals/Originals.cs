using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Web.WebView2.Core;

namespace SkinPlayer.Visuals;

/// <summary>Microsoft's own visualisers (.dll files) and the plug-ins of the user (PlugIns.cs), run by a helper program in a sandbox. If one fails, the app simply doesn't show it.</summary>
public static class Originals
{
    internal sealed record Kind(string Key, string Title, string File, string Class, bool X64 = false);
    static string Media => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) + @"\Windows Media Player\mpvis.dll";

    internal static IEnumerable<Kind> Known()
    {
        yield return new("alchemy", "Alchemy", Media, "{0AA02E8D-F851-4CB0-9F64-BBA9BE7A983D}"); // Bars and Battery can't be had this way: they exist only inside Media Player
        if (_alchemy3D != null) yield return new("3d", "3D Alchemy", _alchemy3D, "{D00D3D66-808B-4127-8635-1229AC08CC6C}");
        foreach (var k in PlugIns.Kinds()) yield return k;
    }
    static string? _alchemy3D;
    const string Alchemy3D = "A9BC64C920CEC0EB0886AAF3DA57C305E06C6C8D3C18F5B441F0904A9BD97DF7"; // only this very file is run, not just any .dll that lies in the folder

    /// <summary>Which of them are on this PC.</summary>
    public static IEnumerable<Visual> Visuals()
    {
        _alchemy3D = null;
        foreach (var folder in Settings.Current.VisualFolders)
            try { foreach (var f in Directory.EnumerateFiles(folder, "mpvis3d.dll", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })) if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))) == Alchemy3D) _alchemy3D = f; } catch { }
        if (File.Exists(Media)) yield return new("film/alchemy/0", "Alchemy", "Microsoft original");
        if (_alchemy3D != null) { int i = 0; foreach (var n in new[] { "Classic", "Kaleidoscope", "Monoliths", "Strange World", "WM Museum" }) yield return new($"film/3d/{i++}", "3D Alchemy: " + n, "Microsoft original"); }
        foreach (var v in PlugIns.Visuals()) yield return v;
    }

    // ---- pictures for the pages that show one ----

    sealed class Viewer(CoreWebView2 page, CoreWebView2SharedBuffer buffer)
    {
        public readonly CoreWebView2 Page = page; public readonly CoreWebView2SharedBuffer Buffer = buffer; readonly nint _at = buffer.Buffer; public string Id = ""; public int W, H, Count; public DateTime Until; public bool Demo;
        /// <summary>A width of -1 says that there won't be any pictures.</summary>
        public unsafe void Write(int w, int h, byte[]? picture) { var p = (int*)_at; picture?.CopyTo(new Span<byte>(p + 4, picture.Length)); p[1] = w; p[2] = h; p[3] = Sum(Id); p[0] = ++Count; }
    }
    const int MostW = 640, MostH = 480;
    static readonly List<Viewer> Viewers = [];
    static readonly HashSet<string> Running = [];
    static readonly Dictionary<string, int> Failed = [];

    /// <summary>A page shows this one, at this size. It repeats that every second or two; without that the helper stops.</summary>
    public static void Show(CoreWebView2 page, string id, int w, int h, bool demo = false)
    {
        Viewer? s; lock (Lock) s = Viewers.Find(x => x.Page == page);
        if (id.Length == 0) { if (s != null) lock (Lock) s.Until = default; return; }
        if (!id.StartsWith("film/") || VisualLibrary.Find(id) == null) return;
        if (s == null) { var b = page.Environment.CreateSharedBuffer(16 + MostW * MostH * 4); s = new(page, b); lock (Lock) Viewers.Add(s); page.PostSharedBufferToScript(b, CoreWebView2SharedBufferAccess.ReadOnly, "{\"what\":\"film\"}"); }
        double k = Math.Min(1, Math.Min((double)MostW / Math.Max(1, w), (double)MostH / Math.Max(1, h)));
        lock (Lock)
        {
            s.Id = id; s.W = Math.Clamp((int)(w * k), 16, MostW); s.H = Math.Clamp((int)(h * k), 16, MostH); s.Until = DateTime.UtcNow.AddSeconds(4); s.Demo = demo;
            if (Failed.GetValueOrDefault(id) >= 2) { s.Write(-1, 0, null); return; }
            var key = id.Split('/')[1]; if (Running.Add(key)) new Thread(() => Work(key)) { IsBackground = true, Name = key }.Start();
        }
    }
    public static void Forget(CoreWebView2? page) { lock (Lock) foreach (var s in Viewers.Where(s => s.Page == page).ToList()) { Viewers.Remove(s); s.Buffer.Dispose(); } }

    static void Work(string key)
    {
        string id = ""; Run? run = null; var clock = Stopwatch.StartNew(); double next = 0;
        try
        {
            while (true)
            {
                int w, h; bool demo;
                lock (Lock)
                {
                    var s = Viewers.Where(s => s.Until > DateTime.UtcNow && s.Id.StartsWith("film/" + key + "/")).MaxBy(s => s.W);
                    if (s == null) { Running.Remove(key); return; } // nobody looks any more
                    (id, w, h, demo) = (s.Id, s.W, s.H, s.Demo);
                }
                run ??= new Run(Known().First(k => k.Key == key)); run.Frame(w, h, int.Parse(id.Split('/')[2]), true, demo);
                lock (Lock) foreach (var s in Viewers.Where(s => s.Id == id)) s.Write(run.W, run.H, run.Picture);
                next = Math.Max(next + 1000 / 33.0, clock.Elapsed.TotalMilliseconds - 30); int wait = (int)(next - clock.Elapsed.TotalMilliseconds); if (wait > 0) Thread.Sleep(wait);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"original visualiser {key} stopped: {ex.Message}");
            lock (Lock) { Running.Remove(key); Failed[id] = Failed.GetValueOrDefault(id) + 1; if (Failed[id] >= 2) foreach (var s in Viewers.Where(s => s.Id == id)) s.Write(-1, 0, null); } // one more try, then give up
        }
        finally { run?.Dispose(); }
    }
    /// <summary>The same sum as in viz.js.</summary>
    static int Sum(string s) { int h = 0; foreach (var c in s) h = unchecked(h * 31 + c); return h; }

    static readonly string Folder = Path.Combine(Log.Folder, "visualiser-helper");
    static readonly object Lock = new();
    static string Prepare(bool x64 = false)
    {
        lock (Lock)
        {
            var exe = Path.Combine(Folder, x64 ? "VisHelper64.exe" : "VisHelper.exe"); using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(x64 ? "Helper64.exe" : "Helper.exe")!; var b = new byte[s.Length]; s.ReadExactly(b);
            if (!File.Exists(exe) || !File.ReadAllBytes(exe).AsSpan().SequenceEqual(b)) { Directory.CreateDirectory(Folder); File.WriteAllBytes(exe, b); }
            Sandbox.LetRead(Folder); return exe;
        }
    }

    /// <summary>One running visualiser.</summary>
    internal sealed class Run : IDisposable
    {
        readonly Sandbox _box; readonly BinaryReader _read; readonly BinaryWriter _write; readonly byte[] _ask = new byte[16 + 8192]; readonly short[] _l = new short[2048], _r = new short[2048];
        public string[] Titles = []; public string Class = ""; public int Capabilities; public byte[] Picture = []; public int W, H, Result;
        public Run(Kind k)
        {
            var exe = Prepare(k.X64); var file = k.File;
            if (k.Key.StartsWith("plug-")) { file = Path.Combine(Folder, k.Key, Path.GetFileName(k.File)); if (!File.Exists(file) || new FileInfo(file).Length != new FileInfo(k.File).Length) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.Copy(k.File, file, true); } } else
            if (!file.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) && !file.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86))) { file = Path.Combine(Folder, Path.GetFileName(k.File)); if (!File.Exists(file) || new FileInfo(file).Length != new FileInfo(k.File).Length) File.Copy(k.File, file, true); }
            _box = new(exe, $"\"{file}\" {k.Class}"); _read = new(_box.FromIt); _write = new(_box.ToIt);
            try
            {
                var hello = Within(15000, () => _read.ReadString()).Split('\n'); if (!hello[0].StartsWith("ok ")) throw new InvalidOperationException(hello[0]);
                var said = hello[0].Split(' '); Capabilities = int.Parse(said[1]); Class = said.Length > 2 ? said[2] : "-"; Titles = hello[1..];
            }
            catch { Dispose(); throw; }
        }
        public int Id => _box.Id;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        public void Frame(int w, int h, int preset, bool playing, bool demo = false)
        {
            if (demo) for (int i = 0; i < 2048; i++) { var (a, b) = DemoTune(_clock.Elapsed.TotalSeconds + i / 44100.0); _l[i] = (short)(a * 32000); _r[i] = (short)(b * 32000); }
            else AudioFeed.Copy(_l, _r); BitConverter.TryWriteBytes(_ask.AsSpan(0), w); BitConverter.TryWriteBytes(_ask.AsSpan(4), h); BitConverter.TryWriteBytes(_ask.AsSpan(8), preset); BitConverter.TryWriteBytes(_ask.AsSpan(12), playing ? 2 : 1);
            Buffer.BlockCopy(_l, 0, _ask, 16, 4096); Buffer.BlockCopy(_r, 0, _ask, 16 + 4096, 4096);
            Within(5000, () =>
            {
                _write.Write(_ask); _write.Flush(); Result = _read.ReadInt32(); W = _read.ReadInt32(); H = _read.ReadInt32(); int n = W * H * 4; if (W is < 1 or > 1024 || H is < 1 or > 1024) throw new InvalidDataException("nonsense from the helper");
                if (Picture.Length != n) Picture = new byte[n]; _read.BaseStream.ReadExactly(Picture); return 0;
            });
        }
        T Within<T>(int ms, Func<T> f) { using var late = new Timer(_ => _box.Dispose(), null, ms, Timeout.Infinite); return f(); } // a visualiser that hangs is ended, and the read fails
        public void Dispose() => _box.Dispose();
    }

    /// <summary>For tests: what each one says about itself, and a picture of each preset.</summary>
    internal static void Probe(string folder)
    {
        if (Environment.GetEnvironmentVariable("SKINPLAYER_BOX") is { } test) // what can a program in the sandbox do?
        {
            var exe = Path.Combine(Path.GetDirectoryName(Prepare())!, "T.exe"); File.Copy(test, exe, true);
            using (var box = new Sandbox(exe, $"\"{Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)}\"")) { Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, "box.txt"), new BinaryReader(box.FromIt).ReadString()); }
            return;
        }
        Directory.CreateDirectory(folder); var log = new System.Text.StringBuilder(); AudioFeed.Pretend = DemoTune; AudioFeed.Want(); Thread.Sleep(500);
        _ = Visuals().ToList(); foreach (var f in Settings.Current.VisualFolders.Select(d => Path.Combine(d, "Plug-ins")).Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.dll"))) log.AppendLine($"{Path.GetFileName(f)}: {PlugIns.Ask(f)}"); _ = Visuals().ToList(); foreach (var k in Known())
            try
            {
                using var run = new Run(k); log.AppendLine($"{k.Key}: capabilities {run.Capabilities}, {string.Join(" | ", run.Titles)}");
                for (int p = 0; p < Math.Min(run.Titles.Length - 1, 5); p++)
                {
                    var t = Stopwatch.StartNew(); for (int i = 0; i < 60; i++) { AudioFeed.Want(); run.Frame(400, 300, p, true); Thread.Sleep(12); }
                    int colours = run.Picture.Chunk(4).Select(c => BitConverter.ToInt32(c)).Distinct().Count(); log.AppendLine($"  {run.Titles[p + 1]}: result 0x{run.Result:X8}, {t.ElapsedMilliseconds / 60.0 - 12:0.0} ms a frame, {colours} colours");
                    var rgb = new byte[run.Picture.Length]; for (int i = 0; i < rgb.Length; i += 4) { rgb[i] = run.Picture[i + 2]; rgb[i + 1] = run.Picture[i + 1]; rgb[i + 2] = run.Picture[i]; rgb[i + 3] = 255; }
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(run.W, run.H, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, rgb, run.W * 4)));
                    using var f = File.Create(Path.Combine(folder, $"{k.Key.Replace(':', '_')}_{p}.png")); enc.Save(f);
                }
            }
            catch (Exception ex) { log.AppendLine($"{k.Key}: {ex.GetType().Name} {ex.Message}"); }
        File.WriteAllText(Path.Combine(folder, "probe.txt"), log.ToString());
    }
    static (float, float) DemoTune(double t) { double b = t * 2 % 1, k = Math.Sin(2 * Math.PI * 55 * b) * Math.Exp(-b * 7) * 0.6, a = Math.Sin(2 * Math.PI * 220 * (1 + (int)(t * 4) % 4 * 0.25) * t) * 0.2, c = Math.Sin(2 * Math.PI * 1760 * t) * 0.06; return ((float)(k + a + c), (float)(k + a * 0.6 - c)); }
}
