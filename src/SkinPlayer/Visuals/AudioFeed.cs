using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace SkinPlayer.Visuals;

/// <summary>
/// Listens to what Spotify is playing, so visualisers can move to the music. Nothing is recorded or kept: only the latest
/// 2048 samples are in memory. Windows hands over Spotify's sound alone; when it can't, everything the PC plays is used.
/// Listens only while a visualiser asks for it.
/// </summary>
public static unsafe class AudioFeed
{
    public const int Samples = 2048, Bytes = 16 + Samples * 4; // int count, int live, int rate, int spare, then left and right as 16-bit numbers
    static readonly object Lock = new();
    static readonly List<(CoreWebView2SharedBuffer Buffer, nint At, WeakReference<CoreWebView2> Owner)> Readers = []; // At: the buffer itself only tells the UI thread
    static readonly short[] Left = new short[Samples], Right = new short[Samples];
    static Thread? _thread;
    static DateTime _wantedUntil;
    static int _count; static float _gain = 1, _loud;
    static bool _live;
    public static string Source { get; private set; } = "off";
    /// <summary>Tests hear this instead of Spotify: left and right for a time in seconds.</summary>
    public static Func<double, (float L, float R)>? Pretend { get; set; }

    /// <summary>Gives a page a view of the sound. Call on the UI thread.</summary>
    public static void Share(CoreWebView2 page)
    {
        var b = page.Environment.CreateSharedBuffer(Bytes);
        lock (Lock) { Readers.RemoveAll(r => { if (r.Owner.TryGetTarget(out _)) return false; r.Buffer.Dispose(); return true; }); Readers.Add((b, b.Buffer, new(page))); }
        page.PostSharedBufferToScript(b, CoreWebView2SharedBufferAccess.ReadOnly, "{\"what\":\"sound\"}");
    }

    public static void Forget(CoreWebView2? page)
    {
        lock (Lock) for (int i = Readers.Count - 1; i >= 0; i--) if (!Readers[i].Owner.TryGetTarget(out var o) || o == page) { Readers[i].Buffer.Dispose(); Readers.RemoveAt(i); }
    }

    /// <summary>A visualiser is on screen. Has to be repeated every few seconds.</summary>
    public static void Want()
    {
        _wantedUntil = DateTime.UtcNow.AddSeconds(6);
        lock (Lock) if (_thread == null) { _thread = new Thread(Run) { IsBackground = true, Name = "sound", Priority = ThreadPriority.AboveNormal }; _thread.Start(); }
    }

    static bool Wanted => DateTime.UtcNow < _wantedUntil;

    public static void Copy(short[] left, short[] right) { lock (Lock) { Array.Copy(Left, left, Samples); Array.Copy(Right, right, Samples); } }

    static void Run()
    {
        while (true)
        {
            try { if (Pretend != null) Imagine(Pretend); else Listen(); }
            catch (Exception ex) { Log.Write("sound: " + ex.Message); for (int i = 0; i < 20 && Wanted; i++) Thread.Sleep(100); }
            lock (Lock) if (!Wanted) { _thread = null; Source = "off"; Array.Clear(Left); Array.Clear(Right); Publish(); return; }
        }
    }

    static void Imagine(Func<double, (float L, float R)> f)
    {
        Source = "pretend"; var t = Stopwatch.StartNew(); long done = 0; var l = new float[4410]; var r = new float[4410];
        while (Wanted)
        {
            Thread.Sleep(10); int n = (int)Math.Min(l.Length, t.Elapsed.TotalSeconds * 44100 - done); if (n <= 0) continue;
            for (int i = 0; i < n; i++) (l[i], r[i]) = f((done + i) / 44100.0);
            done += n; Add(l, r, n);
        }
    }

    static void Add(float[] l, float[] r, int n)
    {
        // Spotify's own volume comes along in its sound; level it out, so quiet listening still gives lively pictures
        float peak = 0; for (int i = 0; i < n; i++) peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
        _loud = Math.Max(peak, _loud * MathF.Pow(0.5f, n / (44100f * 4))); // forgets loud moments by half every 4 s
        float want = _loud < 0.0005f ? 1 : Math.Min(60, 0.85f / _loud); _gain = want < _gain ? want : _gain + (want - _gain) * Math.Min(1, n / 44100f);
        int skip = Math.Max(0, n - Samples), m = n - skip;
        lock (Lock)
        {
            Array.Copy(Left, m, Left, 0, Samples - m); Array.Copy(Right, m, Right, 0, Samples - m);
            for (int i = 0; i < m; i++) { Left[Samples - m + i] = (short)Math.Clamp(l[skip + i] * _gain * 32767, -32767, 32767); Right[Samples - m + i] = (short)Math.Clamp(r[skip + i] * _gain * 32767, -32767, 32767); }
            _live = peak > 0.0002f; _count++; Publish();
        }
    }

    static void Publish() // with the lock held
    {
        foreach (var (_, at, _) in Readers)
        {
            var p = (int*)at; p[1] = _live ? 1 : 0; p[2] = 44100;
            Marshal.Copy(Left, 0, at + 16, Samples); Marshal.Copy(Right, 0, at + 16 + Samples * 2, Samples); p[0] = _count;
        }
    }

    // ---- Windows' audio interfaces ----

