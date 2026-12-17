using System.Text;
using SkinPlayer.Library;
using Windows.Media.Audio;

namespace SkinPlayer.Skins;

/// <summary>
/// "--eqtest &lt;folder&gt; [real song…]": plays test sounds (and the songs given) muted and listens to what comes out at the very end,
/// after everything that is done to the sound. Nothing is taken off or added to the numbers: what is measured is what is heard.
/// The results are in eqtest.txt; a line with "BAD" is a fault.
/// </summary>
public static class SoundTest
{
    const int Fs = 48000;

    public static async Task RunAsync(string dir, string[] songs)
    {
        Directory.CreateDirectory(dir); var log = new StringBuilder(); int bad = 0;
        void L(string s) { log.AppendLine(s); File.WriteAllText(Path.Combine(dir, "eqtest.txt"), log.ToString()); }
        void Is(string what, bool ok, string seen) { if (!ok) bad++; L($"{(ok ? "ok " : "BAD")} {what}: {seen}"); }
        try
        {
            var p = new LocalPlayer { Muted = true }; var ear = new Ear(); p.OnGraph = ear.Listen;
            void Flat() { Equaliser.Choose(0); foreach (var k in new[] { "$eqoff", "$eqsrs", "$eqfade", "$eqnorm", "$balance", "$eqspk" }) Equaliser.Set(k, 0); Equaliser.Set("$rate", 1); Equaliser.SetQuiet(0); }
            string Wav(string name, double seconds, Func<double, (double, double)> f) { var w = Path.Combine(dir, name + ".wav"); Write(w, seconds, f); return w; }
            async Task Play(string path) { p.Play(new Song { Path = path, Title = Path.GetFileName(path) }); await Task.Delay(900); }
            static double Sin(double hz, double t) => Math.Sin(2 * Math.PI * hz * t);
            Flat();

            // every band, on a sound with a tone in each band: the band goes up, and so does the whole sound
            var all = Wav("ten tones", 60, t => { double s = 0; foreach (var hz in Equaliser.Bands) s += Sin(hz, t + hz * 0.137) * 0.04; return (s, s); });
            await Play(all); var flat = await ear.Take(0.5);
            for (int b = 0; b < 10; b++)
            {
                double hz = Equaliser.Bands[b]; Flat(); Equaliser.Set("$eq" + (b + 1), 12); await Task.Delay(400); var up = await ear.Take(0.5); Equaliser.Set("$eq" + (b + 1), -12); await Task.Delay(400); var down = await ear.Take(0.5);
                double u = up.Tone(hz) - flat.Tone(hz), d = down.Tone(hz) - flat.Tone(hz), whole = up.Level - flat.Level, less = down.Level - flat.Level; int far = b < 5 ? 9 : 0;
                Is($"{hz,5} Hz", u is > 10.5 and < 13.5 && d is < -9 and > -14 && whole > 1 && less < 0 && Math.Abs(up.Tone(Equaliser.Bands[far]) - flat.Tone(Equaliser.Bands[far])) < 0.6, $"+12 gives {u:+0.0;-0.0} dB, -12 gives {d:+0.0;-0.0}; the whole sound {whole:+0.0;-0.0} and {less:+0.0;-0.0}; a far band {up.Tone(Equaliser.Bands[far]) - flat.Tone(Equaliser.Bands[far]):+0.0;-0.0}");
            }
            Flat(); for (int i = 1; i <= 10; i++) Equaliser.Set("$eq" + i, 14); await Task.Delay(800); var most = await ear.Take(0.5); Is("all bands +14", most.Level > flat.Level + 6 && most.Peak <= 1, $"{most.Level - flat.Level:+0.0} dB, highest peak {most.Peak:0.000}");
            Equaliser.Set("$eqoff", 1); await Task.Delay(1500); var off = await ear.Take(0.5); Is("switched off", Math.Abs(off.Level - flat.Level) < 0.3, $"{off.Level - flat.Level:+0.0;-0.0} dB beside flat"); Flat();

            // loud music (nothing left above it): turned up it must not get quieter
            var loud = Wav("loud", 30, t => { double s = Sin(60, t) * 0.45 + Sin(440, t) * 0.3 + Sin(3000, t) * 0.2; return (s, s); }); await Play(loud); var l0 = await ear.Take(0.5);
            foreach (int b in new[] { 2, 6, 8 }) { Flat(); Equaliser.Set("$eq" + b, 12); await Task.Delay(700); var x = await ear.Take(0.5); Is($"loud music, band {b} +12", x.Level > l0.Level && x.Peak <= 1, $"whole sound {x.Level - l0.Level:+0.0;-0.0} dB, highest peak {x.Peak:0.000}"); }
            Flat();

            // balance, width, bass
            var two = Wav("two sides", 60, t => (Sin(500, t) * 0.2 + Sin(50, t) * 0.1, Sin(800, t) * 0.2 + Sin(50, t) * 0.1)); await Play(two); var t0 = await ear.Take(0.5);
            Equaliser.Set("$balance", -100); await Task.Delay(500); var bl = await ear.Take(0.4); Equaliser.Set("$balance", 100); await Task.Delay(500); var br = await ear.Take(0.4); Flat(); await Task.Delay(300);
            Is("balance", bl.Right < -60 && bl.Left > t0.Left - 0.5 && br.Left < -60 && br.Right > t0.Right - 0.5, $"all left: {bl.Left:0}/{bl.Right:0} dB, all right: {br.Left:0}/{br.Right:0} dB");
            Equaliser.Set("$eqsrs", 1); Equaliser.Set("$eqbass", 0); Equaliser.Set("$eqwow", 100); await Task.Delay(700); var w = await ear.Take(0.5); Is("WOW", w.Side > t0.Side + 3, $"difference between the sides {w.Side - t0.Side:+0.0;-0.0} dB");
            Equaliser.Set("$eqwow", 0); Equaliser.Set("$eqbass", 100); for (int s = 0; s < 3; s++) { Equaliser.Set("$eqspk", s); await Task.Delay(700); var x = await ear.Take(0.5); Is("bass, " + Equaliser.Speakers[s], x.Tone(50) > t0.Tone(50) + 3, $"50 Hz {x.Tone(50) - t0.Tone(50):+0.0;-0.0} dB, 100 Hz overtone {x.Tone(100):0} dB"); }
            Flat(); Equaliser.Set("$eqwow", 50); Equaliser.Set("$eqbass", 50);

            // play speed, with the pitch kept
            var tone = Wav("tone", 120, t => (Sin(1000, t) * 0.3, Sin(1000, t) * 0.3));
            foreach (double r in new[] { 0.5, 0.75, 1.4, 2.0 })
            {
                await Play(tone); Equaliser.Set("$rate", r); await Task.Delay(800); double a = p.Position.TotalSeconds; var at = DateTime.Now; var x = await ear.Take(1.5); await Task.Delay(300); double speed = (p.Position.TotalSeconds - a) / (DateTime.Now - at).TotalSeconds;
                Is($"speed {r}", Math.Abs(speed - r) < 0.12 && Math.Abs(x.Pitch - 1000) < 12 && x.Steadiest > 0.6, $"plays at {speed:0.00}, 1000 Hz sounds at {x.Pitch:0} Hz, evenness {x.Steadiest:0.00}"); Equaliser.Set("$rate", 1);
            }

            // quiet mode: loud and soft come closer together; levelling: so do two songs
            var soft = Wav("soft", 60, t => (Sin(700, t) * 0.02, Sin(700, t) * 0.02)); var high = Wav("high", 60, t => (Sin(700, t) * 0.6, Sin(700, t) * 0.6));
            async Task<double> Apart(int wait) { await Play(high); await Task.Delay(wait); double a = (await ear.Take(0.5)).Level; await Play(soft); await Task.Delay(wait); return a - (await ear.Take(0.5)).Level; }
            double d0 = await Apart(300); Equaliser.SetQuiet(1); double d1 = await Apart(1200); Equaliser.SetQuiet(2); double d2 = await Apart(1200); Flat(); Is("quiet mode", d1 < d0 - 5 && d2 < d1 - 2, $"loud and soft are {d0:0} dB apart, medium {d1:0}, little {d2:0}");
            Equaliser.Set("$eqnorm", 1); double e1 = await Apart(5000); Flat(); Is("volume levelling", e1 < d0 - 12, $"two songs {d0:0} dB apart come {e1:0} dB apart");

            // crossfade
            var one = Wav("fade one", 20, t => (Sin(400, t) * 0.3, Sin(400, t) * 0.3)); var next = Wav("fade two", 20, t => (Sin(900, t) * 0.3, Sin(900, t) * 0.3));
            await Play(one); var f0 = await ear.Take(0.4); p.Play(new Song { Path = next, Title = "two" }, 3); await Task.Delay(1500); var mid = await ear.Take(0.3); bool during = p.Fading; await Task.Delay(2500); var f1 = await ear.Take(0.4);
            Is("crossfade", during && mid.Tone(400) > -25 && mid.Tone(900) > -25 && f1.Tone(400) < -60 && Math.Abs(f1.Level - f0.Level) < 0.5 && Math.Abs(mid.Level - f0.Level) < 2, $"halfway: first {mid.Tone(400):0} dB, second {mid.Tone(900):0} dB; after: {f1.Tone(400):0} and {f1.Tone(900):0} dB; loudness halfway {mid.Level - f0.Level:+0.0;-0.0} dB");

            // real songs: no gaps, and up is louder
            foreach (var song in songs)
            {
                Flat(); p.Play(new Song { Path = song, Title = "song" }); await Task.Delay(1200); p.Seek(TimeSpan.FromSeconds(Math.Min(40, p.Duration.TotalSeconds / 3))); await Task.Delay(500); int up = 0; double best = 0; string seen = "";
                var from = p.Position;
                foreach (int b in new[] { 1, 3, 6, 8, 10 }) // the same two seconds twice
                {
                    async Task<Heard> Part(double v) { Flat(); Equaliser.Set("$eq" + b, v); p.Seek(from); await Task.Delay(500); return await ear.Take(2); }
                    var a = await Part(0); var x = await Part(12); double more = x.Level - a.Level; if (more > -0.05) up++; best = Math.Max(best, more); seen += $" {Equaliser.Bands[b - 1]} Hz {more:+0.0;-0.0}"; if (x.Peak > 1) seen += " TOO LOUD";
                }
                Is($"song {Array.IndexOf(songs, song) + 1} ({Path.GetExtension(song)})", up == 5 && best > 1 && p.Error == null && !seen.Contains("TOO"), $"a band +12 changes the whole song by{seen} dB {p.Error}");
            }
            var gaps = ear.Gaps; Is("no gaps in the sound", gaps == 0, $"{gaps} blocks of silence while playing");
            Flat(); p.Dispose(); L(bad == 0 ? "done: all good" : $"done: {bad} BAD");
        }
        catch (Exception ex) { L("failed: " + ex); }
    }

