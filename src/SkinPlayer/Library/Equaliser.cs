using System.Globalization;
using System.Windows.Threading;

namespace SkinPlayer.Library;

/// <summary>
/// The equaliser and the other sound effects for your own files (Spotify's sound can't be changed by other programs). One for all
/// skins, as in WMP: a skin's sliders, presets and buttons set it, and so does Options. The skin engine knows its values as
/// preferences: "$eq1" to "$eq10" (dB, -14 to 14), "$eqp" (preset), "$eqc" (the user's own preset), "$eqoff", and those in
/// <see cref="Set(string, string)"/>. What each one does to the sound is in <see cref="SoundStage"/>.
/// </summary>
public static class Equaliser
{
    /// <summary>The middle of each band, in Hz (WMP's).</summary>
    public static readonly double[] Bands = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
    /// <summary>The same presets, in the same order, as EQ in engine.js; the last one is "Custom", the user's own.</summary>
    public static readonly (string Name, double[] Gains)[] Presets =
    [
        ("Default", new double[10]), ("Rock", [5, 4, 2, -1, -2, -1, 2, 4, 5, 5]), ("Jazz", [3, 2, 1, 2, -1, -1, 0, 1, 2, 3]),
        ("Classical", [4, 3, 2, 0, -1, -1, 0, 2, 3, 4]), ("Dance", [6, 5, 2, 0, 0, -2, -2, 0, 3, 4]), ("Acoustic", [3, 3, 2, 1, 1, 1, 2, 2, 2, 1]),
        ("Rap", [6, 5, 3, 1, -1, -1, 1, 0, 2, 3]), ("Grunge", [4, 3, 0, -2, -1, 1, 3, 4, 3, 1]), ("Metal", [5, 4, 1, -2, -3, -1, 2, 4, 5, 4]), ("Techno", [6, 5, 1, -1, -2, 0, 1, 3, 4, 5]),
        ("Country", [2, 2, 1, 0, 0, 1, 2, 3, 3, 2]), ("Folk", [2, 2, 2, 1, 0, 0, 1, 2, 1, 0]), ("New Age", [3, 2, 1, 0, 0, 0, 0, 1, 3, 4]), ("Blues", [3, 3, 2, 1, 0, 0, 1, 2, 2, 1]),
        ("Oldies", [1, 2, 2, 1, 1, 1, 1, 0, -2, -4]), ("Reggae", [5, 4, 1, -1, -2, 0, 1, 2, 2, 2]), ("Opera", [0, 0, 1, 2, 1, 1, 2, 2, 1, 1]), ("Swing", [3, 2, 1, 1, -1, -1, 0, 2, 3, 3]),
        ("Speech", [-8, -6, -2, 1, 2, 4, 4, 3, 0, -3]), ("Custom", new double[10]),
    ];
    public static readonly string[] Speakers = ["Normal speakers", "Large speakers", "Headphones"];
    static int Custom => Presets.Length - 1;
    static Settings My => Settings.Current;
    static readonly double[] _gains = Ten(My.Equaliser), _custom = Ten(My.EqualiserCustom ?? (My.EqualiserPresetName == null && My.EqualiserPreset == 6 ? My.Equaliser : null));
    static int _preset = Start();
    static double _rate = 1; // not kept: music that plays at the wrong speed the next day would look broken
    static DispatcherTimer? _save;

    static double[] Ten(double[]? g) => g is { Length: 10 } ? [.. g] : new double[10];
    static int Start()
    {
        if (My.EqualiserPresetName is { } n) return Math.Max(0, Array.FindIndex(Presets, p => p.Name == n));
        return My.EqualiserPreset is >= 0 and < 6 ? My.EqualiserPreset : Custom; // before 1.3 a number was kept, and 6 was Custom
    }

    public static double Gain(int band) => _gains[band];
    public static int Preset => _preset;
    public static double Rate => _rate;
    /// <summary>Seconds of crossfade between two of your files; 0 is off.</summary>
    public static double Fade => My.CrossFade ? Math.Clamp(My.CrossFadeMs / 1000.0, 0.5, 20) : 0;
    public static SoundSettings Sound => new()
    {
        Gains = My.EqualiserOff ? new double[10] : [.. _gains], Rate = _rate, Balance = My.Balance / 100.0, Quiet = My.QuietMode, Level = My.VolumeLevelling,
        Wow = My.Enhance ? My.WowLevel / 100.0 : 0, Bass = My.Enhance ? My.BassLevel / 100.0 : 0, Speaker = My.SpeakerSize,
    };
    /// <summary>The sound has to change.</summary>
    public static event Action? Changed;

