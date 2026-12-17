namespace SkinPlayer.Library;

/// <summary>How your own files should sound (made by <see cref="Equaliser"/>, read by the sound thread: never changed once made).</summary>
public sealed record SoundSettings
{
    public double[] Gains { get; init; } = new double[10];
    /// <summary>WMP's SRS effects, our own version: 0 to 1, zero when switched off.</summary>
    public double Wow { get; init; }
    public double Bass { get; init; }
    /// <summary>0 normal speakers, 1 large ones, 2 headphones.</summary>
    public int Speaker { get; init; }
    /// <summary>-1 (left) to 1 (right).</summary>
    public double Balance { get; init; }
    public double Rate { get; init; } = 1;
    /// <summary>Quiet mode: 0 off, 1 medium difference between loud and soft, 2 little difference.</summary>
    public int Quiet { get; init; }
    /// <summary>Auto volume levelling.</summary>
    public bool Level { get; init; }
}

/// <summary>
/// Everything that is done to the sound of your own files, in this order: pitch put right (play speed), volume levelling, ten-band
/// equaliser, bass and width ("SRS"), quiet mode, balance, and a limiter that holds back only what would crackle. Nothing is
/// turned down to make room for a band that is turned up: up must be louder.
/// Works on blocks of interleaved samples; runs on the sound thread, so it takes no memory while playing.
/// </summary>
public sealed class SoundStage
{
    const double Top = 0.995, Round = 0.8;
    readonly double _fs; readonly int _ch, _two;
    readonly Biquad[,] _eq = new Biquad[10, 2]; readonly double[] _g = new double[10];
    readonly Biquad[] _shelf = [new(), new()], _side = [new(), new()], _harm = [new(), new()]; readonly Biquad _low = new();
    double _wow, _bass, _bal; int _speaker = -1; double _shelfAt = double.NaN, _sideAt = double.NaN;
    readonly Pitch _pitch;
    // levelling: the song's loudness so far, in blocks of 0.4 s that aren't silence
    double _sum; int _n; double _loud, _levelGain; int _blocks;
    double _env, _quiet, _quietBy = 1; // quiet mode; _quiet is in dB
    // limiter: sound waits 5 ms here, so a peak is seen before it is heard
    readonly double[] _look; readonly int _lookLen; int _at, _wait; double _hold = 1, _ramp, _floor = 1, _drive;
    public SoundSettings Settings = new();

    public SoundStage(double sampleRate, int channels)
    {
        _fs = sampleRate; _ch = channels; _two = Math.Min(2, channels); _pitch = new Pitch(sampleRate);
        for (int c = 0; c < 2; c++) for (int b = 0; b < 10; b++) _eq[b, c] = new();
        _lookLen = (int)(sampleRate * 0.005); _look = new double[_lookLen * _ch];
    }

    /// <summary>A song starts: its loudness is measured from the start. known: what it was the last time (dB), or null.</summary>
    public void NewSong(double? known) { _sum = 0; _n = 0; _blocks = known == null ? 0 : 50; _loud = known is { } k ? Math.Pow(10, k / 10) : 0; }
    /// <summary>The loudness of the song, once enough of it was heard.</summary>
    public double? Loudness => _blocks >= 25 && _loud > 0 ? 10 * Math.Log10(_loud) : null;