    static void Listen()
    {
        var spotify = Spotify(); IAudioClient? client = null; bool alone = false;
        if (spotify != 0) try { client = OnlyFrom(spotify); alone = true; } catch (Exception ex) { Log.Write("sound of Spotify alone isn't available: " + ex.Message); }
        client ??= Everything();
        var format = new WaveFormat { Tag = 1, Channels = 2, Rate = 44100, BytesPerSecond = 44100 * 4, Align = 4, Bits = 16 };
        const uint Loopback = 0x20000, Event = 0x40000, Convert = 0x80000000, GoodQuality = 0x08000000;
        Check(client.Initialize(0, Loopback | (alone ? Event : 0) | Convert | GoodQuality, 2000000, 0, &format, null));
        using var ready = new AutoResetEvent(false); if (alone) Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
        var id = typeof(IAudioCaptureClient).GUID; Check(client.GetService(&id, out var service)); var capture = (IAudioCaptureClient)service;
        Check(client.Start()); Source = alone ? "Spotify" : "everything"; Log.Write("visualisers listen to " + (alone ? "Spotify" : "everything this PC plays"));
        var l = new float[8192]; var r = new float[8192]; var still = new float[441]; var checkedAt = DateTime.UtcNow; var heard = Stopwatch.StartNew();
        try
        {
            while (Wanted)
            {
                if (alone) ready.WaitOne(20); else Thread.Sleep(10);
                while (true)
                {
                    Check(capture.GetNextPacketSize(out uint more)); if (more == 0) break;
                    int hr = capture.GetBuffer(out var data, out uint frames, out uint flags, out _, out _); Check(hr); if (frames == 0) break;
                    int n = (int)Math.Min(frames, l.Length); var s = (short*)data; bool silent = (flags & 2) != 0;
                    for (int i = 0; i < n; i++) { l[i] = silent ? 0 : s[i * 2] / 32768f; r[i] = silent ? 0 : s[i * 2 + 1] / 32768f; }
                    Check(capture.ReleaseBuffer(frames)); Add(l, r, n); heard.Restart();
                }
                if (heard.ElapsedMilliseconds > 60) { Array.Clear(still); Add(still, still, still.Length); Thread.Sleep(10); } // nothing arrives while paused
                if (DateTime.UtcNow - checkedAt > TimeSpan.FromSeconds(1)) { checkedAt = DateTime.UtcNow; if (Spotify() != spotify) break; } // closed or started, or a file of yours plays: begin again
            }
        }
        finally { client.Stop(); Marshal.ReleaseComObject(capture); Marshal.ReleaseComObject(client); }
    }

    internal static int OnlyProcess { get; set; } // for tests: listen to this process instead
    /// <summary>True while SMP itself plays one of your files: then visualisers listen to SMP.</summary>
    public static Func<bool>? ListenToMe { get; set; }

    /// <summary>Spotify runs as several processes; the oldest is the parent of the others.</summary>
    static int Spotify()
    {
        if (OnlyProcess != 0) return OnlyProcess;
        if (ListenToMe?.Invoke() == true) return Environment.ProcessId;
        int best = 0; DateTime since = DateTime.MaxValue;
        foreach (var p in Process.GetProcessesByName("Spotify")) using (p) try { if (p.StartTime < since) { since = p.StartTime; best = p.Id; } } catch { }
        return best;
    }

    static IAudioClient OnlyFrom(int process)
    {
        var what = stackalloc int[3] { 1, process, 0 }; // process loopback, whose, including its child processes
        var v = new PropVariant { Type = 65 /* VT_BLOB */, Size = 12, Data = (nint)what };
        var done = new Activated(); var id = typeof(IAudioClient).GUID;
        Check(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", &id, &v, done, out _));
        if (!done.Ready.WaitOne(3000)) throw new TimeoutException("no answer from Windows");
        Check(done.Operation!.GetActivateResult(out int hr, out var o)); Check(hr); return (IAudioClient)o;
    }

    static IAudioClient Everything()
    {
        var all = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
        Check(all.GetDefaultAudioEndpoint(0, 1, out var device)); var id = typeof(IAudioClient).GUID; Check(device.Activate(&id, 23, 0, out var o)); return (IAudioClient)o;
    }

    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct WaveFormat { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort Align, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)] struct PropVariant { public ushort Type, R1, R2, R3; public uint Size; public nint Data; }

    [DllImport("mmdevapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int ActivateAudioInterfaceAsync(string path, Guid* id, PropVariant* how, IActivateAudioInterfaceCompletionHandler done, out IActivateAudioInterfaceAsyncOperation operation);

    sealed class Activated : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public readonly ManualResetEvent Ready = new(false); public IActivateAudioInterfaceAsyncOperation? Operation;
        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation o) { Operation = o; Ready.Set(); return 0; }
    }
    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IAgileObject { }
    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateAudioInterfaceCompletionHandler { [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation o); }
    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateAudioInterfaceAsyncOperation { [PreserveSig] int GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out nint list); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { [PreserveSig] int Activate(Guid* id, int context, nint how, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long buffer, long period, WaveFormat* format, Guid* session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long time);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, WaveFormat* format, nint* closest);
        [PreserveSig] int GetMixFormat(out nint format);
        [PreserveSig] int GetDevicePeriod(out long usual, out long least);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(nint e);
        [PreserveSig] int GetService(Guid* id, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }
    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong time);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