    static string T(double v) => v.ToString(CultureInfo.InvariantCulture);
    static string T(bool v) => v ? "1" : "0";
    public static IEnumerable<(string Key, string Value)> Preferences =>
        [.. _gains.Select((v, i) => ("$eq" + (i + 1), T(v))), ("$eqc", string.Join(',', _custom.Select(T))), ("$eqp", T(_preset)), ("$eqoff", T(My.EqualiserOff)), ("$eqsrs", T(My.Enhance)), ("$eqwow", T(My.WowLevel)),
         ("$eqbass", T(My.BassLevel)), ("$eqspk", T(My.SpeakerSize)), ("$eqfade", T(My.CrossFade)), ("$eqfadems", T(My.CrossFadeMs)), ("$eqnorm", T(My.VolumeLevelling)), ("$balance", T(My.Balance)), ("$rate", T(_rate))];

    /// <summary>A skin changed one of these. False when it isn't about the sound.</summary>
    public static bool Set(string key, string value)
    {
        const NumberStyles F = NumberStyles.Float; var C = CultureInfo.InvariantCulture;
        if (key == "$eqc")
        {
            var a = value.Split(',').Select(x => double.TryParse(x, F, C, out var d) && double.IsFinite(d) ? Math.Clamp(d, -14, 14) : 0).ToArray();
            if (a.Length == 10) { a.CopyTo(_custom, 0); SaveSoon(); } return true;
        }
        if (!key.StartsWith("$eq") && key is not ("$balance" or "$rate")) return false;
        if (!double.TryParse(value, F, C, out var v) || !double.IsFinite(v)) return false;
        switch (key)
        {
            case "$eqp": _preset = (int)Math.Clamp(v, 0, Custom); break;
            case "$eqoff": My.EqualiserOff = v != 0; break;
            case "$eqsrs": My.Enhance = v != 0; break;
            case "$eqwow": My.WowLevel = (int)Math.Clamp(v, 0, 100); break;
            case "$eqbass": My.BassLevel = (int)Math.Clamp(v, 0, 100); break;
            case "$eqspk": My.SpeakerSize = (int)Math.Clamp(v, 0, 2); break;
            case "$eqfade": My.CrossFade = v != 0; break;
            case "$eqfadems": My.CrossFadeMs = (int)Math.Clamp(v, 500, 20000); break;
            case "$eqnorm": My.VolumeLevelling = v != 0; break;
            case "$balance": My.Balance = (int)Math.Clamp(v, -100, 100); break;
            case "$rate": _rate = Math.Clamp(v, 0.5, 2); break;
            default: if (int.TryParse(key[3..], out int band) && band is >= 1 and <= 10) { _gains[band - 1] = Math.Clamp(v, -14, 14); break; } return false;
        }
        Changed?.Invoke(); SaveSoon(); return true;
    }
    public static void Set(string key, double value) => Set(key, T(value));
    public static void SetQuiet(int mode) { My.QuietMode = Math.Clamp(mode, 0, 2); Changed?.Invoke(); SaveSoon(); }

    /// <summary>Options moved a band; link: 0 alone, else how tightly the others go along (WMP's splineTension: 2 loose, 10 tight).</summary>
    public static void Move(int band, double to, int link)
    {
        double by = Math.Clamp(to, -14, 14) - _gains[band], pull = Math.Clamp(0.3 + link * 0.045, 0, 0.8);
        for (int i = 0; i < 10; i++) if (i == band || link > 0) _gains[i] = Math.Clamp(Math.Round((_gains[i] + by * Math.Pow(pull, Math.Abs(i - band))) * 10) / 10, -14, 14);
        _gains.CopyTo(_custom, 0); _preset = Custom; Changed?.Invoke(); SaveSoon();
    }

    public static void Choose(int preset)
    {
        (preset == Custom ? _custom : Presets[preset].Gains).CopyTo(_gains, 0);
        _preset = preset; Changed?.Invoke(); SaveSoon();
    }

    static void SaveSoon() // a slider being dragged changes many times a second
    {
        if (_save == null) { _save = new() { Interval = TimeSpan.FromSeconds(1) }; _save.Tick += (_, _) => { _save.Stop(); My.Equaliser = [.. _gains]; My.EqualiserCustom = [.. _custom]; My.EqualiserPresetName = Presets[_preset].Name; My.Save(); }; }
        _save.Stop(); _save.Start();
    }
}