    public unsafe void Process(float* s, int frames)
    {
        var o = Settings; double step = frames / _fs;
        for (int i = 0; i < frames * _ch; i++) if (!float.IsFinite(s[i])) s[i] = 0;
        if (_two == 2) _pitch.Run(s, frames, _ch, o.Rate);

        // settings glide to their new values, so moving a slider doesn't click
        for (int b = 0; b < 10; b++)
        {
            if (_g[b] == o.Gains[b]) continue; _g[b] = Glide(_g[b], o.Gains[b], 120 * step);
            for (int c = 0; c < 2; c++) _eq[b, c].Peak(_fs, Equaliser.Bands[b], 1.3, _g[b]);
        }
        if (_speaker != o.Speaker) { _speaker = o.Speaker; _shelfAt = _sideAt = double.NaN; _low.LowPass(_fs, 130); foreach (var h in _harm) h.BandPass(_fs, 190, 0.8); }
        _bass = Glide(_bass, o.Bass, 4 * step); _wow = Glide(_wow, o.Wow, 4 * step); _bal = Glide(_bal, o.Balance, 8 * step);
        if (_shelfAt != _bass) { _shelfAt = _bass; foreach (var q in _shelf) q.LowShelf(_fs, _speaker switch { 1 => 60, 2 => 80, _ => 110 }, _bass * (_speaker == 1 ? 8 : 10)); }
        if (_sideAt != _wow) { _sideAt = _wow; _side[0].HighPass(_fs, 250); _side[1].HighShelf(_fs, 3000, _wow * 4); }
        double left = Math.Min(1, 1 - _bal), right = Math.Min(1, 1 + _bal), wide = _wow * (_speaker == 2 ? 0.6 : 1.1), harm = _speaker == 0 ? _bass * 0.5 : 0;

        Level(s, frames, o.Level, step); double lev = Math.Pow(10, _levelGain / 20);
        double attack = 1 - Math.Exp(-1 / (_fs * 0.01)), release = 1 - Math.Exp(-1 / (_fs * 0.25)), recover = Math.Exp(-1 / (_fs * 0.06));
        // songs that are as loud as a file can be: when something is turned up, the highest peaks are rounded a little, as an amplifier does,
        // so that the limiter has less to do and the song as a whole really gets louder
        _drive = Glide(_drive, _g.Max() > 0 || _bass > 0 || _wow > 0 || _levelGain > 0 ? 1 : 0, 4 * step); double top = Top + _drive * 0.205;
        bool quiet = o.Quiet > 0; double threshold = o.Quiet == 2 ? -38 : -30, slope = o.Quiet == 2 ? 0.72 : 0.45, makeup = -threshold * slope * 0.55;
        for (int i = 0; i < frames; i++)
        {
            float* f = s + i * _ch; double l = f[0] * lev, r = _two == 2 ? f[1] * lev : l;
            for (int b = 0; b < 10; b++) if (_g[b] != 0) { l = _eq[b, 0].Run(l); if (_two == 2) r = _eq[b, 1].Run(r); }
            if (_two == 1) r = l;
            if (_bass > 0)
            {
                double low = harm > 0 ? _low.Run((l + r) * 0.5) : 0;
                l = _shelf[0].Run(l); r = _shelf[1].Run(r);
                if (harm > 0) { double h = _harm[1].Run(_harm[0].Run(Math.Abs(low) * 2)) * harm; l += h; r += h; } // small speakers can't play the lowest notes: their overtones let you hear them
            }
            if (_wow > 0) { double side = _side[1].Run(_side[0].Run((l - r) * 0.5)) * wide; l += side; r -= side; }
            if (quiet || _quiet != 0)
            {
                double p = Math.Max(Math.Abs(l), Math.Abs(r)); p *= p; _env += (p - _env) * (p > _env ? attack : release);
                if ((i & 15) == 0)
                {
                    double db = 10 * Math.Log10(_env + 1e-10), want = quiet ? makeup - Math.Max(0, db - threshold) * slope : 0; if (quiet && db < -60) want = Math.Min(want, Math.Max(0, makeup + db + 60)); // hiss stays quiet
                    _quiet += (want - _quiet) * (quiet ? 0.2 : 0.02); if (!quiet && Math.Abs(_quiet) < 0.05) _quiet = 0; _quietBy = Math.Pow(10, _quiet / 20);
                }
                l *= _quietBy; r *= _quietBy;
            }
            l *= left; r *= right;

            int slot = _at * _ch; double peak = Math.Max(Math.Abs(l), Math.Abs(r)), ol = _look[slot], or = _two == 2 ? _look[slot + 1] : 0;
            _look[slot] = l; if (_two == 2) _look[slot + 1] = r;
            for (int c = 2; c < _ch; c++) { double x = _look[slot + c]; _look[slot + c] = f[c]; f[c] = (float)x; }
            _at = (_at + 1) % _lookLen;
            if (peak > top) { double need = top / peak; _floor = Math.Min(_floor, need); _ramp = Math.Max(_ramp, (_hold - _floor) / _lookLen); _wait = _lookLen + 1; }
            if (_wait > 0) { _wait--; _hold = Math.Max(_floor, _hold - _ramp); } else { _floor = 1; _ramp = 0; _hold = 1 - (1 - _hold) * recover; if (_hold > 0.9999) _hold = 1; }
            f[0] = (float)Rounded(ol * _hold); if (_two == 2) f[1] = (float)Rounded(or * _hold);
        }
    }

    double Rounded(double x)
    {
        double a = Math.Abs(x); if (a <= Round || _drive == 0) return Math.Clamp(x, -1, 1);
        return Math.Sign(x) * Math.Min(1, a + (Round + (1 - Round) * Math.Tanh((a - Round) / (1 - Round)) - a) * _drive);
    }

    unsafe void Level(float* s, int frames, bool on, double step)
    {
        for (int i = 0; i < frames; i++) { double l = s[i * _ch], r = _two == 2 ? s[i * _ch + 1] : l; _sum += (l * l + r * r) * 0.5; }
        _n += frames;
        if (_n >= _fs * 0.4)
        {
            double m = _sum / _n; _sum = 0; _n = 0;
            if (m > 1e-5) { _blocks++; _loud += (m - _loud) / Math.Min(_blocks, 300); } // quieter than -50 dB doesn't count
        }
        double to = !on ? 0 : _loud <= 0 || _blocks < 3 ? _levelGain : Math.Clamp(-17 - 10 * Math.Log10(_loud), -12, 9);
        _levelGain = Glide(_levelGain, to, (!on || _blocks < 20 || _blocks is >= 50 and < 55 ? 8 : 1) * step);
    }

    static double Glide(double from, double to, double most) => Math.Abs(to - from) <= most ? to : from + Math.Sign(to - from) * most;