    static void Write(string path, double seconds, Func<double, (double L, double R)> f)
    {
        if (File.Exists(path)) return; int n = (int)(Fs * seconds); using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + n * 4); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(Fs); w.Write(Fs * 4); w.Write((short)4); w.Write((short)16); w.Write("data"u8); w.Write(n * 4);
        for (int i = 0; i < n; i++) { var (l, r) = f((double)i / Fs); w.Write((short)(l * 32767)); w.Write((short)(r * 32767)); }
    }

    /// <summary>A piece of what came out.</summary>
    sealed class Heard(double[] l, double[] r, double fs)
    {
        static double Db(double power) => 10 * Math.Log10(Math.Max(1e-12, power));
        static double Power(double[] x) => x.Length == 0 ? 0 : x.Sum(v => v * v) / x.Length;
        public double Left => Db(Power(l)); public double Right => Db(Power(r)); public double Level => Db((Power(l) + Power(r)) / 2);
        public double Side => Db(Power([.. l.Select((v, i) => (v - r[i]) / 2)]));
        public double Peak => Math.Max(l.Max(Math.Abs), r.Max(Math.Abs));
        public double Tone(double hz)
        {
            double c = 0, s = 0, sum = 0; for (int i = 0; i < l.Length; i++) { double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / l.Length), a = 2 * Math.PI * hz * i / fs, v = (l[i] + r[i]) / 2 * w; c += v * Math.Cos(a); s += v * Math.Sin(a); sum += w; }
            return Db(2 * (c * c + s * s) / (sum * sum));
        }
        public double Pitch { get { int n = 0; double first = -1, last = 0; for (int i = 1; i < l.Length; i++) if (l[i - 1] < 0 && l[i] >= 0) { last = i; if (first < 0) first = i; else n++; } return n == 0 ? 0 : n * fs / (last - first); } }
        /// <summary>The softest 20 ms beside the loudest: jumps that don't fit leave holes.</summary>
        public double Steadiest { get { int k = (int)(fs * 0.02); var b = Enumerable.Range(0, l.Length / k).Select(i => Math.Sqrt(Power(l[(i * k)..((i + 1) * k)]))).ToList(); return b.Min() / b.Max(); } }
    }

    sealed class Ear
    {
        readonly object _gate = new(); readonly List<double> _l = [], _r = []; bool _on; int _ch = 2; double _fs = Fs; public int Gaps;
        public void Listen(AudioGraph g, AudioSubmixNode mix)
        {
            var tap = g.CreateFrameOutputNode(g.EncodingProperties); _ch = (int)g.EncodingProperties.ChannelCount; _fs = g.EncodingProperties.SampleRate; mix.AddOutgoingConnection(tap); g.QuantumProcessed += (_, _) => Hear(tap);
        }
        unsafe void Hear(AudioFrameOutputNode t)
        {
            using var frame = t.GetFrame(); using var b = frame.LockBuffer(Windows.Media.AudioBufferAccessMode.Read); using var r = b.CreateReference(); LocalPlayer.Bytes(r).GetBuffer(out var data, out _); int n = (int)b.Length / 4 / _ch; var s = (float*)data;
            lock (_gate)
            {
                if (!_on) return; double sum = 0;
                for (int i = 0; i < n; i++) { double x = s[i * _ch], y = _ch > 1 ? s[i * _ch + 1] : x; _l.Add(x); _r.Add(y); sum += x * x + y * y; }
                if (n > 0 && sum == 0 && _l.Count > n) Gaps++;
            }
        }
        public async Task<Heard> Take(double seconds)
        {
            lock (_gate) { _l.Clear(); _r.Clear(); _on = true; } await Task.Delay((int)(seconds * 1000));
            lock (_gate) { _on = false; return new Heard([.. _l], [.. _r], _fs); }
        }
    }
}
