using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Core;
using Windows.Media.Devices;
using Windows.Media.Playback;
using Windows.Media.Render;

namespace SkinPlayer.Library;

/// <summary>
/// Plays your own music files inside SMP, through Windows' audio graph, which has an equaliser (whatever Windows plays
/// works: mp3, flac, m4a, wma, wav, and ogg/opus with Microsoft's free Web Media Extensions). It shows in Windows' media
/// controls, so media keys and the volume flyout work as with Spotify.
///
/// The graph is: file → mix → out to our own code (<see cref="SoundStage"/>: equaliser and effects) → back in → sound device. Two
/// files play at once while one fades into the other. The graph is made for the first song and kept; it is made again when the default sound device changes or is unplugged.
/// </summary>
public sealed class LocalPlayer : IDisposable
{
    readonly MediaPlayer _keys = new(); // plays nothing: programs like this one get their place in Windows' media controls from it
    readonly SystemMediaTransportControls _tc;
    readonly SemaphoreSlim _lock = new(1, 1);
    AudioGraph? _graph; AudioSubmixNode? _mix, _post; AudioDeviceOutputNode? _out; MediaSourceAudioInputNode? _in;
    AudioFrameOutputNode? _tap; AudioFrameInputNode? _feed; SoundStage? _stage; int _channels;
    /// <summary>The song that fades out, and how far the fade is (0 to 1).</summary>
    MediaSourceAudioInputNode? _going; double _faded = 1, _fadeStep;
    readonly Dictionary<string, double> _loudness = []; // for the volume levelling: songs heard before start at the right level
    int _gen; TimeSpan _from; double _volume = 1; bool _muted; bool _disposed;
    public Song? Song { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool Muted { get => _muted; set { _muted = value; ApplyVolume(); } }
    /// <summary>Played to its end.</summary>
    public event Action? Ended;
    public event Action? Changed;
    /// <summary>Media keys and Windows' media controls.</summary>
    public event Action? NextPressed, PreviousPressed;
    public string? Error { get; private set; }

    public LocalPlayer()
    {
        _keys.CommandManager.IsEnabled = false; _tc = _keys.SystemMediaTransportControls;
        _tc.IsEnabled = false; _tc.IsPlayEnabled = _tc.IsPauseEnabled = _tc.IsNextEnabled = _tc.IsPreviousEnabled = true;
        _tc.ButtonPressed += (_, e) =>
        {
            if (Song == null) return;
            switch (e.Button)
            {
                case SystemMediaTransportControlsButton.Play: Resume(); break;
                case SystemMediaTransportControlsButton.Pause: Pause(); break;
                case SystemMediaTransportControlsButton.Next: NextPressed?.Invoke(); break;
                case SystemMediaTransportControlsButton.Previous: PreviousPressed?.Invoke(); break;
            }
        };
        _tc.PlaybackPositionChangeRequested += (_, e) => Seek(e.RequestedPlaybackPosition);
        MediaDevice.DefaultAudioRenderDeviceChanged += OnDevice;
        Equaliser.Changed += ApplyEqualiser;
    }

    public TimeSpan Position { get { var n = _in; try { return Song == null ? TimeSpan.Zero : n == null ? _from : n.Position; } catch { return _from; } } }
    public TimeSpan Duration { get { try { if (_in?.Duration is { } d && d > TimeSpan.Zero) return d; } catch { } return TimeSpan.FromMilliseconds(Song?.Ms ?? 0); } }
    public int Volume { get => (int)Math.Round(_volume * 100); set { _volume = Math.Clamp(value, 0, 100) / 100.0; ApplyVolume(); Changed?.Invoke(); } }

    /// <summary>fade: seconds in which the song playing now goes over into this one.</summary>
    public void Play(Song song, double fade = 0)
    {
        if (Song is { } was && _stage?.Loudness is { } heard) _loudness[was.Path] = heard;
        Song = song; Error = null; IsPlaying = true; Log.Write("local play: " + Path.GetFileName(song.Path));
        _ = OpenAsync(song, TimeSpan.Zero, ++_gen, fade); Show(song); Tell();
    }

    async Task OpenAsync(Song song, TimeSpan from, int gen, double fade = 0)
    {
        await _lock.WaitAsync();
        try
        {
            if (gen != _gen || _disposed) return; // another song was chosen meanwhile
            _from = from; if (fade > 0 && _in != null && _graph != null) { Drop(ref _going); _going = _in; _in = null; } else CloseSong();
            if (_graph == null && !await MakeGraphAsync()) { IsPlaying = false; Tell(); return; }
            var r = await _graph!.CreateMediaSourceAudioInputNodeAsync(MediaSource.CreateFromUri(new Uri(song.Path)));
            if (gen != _gen) { r.Node?.Dispose(); return; }
            if (r.Status != MediaSourceAudioInputNodeCreationStatus.Success)
            {
                Error = r.Status.ToString(); Log.Write($"local play: {song.Path}: {r.Status} {r.ExtendedError?.Message}"); IsPlaying = false; Tell(); Ended?.Invoke(); return;
            }
            var node = r.Node; node.PlaybackSpeedFactor = Equaliser.Rate; if (_going != null) { node.OutgoingGain = 0; _fadeStep = 1 / (fade * _graph.EncodingProperties.SampleRate); _faded = 0; }
            node.AddOutgoingConnection(_mix); _stage?.NewSong(_loudness.TryGetValue(song.Path, out var known) ? known : null);
            node.MediaSourceCompleted += (n, _) => { if (n != _in) return; IsPlaying = false; Tell(); Ended?.Invoke(); };
            if (from > TimeSpan.Zero) node.Seek(from);
            if (!IsPlaying) node.Stop();
            _in = node; if (IsPlaying) _graph.Start();
            Tell();
        }
        catch (Exception ex) { Error = ex.Message; Log.Write("local play: " + ex.Message); IsPlaying = false; CloseGraph(); Tell(); }
        finally { _lock.Release(); }
    }

    async Task<bool> MakeGraphAsync()
    {
        var made = await AudioGraph.CreateAsync(new AudioGraphSettings(AudioRenderCategory.Media));
        if (made.Status != AudioGraphCreationStatus.Success) { Error = "No sound device"; Log.Write($"local play: no sound: {made.Status} {made.ExtendedError?.Message}"); return false; }
        var g = made.Graph; var device = await g.CreateDeviceOutputNodeAsync();
        if (device.Status != AudioDeviceNodeCreationStatus.Success) { Error = "No sound device"; Log.Write($"local play: no sound device: {device.Status} {device.ExtendedError?.Message}"); g.Dispose(); return false; }
        var form = g.EncodingProperties; _channels = (int)form.ChannelCount;
        _out = device.DeviceOutputNode; _mix = g.CreateSubmixNode(); _tap = g.CreateFrameOutputNode(form); _mix.AddOutgoingConnection(_tap);
        _feed = g.CreateFrameInputNode(form); _post = g.CreateSubmixNode(); _feed.AddOutgoingConnection(_post); _post.AddOutgoingConnection(_out);
        _feed.AudioFrameCompleted += (_, e) => { try { e.Frame.Dispose(); } catch { } };
        _stage = new SoundStage(form.SampleRate, _channels); _graph = g;
        Silence(_feed, g.SamplesPerQuantum * 3); // a little in hand, so a slow moment isn't heard
        g.QuantumProcessed += (_, _) => Through(g);
        g.UnrecoverableErrorOccurred += (_, e) => { Log.Write("local play: the sound device went away: " + e.Error); Again(g); };
        ApplyEqualiser(); ApplyVolume(); OnGraph?.Invoke(g, _post); return true;
    }
    /// <summary>For tests: a new graph and the node with the finished sound.</summary>
    internal Action<AudioGraph, AudioSubmixNode>? OnGraph;

    void OnDevice(object s, DefaultAudioRenderDeviceChangedEventArgs e) { if (e.Role == AudioDeviceRole.Default && _graph is { } g) Again(g); }

    /// <summary>The song goes on from where it is, on the sound device that is the default now.</summary>
    async void Again(AudioGraph old)
    {
        try
        {
            await Task.Delay(300); await _lock.WaitAsync(); TimeSpan at;
            try { if (_graph != old || _disposed) return; at = Position; CloseGraph(); _from = at; } finally { _lock.Release(); }
            if (Song is { } s) await OpenAsync(s, at, ++_gen);
        }
        catch (Exception ex) { Log.Write("local play: " + ex.Message); }
    }

    static void Drop(ref MediaSourceAudioInputNode? n) { var x = n; n = null; try { x?.Dispose(); } catch { } }
    void CloseSong() { Drop(ref _going); _faded = 1; Drop(ref _in); }
    void CloseGraph() { CloseSong(); var g = _graph; _graph = null; _mix = _post = null; _out = null; _tap = null; _feed = null; _stage = null; try { g?.Dispose(); } catch { } }

    void ApplyVolume() { try { if (_out is { } o) o.OutgoingGain = _muted ? 0 : _volume; } catch (Exception ex) { Log.Write("local volume: " + ex.Message); } }
    void ApplyEqualiser()
    {
        try { if (_stage is { } s) s.Settings = Equaliser.Sound; if (_in is { } n && n.PlaybackSpeedFactor != Equaliser.Rate) { n.PlaybackSpeedFactor = Equaliser.Rate; Tell(); } }
        catch (Exception ex) { Log.Write("equaliser: " + ex.Message); }
    }

    bool _failed;
    /// <summary>The sound thread, about 100 times a second: takes what the files gave, does the effects, and passes it on.</summary>
    unsafe void Through(AudioGraph g)
    {
        if (g != _graph || _tap is not { } tap || _feed is not { } feed || _stage is not { } stage) return;
        try
        {
            using var got = tap.GetFrame(); using var from = got.LockBuffer(AudioBufferAccessMode.Read); int bytes = (int)from.Length, frames = bytes / 4 / _channels; if (frames == 0) return;
            if (_faded < 1)
            {
                _faded = Math.Min(1, _faded + _fadeStep * frames); if (_in is { } n) n.OutgoingGain = Math.Sin(_faded * Math.PI / 2); if (_going is { } o) o.OutgoingGain = Math.Cos(_faded * Math.PI / 2);
                if (_faded >= 1) { var old = _going; _going = null; Task.Run(() => { try { old?.Dispose(); } catch { } }); }
            }
            using var rf = from.CreateReference(); Bytes(rf).GetBuffer(out var a, out _);
            var put = new AudioFrame((uint)bytes);
            using (var to = put.LockBuffer(AudioBufferAccessMode.Write)) using (var rt = to.CreateReference())
            {
                Bytes(rt).GetBuffer(out var b, out _); Buffer.MemoryCopy(a, b, bytes, bytes); stage.Process((float*)b, frames);
            }
            feed.AddFrame(put);
        }
        catch (Exception ex) { if (!_failed) { _failed = true; Log.Write("local sound: " + ex.Message); } }
    }
    static unsafe void Silence(AudioFrameInputNode feed, int frames)
    {
        int bytes = frames * (int)feed.EncodingProperties.ChannelCount * 4; var f = new AudioFrame((uint)bytes);
        using (var to = f.LockBuffer(AudioBufferAccessMode.Write)) using (var r = to.CreateReference()) { Bytes(r).GetBuffer(out var b, out _); new Span<byte>(b, bytes).Clear(); }
        feed.AddFrame(f);
    }
    internal static IMemoryBufferByteAccess Bytes(Windows.Foundation.IMemoryBufferReference r) => WinRT.CastExtensions.As<IMemoryBufferByteAccess>(r);
    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    internal unsafe interface IMemoryBufferByteAccess { void GetBuffer(out byte* buffer, out uint capacity); }
    /// <summary>For tests.</summary>
    internal bool Fading => _faded < 1;

    /// <summary>The song in Windows' media controls.</summary>
    void Show(Song song)
    {
        try
        {
            var d = _tc.DisplayUpdater; d.ClearAll(); d.Type = MediaPlaybackType.Music;
            d.MusicProperties.Title = song.Title; d.MusicProperties.Artist = song.ShownArtist; d.MusicProperties.AlbumTitle = song.Album;
            var art = Path.Combine(LocalLibrary.ArtFolder, song.Art);
            if (song.Art != "" && File.Exists(art)) d.Thumbnail = Windows.Storage.Streams.RandomAccessStreamReference.CreateFromUri(new Uri(art));
            d.Update(); _tc.IsEnabled = true;
        }
        catch (Exception ex) { Log.Write("media controls: " + ex.Message); }
    }

    void Tell()
    {
        try
        {
            _tc.PlaybackStatus = Song == null ? MediaPlaybackStatus.Closed : IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            if (Song != null) _tc.UpdateTimelineProperties(new() { StartTime = TimeSpan.Zero, MinSeekTime = TimeSpan.Zero, EndTime = Duration, MaxSeekTime = Duration, Position = Position });
        }
        catch (Exception ex) { Log.Write("media controls: " + ex.Message); }
        Changed?.Invoke();
    }

    public void Resume()
    {
        if (Song is not { } s) return; IsPlaying = true;
        try { if (_in is { } n) { n.Start(); _graph?.Start(); } else _ = OpenAsync(s, _from, ++_gen); } catch (Exception ex) { Log.Write("local play: " + ex.Message); }
        Tell();
    }
    public void Pause() { IsPlaying = false; try { _in?.Stop(); _graph?.Stop(); } catch (Exception ex) { Log.Write("local pause: " + ex.Message); } Tell(); }
    public void Seek(TimeSpan to)
    {
        if (Song == null) return; if (to < TimeSpan.Zero) to = TimeSpan.Zero; _from = to;
        Drop(ref _going); _faded = 1;
        try { if (_in is { } n) { n.OutgoingGain = 1; n.Seek(to); } } catch (Exception ex) { Log.Write("local seek: " + ex.Message); }
        Tell();
    }
    /// <summary>Nothing local is playing any more (Spotify took over): Windows' media controls go back to Spotify.</summary>
    public void Stop()
    {
        _gen++; Song = null; IsPlaying = false; _from = TimeSpan.Zero; CloseSong(); try { _graph?.Stop(); } catch { }
        Tell(); try { _tc.DisplayUpdater.ClearAll(); _tc.DisplayUpdater.Update(); _tc.IsEnabled = false; } catch { }
    }
    public void Dispose()
    {
        _disposed = true; _gen++; MediaDevice.DefaultAudioRenderDeviceChanged -= OnDevice; Equaliser.Changed -= ApplyEqualiser; CloseGraph(); _keys.Dispose();
    }
}