    /// <summary>A second-order filter (the well-known formulas of R. Bristow-Johnson).</summary>
    sealed class Biquad
    {
        double b0 = 1, b1, b2, a1, a2, z1, z2;
        public double Run(double x) { double y = b0 * x + z1; z1 = b1 * x - a1 * y + z2 + 1e-20; z2 = b2 * x - a2 * y; return y; }
        void Set(double B0, double B1, double B2, double A0, double A1, double A2) { b0 = B0 / A0; b1 = B1 / A0; b2 = B2 / A0; a1 = A1 / A0; a2 = A2 / A0; }
        static (double, double) At(double fs, double f, double q) { double w = 2 * Math.PI * Math.Min(f, fs * 0.45) / fs; return (Math.Cos(w), Math.Sin(w) / (2 * q)); }
        public void Peak(double fs, double f, double q, double db) { var (c, a) = At(fs, f, q); double A = Math.Pow(10, db / 40); Set(1 + a * A, -2 * c, 1 - a * A, 1 + a / A, -2 * c, 1 - a / A); }
        public void LowPass(double fs, double f) { var (c, a) = At(fs, f, 0.707); Set((1 - c) / 2, 1 - c, (1 - c) / 2, 1 + a, -2 * c, 1 - a); }
        public void HighPass(double fs, double f) { var (c, a) = At(fs, f, 0.707); Set((1 + c) / 2, -1 - c, (1 + c) / 2, 1 + a, -2 * c, 1 - a); }
        public void BandPass(double fs, double f, double q) { var (c, a) = At(fs, f, q); Set(a, 0, -a, 1 + a, -2 * c, 1 - a); }
        public void LowShelf(double fs, double f, double db)
        {
            var (c, a) = At(fs, f, 0.707); double A = Math.Pow(10, db / 40), r = 2 * Math.Sqrt(A) * a;
            Set(A * (A + 1 - (A - 1) * c + r), 2 * A * (A - 1 - (A + 1) * c), A * (A + 1 - (A - 1) * c - r), A + 1 + (A - 1) * c + r, -2 * (A - 1 + (A + 1) * c), A + 1 + (A - 1) * c - r);
        }
        public void HighShelf(double fs, double f, double db)
        {
            var (c, a) = At(fs, f, 0.707); double A = Math.Pow(10, db / 40), r = 2 * Math.Sqrt(A) * a;
            Set(A * (A + 1 + (A - 1) * c + r), -2 * A * (A - 1 + (A + 1) * c), A * (A + 1 + (A - 1) * c - r), A + 1 - (A - 1) * c + r, 2 * (A - 1 - (A + 1) * c), A + 1 - (A - 1) * c - r);
        }
    }

    /// <summary>
    /// Played faster or slower, the sound comes in higher or lower; this puts the pitch back. It reads what just came in at the
    /// opposite speed, and when it gets too far behind or too close it jumps to the place that looks most alike, fading across.
    /// </summary>
    sealed class Pitch(double fs)
    {
        const int Size = 1 << 15, Mask = Size - 1;
        readonly double[] _l = new double[Size], _r = new double[Size];
        long _w = Size; double _read, _old; int _fade; bool _on;
        readonly int _min = (int)(fs * 0.026), _max = (int)(fs * 0.075), _len = (int)(fs * 0.012);
        public unsafe void Run(float* s, int frames, int ch, double rate)
        {
            bool on = Math.Abs(rate - 1) > 0.001; double speed = 1 / rate;
            if (on && !_on) { _read = _w - (_min + _max) / 2; _fade = 0; }
            _on = on;
            for (int i = 0; i < frames; i++)
            {
                _l[_w & Mask] = s[i * ch]; _r[_w & Mask] = s[i * ch + 1]; _w++;
                if (!on) continue;
                double behind = _w - _read;
                if (_fade == 0 && (behind > _max || behind < _min)) { _old = _read; _read = Best(_read, behind > _max ? _w - _min - _len * 1.5 : _w - _max + _len); _fade = _len; }
                double l = Get(_l, _read), r = Get(_r, _read);
                if (_fade > 0) { double k = (double)_fade / _len; l += (Get(_l, _old) - l) * k; r += (Get(_r, _old) - r) * k; _old += speed; _fade--; }
                _read += speed; s[i * ch] = (float)l; s[i * ch + 1] = (float)r;
            }
        }
        static double Get(double[] b, double at) { long i = (long)Math.Floor(at); double f = at - i; return b[i & Mask] * (1 - f) + b[(i + 1) & Mask] * f; }
        /// <summary>The place near "to" where the sound goes on most like it does at "from".</summary>
        double Best(double from, double to)
        {
            int half = (int)(fs * 0.011), n = _len; long a = (long)from, at = (long)to; double best = double.MinValue;
            for (long t = (long)to - half; t <= (long)to + half; t++)
            {
                if (t + n >= _w) break; double sum = 0, e = 1e-9;
                for (int i = 0; i < n; i += 6) { double x = _l[(a + i) & Mask] + _r[(a + i) & Mask], y = _l[(t + i) & Mask] + _r[(t + i) & Mask]; sum += x * y; e += y * y; }
                sum /= Math.Sqrt(e); if (sum > best) { best = sum; at = t; }
            }
            return at + (from - a);
        }
    }
}
