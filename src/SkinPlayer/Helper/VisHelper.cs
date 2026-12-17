// Runs one original visualiser, a plug-in for Windows Media Player (a COM .dll) or for Winamp (vis_*.dll), and hands its pictures back through a pipe.
// Started by the app inside an AppContainer without any capabilities: no network, no writing of files, no reading of the user's files.
// Built twice, for 32-bit and 64-bit plug-ins, with the C# compiler that is part of Windows, so this file keeps to C# 5.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

static class VisHelper
{
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct Levels { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2048)] public byte[] Frequency; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2048)] public byte[] Wave; public int State; public long Time; }

    [ComImport, Guid("D3984C13-C3CB-48e2-8BE5-5168340B4F35"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEffects
    {
        [PreserveSig] int Render(ref Levels l, IntPtr dc, ref Rect r);
        [PreserveSig] int MediaInfo(int channels, int rate, [MarshalAs(UnmanagedType.BStr)] string title);
        [PreserveSig] int GetCapabilities(out int c);
        [PreserveSig] int GetTitle([MarshalAs(UnmanagedType.BStr)] out string t);
        [PreserveSig] int GetPresetTitle(int i, [MarshalAs(UnmanagedType.BStr)] out string t);
        [PreserveSig] int GetPresetCount(out int n);
        [PreserveSig] int SetCurrentPreset(int i);
        [PreserveSig] int GetCurrentPreset(out int i);
        [PreserveSig] int DisplayPropertyPage(IntPtr w);
        [PreserveSig] int GoFullscreen(int on);
        [PreserveSig] int RenderFullScreen(ref Levels l);
    }
    [ComImport, Guid("695386EC-AA3C-4618-A5E1-DD9A8B987632"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEffects2 // continues IEffects
    {
        [PreserveSig] int Render(ref Levels l, IntPtr dc, ref Rect r); [PreserveSig] int a2(int a, int b, IntPtr c); [PreserveSig] int a3(IntPtr a); [PreserveSig] int a4(IntPtr a); [PreserveSig] int a5(int a, IntPtr b); [PreserveSig] int a6(IntPtr a);
        [PreserveSig] int a7(int a); [PreserveSig] int a8(IntPtr a); [PreserveSig] int a9(IntPtr a); [PreserveSig] int a10(int a); [PreserveSig] int a11(IntPtr a);
        [PreserveSig] int SetCore(IntPtr core);
        [PreserveSig] int Create(IntPtr window);
        [PreserveSig] int Destroy();
        [PreserveSig] int NotifyNewMedia(IntPtr media);
        [PreserveSig] int OnWindowMessage(uint m, IntPtr w, IntPtr l, ref IntPtr result);
        [PreserveSig] int RenderWindowed(ref Levels l, int required);
    }
    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFactory { [PreserveSig] int CreateInstance(IntPtr outer, ref Guid id, out IntPtr o); [PreserveSig] int Lock(int on); }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetClass(ref Guid cls, ref Guid id, out IntPtr o);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string f, IntPtr z, int flags);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr m, string n);
    [DllImport("kernel32")] static extern int SetErrorMode(int m);
    [DllImport("user32")] static extern bool PrintWindow(IntPtr w, IntPtr dc, int flags);

    sealed class Stage : Form
    {
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80; return p; } } // never active, not in the taskbar
        public Stage() { FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; Location = new Point(-30000, -30000); }
        protected override void OnPaintBackground(PaintEventArgs e) { }
    }

    [STAThread]
    static void Main(string[] args)
    {
        SetErrorMode(0x8003); // no "has stopped working" windows
        var input = new BinaryReader(Console.OpenStandardInput()); var output = new BinaryWriter(new BufferedStream(Console.OpenStandardOutput(), 1 << 16));
        IEffects fx = null; IEffects2 fx2 = null; Winamp amp = null; int caps = 0; bool windowed = false; Stage stage = null;
        try
        {
            var module = LoadLibraryEx(args[0], IntPtr.Zero, 8); if (module == IntPtr.Zero) throw new Exception("can't load the file (" + Marshal.GetLastWin32Error() + ")");
            var header = GetProcAddress(module, "winampVisGetHeader"); if (header != IntPtr.Zero)
            {
                amp = new Winamp(header, module, Path.GetFileName(args[0])); output.Write("ok " + Winamp.Caps + "\n" + amp.Title + "\n" + string.Join("\n", amp.Names)); output.Flush(); goto ready;
            }
            var entry = GetProcAddress(module, "DllGetClassObject"); if (entry == IntPtr.Zero) throw new Exception("this isn't a Media Player visualiser");
            var get = (GetClass)Marshal.GetDelegateForFunctionPointer(entry, typeof(GetClass)); Guid cls;
            if (args[1] != "-") { cls = new Guid(args[1]); fx = Make(get, cls, true); } else fx = Find(get, File.ReadAllBytes(args[0]), out cls); fx2 = fx as IEffects2; fx.GetCapabilities(out caps);
            string title; if (fx.GetTitle(out title) < 0 || title == null) title = ""; int n; if (fx.GetPresetCount(out n) < 0) n = 1; var names = new StringBuilder("ok " + caps + " " + cls.ToString("B") + "\n" + title);
            for (int i = 0; i < Math.Min(n, 200); i++) { string t; if (fx.GetPresetTitle(i, out t) < 0 || t == null) t = "Preset " + (i + 1); names.Append('\n').Append(t); }
            output.Write(names.ToString()); output.Flush();
        }
        catch (Exception ex) { output.Write("no " + ex.Message); output.Flush(); return; }
        fx.MediaInfo(2, 44100, "SMP");
    ready:
        Bitmap bmp = null; int preset = -1; var levels = new Levels { Frequency = new byte[2048], Wave = new byte[2048] }; var clock = System.Diagnostics.Stopwatch.StartNew(); var bytes = new byte[0]; int hr = 0;
        while (true)
        {
            int w, h, want; byte[] pcm;
            try { w = input.ReadInt32(); h = input.ReadInt32(); want = input.ReadInt32(); levels.State = input.ReadInt32(); pcm = input.ReadBytes(8192); } catch (IOException) { return; }
            if (pcm.Length < 8192) return; w = Math.Max(16, Math.Min(1024, w)); h = Math.Max(16, Math.Min(1024, h));
            if (bmp == null || bmp.Width != w || bmp.Height != h)
            {
                if (bmp != null) bmp.Dispose(); bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb); bytes = new byte[w * h * 4];
                if (amp != null) { }
                else if (stage == null && fx2 != null && (caps & 8) != 0) { stage = new Stage(); stage.Size = new Size(w, h); stage.Show(); windowed = fx2.Create(stage.Handle) >= 0; } // it wants a window of its own
                else if (stage != null) stage.Size = new Size(w, h);
            }
            if (want != preset) { preset = want; if (amp != null) amp.Choose(want); else fx.SetCurrentPreset(want); }
            Analyse(pcm, levels); levels.Time = clock.ElapsedTicks * 10000000L / System.Diagnostics.Stopwatch.Frequency;
            var r = new Rect { R = w, B = h };
            using (var g = Graphics.FromImage(bmp))
            {
                var dc = g.GetHdc();
                try { if (amp != null) hr = amp.Render(pcm, levels.Frequency, levels.State == 2, w, h, dc) ? 0 : 1; else if (windowed) { hr = fx2.RenderWindowed(ref levels, 1); Application.DoEvents(); PrintWindow(stage.Handle, dc, 2); } else hr = fx.Render(ref levels, dc, ref r); } finally { g.ReleaseHdc(dc); }
            }
            var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb); Marshal.Copy(d.Scan0, bytes, 0, bytes.Length); bmp.UnlockBits(d);
            for (int i = 0; i < bytes.Length; i += 4) { byte b = bytes[i]; bytes[i] = bytes[i + 2]; bytes[i + 2] = b; bytes[i + 3] = 255; }
            if (amp != null && amp.Over) return; // the plug-in is finished: it closed its window or said so
            try { output.Write(hr); output.Write(w); output.Write(h); output.Write(bytes); output.Flush(); } catch (IOException) { return; }
        }
    }

    static IEffects Make(GetClass get, Guid cls, bool must)
    {
        var id = typeof(IFactory).GUID; IntPtr p; int hr = get(ref cls, ref id, out p); if (must) Check(hr, "class"); if (hr < 0 || p == IntPtr.Zero) return null;
        var factory = Marshal.GetObjectForIUnknown(p) as IFactory; if (factory == null) return null;
        id = typeof(IEffects).GUID; hr = factory.CreateInstance(IntPtr.Zero, ref id, out p); if (must) Check(hr, "create"); return hr < 0 || p == IntPtr.Zero ? null : Marshal.GetObjectForIUnknown(p) as IEffects;
    }

    /// <summary>
    /// Media Player finds the class of a visualiser in the registry, where its installer put it. Nothing is registered here, but the
    /// file has to know its own class: every place in it that could be one is offered to the file, until it makes a visualiser.
    /// </summary>
    static IEffects Find(GetClass get, byte[] file, out Guid cls)
    {
        var tried = new System.Collections.Generic.HashSet<Guid>(); var g = new byte[16];
        for (int i = 0; i + 16 <= file.Length; i += 4) // the compiler puts them at multiples of four
        {
            int kind = file[i + 8] >> 4, version = file[i + 7] >> 4; if (kind < 8 && kind != 0 || version > 8) continue; // what real ones look like
            Buffer.BlockCopy(file, i, g, 0, 16); cls = new Guid(g); if (!tried.Add(cls)) continue;
            var fx = Make(get, cls, false); if (fx != null) return fx;
        }
        throw new Exception("there is no Media Player visualiser in it");
    }

    static void Check(int hr, string what) { if (hr < 0) throw new Exception(what + " failed, 0x" + hr.ToString("X8")); }

    static readonly double[] Re = new double[2048], Im = new double[2048];
    static void Analyse(byte[] pcm, Levels l)
    {
        for (int c = 0; c < 2; c++)
        {
            int at = c * 4096; for (int i = 0; i < 1024; i++) l.Wave[c * 1024 + i] = (byte)(128 + (BitConverter.ToInt16(pcm, at + 2048 + i * 2) >> 8));
            for (int i = 0, j = 0; i < 2048; i++) { Re[j] = BitConverter.ToInt16(pcm, at + i * 2) / 32768.0 * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / 2048)); Im[j] = 0; int b = 1024; while ((j & b) != 0) { j ^= b; b >>= 1; } j |= b; }
            for (int len = 2; len <= 2048; len <<= 1)
            {
                double a = -2 * Math.PI / len, cr = Math.Cos(a), ci = Math.Sin(a); int half = len / 2;
                for (int i = 0; i < 2048; i += len) { double wr = 1, wi = 0; for (int k = 0; k < half; k++) { int p = i + k, q = p + half; double tr = Re[q] * wr - Im[q] * wi, ti = Re[q] * wi + Im[q] * wr; Re[q] = Re[p] - tr; Im[q] = Im[p] - ti; Re[p] += tr; Im[p] += ti; double t = wr * cr - wi * ci; wi = wr * ci + wi * cr; wr = t; } }
            }
            for (int i = 0; i < 1024; i++) { double m = Math.Sqrt(Re[i] * Re[i] + Im[i] * Im[i]) * 4 / 2048, v = (Math.Log10(m + 1e-6) + 3) / 3 * 255; l.Frequency[c * 1024 + i] = (byte)Math.Max(0, Math.Min(255, v)); }
        }
    }
    /// <summary>
    /// A visualiser for Winamp. It opens a window of its own and draws there whenever it is told to. The window is made far off
    /// the screen. Windows throws away what is drawn there, so once it is see-through (and lets clicks through, and never becomes
    /// active) it goes to the corner of the screen, behind everything. What it shows is copied from it. To the plug-in, the window it belongs to is Winamp's.
    /// </summary>
    sealed class Winamp
    {
        public const int Caps = 0x10000;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr GetHeader();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr GetHeaderFor(IntPtr w);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr GetModule(int i);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Call(IntPtr module);
        delegate IntPtr Hook(int code, IntPtr w, IntPtr l);
        delegate bool EachWindow(IntPtr w, IntPtr l);
        [DllImport("user32")] static extern IntPtr SetWindowsHookEx(int what, Hook f, IntPtr m, int thread);
        [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32")] static extern int GetCurrentThreadId();
        [DllImport("kernel32")] static extern int GetCurrentProcessId();
        [DllImport("user32")] static extern bool EnumWindows(EachWindow f, IntPtr l);
        [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr w, out int process);
        [DllImport("user32")] static extern bool IsWindowVisible(IntPtr w);
        [DllImport("user32")] static extern bool IsWindow(IntPtr w);
        [DllImport("user32")] static extern bool GetClientRect(IntPtr w, out Rect r);
        [DllImport("user32")] static extern bool GetWindowRect(IntPtr w, out Rect r);
        [DllImport("user32")] static extern bool SetWindowPos(IntPtr w, IntPtr after, int x, int y, int cx, int cy, int flags);
        [DllImport("user32", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr w, int i);
        [DllImport("user32", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr w, int i, int v);
        [DllImport("user32")] static extern bool SetLayeredWindowAttributes(IntPtr w, int key, byte alpha, int flags);
        const int Away = -30000; bool _hidden;

        /// <summary>Plug-ins ask Winamp things through its window: the answers an ordinary, playing Winamp without a skin gives.</summary>
        sealed class Main : NativeWindow
        {
            readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
            public bool Playing = true;
            public Main() { CreateHandle(new CreateParams { Caption = "1. SMP - Winamp", X = Away, Y = Away, Width = 275, Height = 116, Style = unchecked((int)0x80000000) }); }
            protected override void WndProc(ref Message m)
            {
                if (m.Msg != 0x400) { base.WndProc(ref m); return; }
                switch (m.LParam.ToInt64())
                {
                    case 0: m.Result = (IntPtr)0x2095; break; // Winamp 2.95: no windows of its own around the plug-in's
                    case 104: m.Result = (IntPtr)(Playing ? 1 : 3); break;
                    case 105: m.Result = m.WParam == IntPtr.Zero ? (IntPtr)(int)_clock.ElapsedMilliseconds : (IntPtr)300; break;
                    case 124: m.Result = (IntPtr)1; break; // one song in the list
                    case 126: m.Result = m.WParam == IntPtr.Zero ? (IntPtr)44100 : m.WParam == (IntPtr)1 ? (IntPtr)320 : (IntPtr)2; break;
                    default: m.Result = IntPtr.Zero; break;
                }
            }
        }

        readonly GetModule _get; readonly IntPtr _dll; readonly Hook _hook; readonly Main _main = new Main(); // the hook is called from outside: something here has to hold it
        public readonly string Title; public readonly System.Collections.Generic.List<string> Names = new System.Collections.Generic.List<string>();
        IntPtr _module, _window; int _idle; readonly byte[] _spectrum = new byte[1152], _wave = new byte[1152]; int _w, _h; long _since;
        public bool Over;

        public Winamp(IntPtr header, IntPtr dll, string file)
        {
            _dll = dll; _hook = Watch; SetWindowsHookEx(5, _hook, IntPtr.Zero, GetCurrentThreadId());
            var h = ((GetHeaderFor)Marshal.GetDelegateForFunctionPointer(header, typeof(GetHeaderFor)))(_main.Handle); // newer ones take Winamp's window; to the others it makes no difference
            if (h == IntPtr.Zero) throw new Exception("the plug-in doesn't want to start");
            Title = Text(Marshal.ReadIntPtr(h, IntPtr.Size)); if (Title == "") Title = Path.GetFileNameWithoutExtension(file);
            _get = (GetModule)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(h, IntPtr.Size * 2), typeof(GetModule));
            for (int i = 0; i < 100; i++) { var m = _get(i); if (m == IntPtr.Zero) break; var n = Text(Marshal.ReadIntPtr(m)); Names.Add(n == "" ? "Module " + (i + 1) : n); }
            if (Names.Count == 0) throw new Exception("there is no visualiser in it");
        }
        static string Text(IntPtr p) { return p == IntPtr.Zero ? "" : (Marshal.PtrToStringAnsi(p) ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim(); }

        // a module: description, window, dll; seven numbers; the spectrum and the wave, 576 for each of two channels; four functions
        static int Numbers { get { return IntPtr.Size * 3; } }
        static int Data { get { return Numbers + 28 - 4; } }
        static int Functions { get { return Data + 2304; } }
        int Do(int f) { var p = Marshal.ReadIntPtr(_module, Functions + f * IntPtr.Size); return p == IntPtr.Zero ? 0 : ((Call)Marshal.GetDelegateForFunctionPointer(p, typeof(Call)))(_module); }

        public void Choose(int i)
        {
            if (_module != IntPtr.Zero) { Do(3); _module = IntPtr.Zero; } _window = IntPtr.Zero; _idle = 0; Over = false;
            var m = _get(Math.Max(0, Math.Min(Names.Count - 1, i))); Marshal.WriteIntPtr(m, IntPtr.Size, _main.Handle); Marshal.WriteIntPtr(m, IntPtr.Size * 2, _dll);
            Marshal.WriteInt32(m, Numbers, 44100); Marshal.WriteInt32(m, Numbers + 4, 2); _module = m;
            if (Do(1) != 0) { _module = IntPtr.Zero; throw new Exception("the plug-in doesn't start"); }
            Application.DoEvents(); Seek();
        }

        /// <summary>No window of the plug-in's gets onto the screen or becomes the active one.</summary>
        IntPtr Watch(int code, IntPtr w, IntPtr l)
        {
            if (code == 3) // being made
            {
                var c = Marshal.ReadIntPtr(l); int at = IntPtr.Size * 4; // of the description: after the first four, height, width, y, x, style
                var parent = Marshal.ReadIntPtr(c, IntPtr.Size * 3); bool child = (Marshal.ReadInt32(c, at + 16) & 0x40000000) != 0 && parent != IntPtr.Zero && parent != _main_();
                if (!child) { Marshal.WriteInt32(c, at + 8, Away); Marshal.WriteInt32(c, at + 12, Away); }
            }
            else if (code == 5) return (IntPtr)1; // being activated
            return CallNextHookEx(IntPtr.Zero, code, w, l);
        }
        IntPtr _main_() { return _main == null ? IntPtr.Zero : _main.Handle; }

        /// <summary>The plug-in's window: its biggest one.</summary>
        void Seek()
        {
            int me = GetCurrentProcessId(); long most = 0; IntPtr best = IntPtr.Zero;
            EnumWindows((w, l) =>
            {
                int p; GetWindowThreadProcessId(w, out p); if (p != me || w == _main.Handle || !IsWindowVisible(w)) return true;
                Rect r; GetWindowRect(w, out r); if (r.L > Away / 2 && !(w == _window && _hidden)) SetWindowPos(w, IntPtr.Zero, Away, Away, 0, 0, 0x15); // keep size, order; not active
                long size = (long)(r.R - r.L) * (r.B - r.T); if (size > most) { most = size; best = w; } return true;
            }, IntPtr.Zero);
            if (best == _window) return; _window = best; _w = _h = 0; if (best == IntPtr.Zero) return;
            SetWindowLong(best, -16, GetWindowLong(best, -16) & ~0x00CF0000); // no title bar or borders around the picture
            SetWindowLong(best, -20, GetWindowLong(best, -20) & ~0x00040301 | 0x080800A0); // not in the taskbar, never active, see-through for the mouse
            _hidden = SetLayeredWindowAttributes(best, 0, 0, 2); // and for the eye
        }

        [DllImport("user32")] static extern IntPtr GetDC(IntPtr w);
        [DllImport("user32")] static extern int ReleaseDC(IntPtr w, IntPtr dc);
        [DllImport("gdi32")] static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, int how);
        [DllImport("gdi32")] static extern int GetPixel(IntPtr dc, int x, int y);
        int _way, _blank;
        /// <summary>
        /// Ordinary drawing can be read from the window. What the graphics card draws (OpenGL, DirectX) isn't there: Windows has to be asked
        /// for the finished window. Whichever shows nothing for a while is swapped for the other.
        /// </summary>
        bool Copy(IntPtr dc, int w, int h)
        {
            bool ok;
            if (_way == 0) { var from = GetDC(_window); ok = BitBlt(dc, 0, 0, w, h, from, 0, 0, 0x00CC0020); ReleaseDC(_window, from); } else ok = PrintWindow(_window, dc, 3);
            int first = GetPixel(dc, 1, 1); bool blank = true; for (int i = 1; i < 200 && blank; i++) blank = GetPixel(dc, i * 7919 % w, i * 6101 % h) == first;
            if (!blank) _blank = 0; else if (++_blank >= 20) { _way = 1 - _way; _blank = 0; }
            return ok;
        }

        public bool Render(byte[] pcm, byte[] levels, bool playing, int w, int h, IntPtr dc)
        {
            if (_module == IntPtr.Zero) return false; _main.Playing = playing;
            for (int c = 0; c < 2; c++) for (int i = 0; i < 576; i++)
            {
                _wave[c * 576 + i] = playing ? (byte)(BitConverter.ToInt16(pcm, c * 4096 + 2 * (2048 - 576 + i)) >> 8) : (byte)0;
                double v = levels[c * 1024 + i * 1024 / 576] / 255.0; _spectrum[c * 576 + i] = playing ? (byte)(255 * v * v) : (byte)0; // Winamp's climbs less steeply than Media Player's
            }
            Marshal.Copy(_spectrum, 0, _module + Data, 1152); Marshal.Copy(_wave, 0, _module + Data + 1152, 1152);
            if (!IsWindow(_window)) Seek(); else if (++_idle % 30 == 0) Seek();
            if (_window != IntPtr.Zero && (w != _w || h != _h)) { _w = w; _h = h; int at = _hidden ? 0 : Away; SetWindowPos(_window, (IntPtr)1, at, at, w, h, 0x30); Application.DoEvents(); }
            int wait = Math.Min(50, Marshal.ReadInt32(_module, Numbers + 12)); long now = Environment.TickCount; if (now - _since < wait) System.Threading.Thread.Sleep((int)Math.Max(0, wait - (now - _since))); _since = Environment.TickCount;
            if (Do(2) != 0) { Over = true; return false; }
            Application.DoEvents(); if (_window == IntPtr.Zero || !IsWindow(_window)) { if (_idle++ > 300) Over = true; return false; }
            return Copy(dc, w, h);
        }
    }
}
