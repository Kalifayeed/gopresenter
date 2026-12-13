using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using LibVLCSharp.Shared;
namespace GoPresenter.Helpers;

/// <summary>Independent transport; native controls serialized outside VLC event callbacks.</summary>
public sealed class MusicPlayer : IDisposable
{
    public const int DefaultVolume = 100, MaximumVolume = 200;
    public static readonly string[] SupportedExtensions = MusicLibrary.SupportedExtensions;
    private readonly object _gate = new();
    private readonly Func<IReadOnlyList<MusicAudioDevice>> _enumerate;
    private readonly List<string> _playlist = new();
    private readonly System.Threading.Timer _timer;
    private LibVLC _libVLC = null!;
    private MediaPlayer _player = null!;
    private Media? _media;
    private Equalizer? _equalizer;
    private int _index = -1, _volume = DefaultVolume, _generation, _lastApplied = -1;
    private bool _disposed, _boost, _replayGain, _routeBlocked, _routeConfirmed, _pauseOnStart;
    private string _outputId = "", _outputName = "Follow Windows default", _tone = "Flat", _status = "Stopped";
    private double _fadeSeconds = 0.6, _gain = 1, _fadeFrom, _fadeTarget;
    private double _mixLevel = 1;
    private bool _muted;
    public bool Muted
    {
        get { lock (_gate) return _muted; }
        set
        {
            lock (_gate)
            {
                _muted = value;
                if (_player != null) _player.Mute = value || !_routeConfirmed || _routeBlocked;
            }
        }
    }
    private long _fadeStart, _playStart, _lastDeviceCheck;
    private long _startPositionMs;
    private bool _seekIssued;
    private bool _fading, _pauseAfterFade, _stopAfterFade;
    public MusicPlayer() : this(MusicAudioDevices.Enumerate) { }
    internal MusicPlayer(Func<IReadOnlyList<MusicAudioDevice>> enumerate)
    {
        _enumerate = enumerate;
        _timer = new System.Threading.Timer(_ => Poll(), null, 40, 40);
    }
    public event Action<string?>? TrackChanged;
    public event Action<bool>? PlayStateChanged;
    public event Action<TimeSpan, TimeSpan>? ProgressChanged;
    public event Action? TrackEnded, PlaylistChanged;
    public event Action<string>? PlaybackFailed;
    public IReadOnlyList<string> Playlist => _playlist;
    public int CurrentIndex => _index;
    public string? CurrentTrack => _index >= 0 && _index < _playlist.Count ? _playlist[_index] : null;
    public bool IsPlaying { get { lock (_gate) return !_disposed && _player != null && _player.IsPlaying; } }
    public TimeSpan Position { get { lock (_gate) return _disposed || _player == null ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Math.Max(0, _player.Time)); } }
    public TimeSpan Duration { get { lock (_gate) return _disposed || _player == null ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Math.Max(0, _player.Length)); } }
    public string OutputId => _outputId;
    public string OutputName => _outputName;
    public string OutputStatus { get { lock (_gate) return _status; } }
    public string? ReportedOutputId { get { lock (_gate) return _disposed || _player == null ? null : _player.OutputDevice; } }
    public bool OutputBlocked => _routeBlocked;
    public bool ReadyToOutput { get { lock (_gate) return !_disposed && _player != null && !_routeBlocked && _routeConfirmed && _player.IsPlaying; } }
    public bool IsPaused { get { lock (_gate) return !_disposed && _player != null && _player.State == VLCState.Paused; } }
    public bool HasEnded { get { lock (_gate) return !_disposed && _player != null && _player.State == VLCState.Ended; } }
    public double MixLevel
    {
        get { lock (_gate) return _mixLevel; }
        set { lock (_gate) { _mixLevel = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0; ApplyVolume(); } }
    }
    public double FadeSeconds { get => _fadeSeconds; set => _fadeSeconds = double.IsFinite(value) ? Math.Clamp(value, 0, 5) : 0.6; }
    public bool BoostEnabled
    {
        get => _boost;
        set { lock (_gate) { _boost = value; _volume = Math.Min(_volume, value ? MaximumVolume : 100); ApplyVolume(); } }
    }
    public int Volume
    {
        get => _volume;
        set { lock (_gate) { _volume = Math.Clamp(value, 0, _boost ? MaximumVolume : 100); ApplyVolume(); } }
    }
    public bool ReplayGainEnabled => _replayGain;
    private void CreateEngine()
    {
        // DirectSound is deliberate: VLC mmdevice previously crashed on this PC.
        _libVLC = VlcRuntime.CreateInstance("--no-video", "--quiet", "--directx-audio-device=" + _outputId,
            "--audio-replay-gain-mode=" + (_replayGain ? "track" : "none"),
            "--audio-replay-gain-preamp=0", "--audio-replay-gain-default=0", "--audio-replay-gain-peak-protection");
        var native = new MediaPlayer(_libVLC) { Volume = 0, Mute = true };
        _player = native;
        int generation = ++_generation;
        native.Playing += (_, _) => { if (generation == _generation) PlayStateChanged?.Invoke(true); };
        native.Paused += (_, _) => { if (generation == _generation) PlayStateChanged?.Invoke(false); };
        native.Stopped += (_, _) => { if (generation == _generation) PlayStateChanged?.Invoke(false); };
        native.EndReached += (_, _) => { if (generation == _generation) TrackEnded?.Invoke(); };
        native.EncounteredError += (_, _) => { if (generation == _generation) PlaybackFailed?.Invoke("The track or selected output could not be opened."); };
        native.TimeChanged += (_, e) =>
        {
            if (generation == _generation) ProgressChanged?.Invoke(TimeSpan.FromMilliseconds(Math.Max(0, e.Time)),
                TimeSpan.FromMilliseconds(Math.Max(0, native.Length)));
        };
        _lastApplied = -1;
        ApplyTone();
    }
    public void SelectOutput(string id, string name)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (id.Length > 0 && !Guid.TryParse(id, out _)) throw new ArgumentException("Invalid audio device identifier.");
            if (_player == null) {
                _outputId = id; _outputName = name; _routeBlocked = false; _status = "Selected: " + name;
                if(id.Length>0) ValidateAvailability(_enumerate());
                return;
            }
            bool active = _player.IsPlaying, paused = _player.State == VLCState.Paused || _pauseOnStart || _pauseAfterFade || _routeBlocked;
            double seconds = Position.TotalSeconds;
            StopNative(); ReleaseEngine();
            _outputId = id; _outputName = name; _routeConfirmed = false; _routeBlocked = false;
            CreateEngine();
            ValidateAvailability(_enumerate());
            _status = _routeBlocked ? "Output unavailable — choose an output, then press Play" : "Selected: " + name;
            if ((active || paused) && !_routeBlocked && _index >= 0) PlayCore(_index, seconds, paused);
        }
    }
    public void SetReplayGain(bool enabled)
    {
        lock (_gate) { if (_replayGain != enabled) { _replayGain = enabled; SelectOutput(_outputId, _outputName); } }
    }
    public void RefreshOutputs() { lock (_gate) { if (!_disposed) ValidateAvailability(_enumerate()); } }
    private void ValidateAvailability(IReadOnlyList<MusicAudioDevice> devices)
    {
        if (!MusicAudioDevices.IsAvailable(_outputId, devices)) BlockOutput("Output disconnected: " + _outputName + ". Choose an output, then press Play.");
    }
    private void BlockOutput(string reason)
    {
        if (_player != null) { _player.Mute = true; if (_player.IsPlaying) _player.SetPause(true); }
        _routeBlocked = true; _routeConfirmed = false; CancelFade();
        _status = reason;
    }
    public void LoadFolder(string folder) => SetPlaylist(MusicLibrary.Scan(folder));
    public void AppendTracks(IEnumerable<string> files)
    {
        lock (_gate) { ObjectDisposedException.ThrowIf(_disposed, this); _playlist.AddRange(files); PlaylistChanged?.Invoke(); }
    }
    internal void ReplacePlaylistKeepingPlayback(IEnumerable<string> files, int currentIndex)
    {
        lock (_gate) { _playlist.Clear(); _playlist.AddRange(files); _index = currentIndex; }
    }
    public void SetPlaylist(IEnumerable<string> files)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopNative(); _media?.Dispose(); _media = null;
            _playlist.Clear(); _playlist.AddRange(files); _index = -1;
            PlaylistChanged?.Invoke(); TrackChanged?.Invoke(null);
        }
    }
    public void PlayAt(int index) => PlayAt(index, 0);
    public void PlayAt(int index, double seconds) => TryPlayAt(index, seconds);
    public bool TryPlayAt(int index, double seconds = 0)
    {
        lock (_gate)
        {
            if (_disposed || index < 0 || index >= _playlist.Count) return false;
            try { PlayCore(index, double.IsFinite(seconds) ? Math.Max(0, seconds) : 0, false); return true; }
            catch (Exception exception)
            {
                AppLog.Write("music", "Track playback failed.", exception);
                _status = exception.Message; PlaybackFailed?.Invoke(exception.Message);
                return false;
            }
        }
    }
    private void PlayCore(int index, double seconds, bool paused)
    {
        if (!File.Exists(_playlist[index])) throw new FileNotFoundException("This music file has moved or been deleted.");
        if (_player == null) CreateEngine();
        var devices = _enumerate();
        if (!MusicAudioDevices.IsAvailable(_outputId, devices)) { ValidateAvailability(devices); throw new InvalidOperationException(_status); }
        StopNative(); _routeBlocked = false; _routeConfirmed = false; _pauseOnStart = paused; _index = index;
        _media?.Dispose(); _media = new Media(_libVLC, _playlist[index], FromType.FromPath);
        if (seconds > 0) _media.AddOption(":start-time=" + seconds.ToString("0.###", CultureInfo.InvariantCulture));
        _startPositionMs = (long)Math.Min(seconds * 1000, long.MaxValue);
        _seekIssued = false;
        _player!.Mute = true; _player.Volume = 0; _lastApplied = 0; _gain = 0;
        _playStart = Stopwatch.GetTimestamp(); _status = "Opening output: " + _outputName;
        if (!_player.Play(_media)) throw new InvalidOperationException("The music player could not start this track.");
        TrackChanged?.Invoke(_playlist[index]);
    }
    public void Toggle()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_player == null) { if(_playlist.Count > 0) PlayAt(Math.Max(0,_index)); return; }
            if (_player.IsPlaying && !_pauseOnStart && !_pauseAfterFade) { if (!_routeConfirmed) _pauseOnStart = true; else BeginFade(0, pause: true); return; }
            if (_index < 0) { if (_playlist.Count > 0) PlayAt(0); return; }
            if (_routeBlocked) { PlayAt(_index, Position.TotalSeconds); return; }
            CancelFade(); _pauseOnStart = false; _routeConfirmed = false; _player.Mute = true; _gain = 0;
            _player.Volume = 0; _lastApplied = 0;
            _playStart = Stopwatch.GetTimestamp(); _player.Play();
        }
    }
    public void Next() { lock (_gate) { if (_playlist.Count > 0) PlayAt((_index + 1 + _playlist.Count) % _playlist.Count); } }
    public void Previous()
    {
        lock (_gate)
        {
            if (_playlist.Count == 0) return;
            if (_player != null && _player.Time > 3000 && _index >= 0) Seek(TimeSpan.Zero);
            else PlayAt((_index - 1 + _playlist.Count) % _playlist.Count);
        }
    }
    public void Seek(TimeSpan position)
    {
        lock (_gate) {
            if(_disposed || _player==null || _player.Length<=0) return;
            _startPositionMs=Math.Clamp((long)position.TotalMilliseconds,0,_player.Length);
            _player.Mute=true; _routeConfirmed=false; _playStart=Stopwatch.GetTimestamp(); _seekIssued=false;
            _player.Time=_startPositionMs;
        }
    }
    public void Stop() { lock (_gate) { if (!_disposed) StopNative(); } }
    public void FadeOutAndStop() { lock (_gate) { if (!_disposed) { if (_player != null && _player.IsPlaying && _routeConfirmed) BeginFade(0, stop: true); else StopNative(); } } }
    private void StopNative()
    {
        CancelFade(); _pauseOnStart = false; if (_player != null) { _player.Mute = true; _player.Stop(); } _routeConfirmed = false;
        _startPositionMs = 0; _seekIssued = false;
        if (!_routeBlocked) _status = "Stopped — " + _outputName;
    }
    public void SetTone(string preset) { lock (_gate) { if (!_disposed) { _tone = preset; ApplyTone(); } } }
    private void ApplyTone()
    {
        if (_player == null) return;
        var equalizer = new Equalizer();
        equalizer.SetPreamp(_tone == "Flat" ? 0 : -3);
        float[] bands = _tone switch
        {
            "Speech" => [-4, -3, -2, 0, 2, 3, 2, 0, -1, -2],
            "Warm" => [2, 2, 1, 0, 0, -1, -1, 0, 0, 0],
            _ => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
        };
        for (uint index = 0; index < bands.Length; index++) equalizer.SetAmp(bands[index], index);
        if (!_player.SetEqualizer(equalizer)) { equalizer.Dispose(); throw new InvalidOperationException("Could not apply tone."); }
        _equalizer?.Dispose(); _equalizer = equalizer;
    }
    internal static double FadeGain(double from, double to, double progress) => from + (to - from) * Math.Clamp(progress, 0, 1);
    private void BeginFade(double target, bool pause = false, bool stop = false)
    {
        _fadeFrom = _gain; _fadeTarget = target; _fadeStart = Stopwatch.GetTimestamp();
        _pauseAfterFade = pause; _stopAfterFade = stop; _fading = true;
    }
    private void CancelFade() { _fading = false; _pauseAfterFade = false; _stopAfterFade = false; }
    private void ApplyVolume()
    {
        int applied = (int)Math.Round(_volume * _gain * _mixLevel);
        if (_lastApplied == applied || _disposed || _player == null) return;
        _player.Volume = applied; _lastApplied = applied;
    }
    private void Poll()
    {
        lock (_gate)
        {
            if (_disposed || _player == null) return;
            try
            {
                if (Stopwatch.GetElapsedTime(_lastDeviceCheck).TotalSeconds >= 1)
                {
                    _lastDeviceCheck = Stopwatch.GetTimestamp(); ValidateAvailability(_enumerate());
                }
                if (_routeBlocked) return;
                if (_player.State == VLCState.Ended) { CancelFade(); _status = "Ended — " + _outputName; return; }
                if (_player.State == VLCState.Error) { BlockOutput("Track or audio output failed — playback paused."); return; }
                if (_pauseOnStart && _player.State == VLCState.Paused) { _status = "Paused — " + _outputName; return; }
                if (_player.IsPlaying)
                {
                    bool matches = _outputId.Length == 0 || MusicAudioDevices.Same(_outputId, _player.OutputDevice);
                    if (!matches)
                    {
                        _player.Mute = true;
                        if (_routeConfirmed || Stopwatch.GetElapsedTime(_playStart).TotalSeconds > 3)
                            BlockOutput("Could not verify selected output: " + _outputName + ". Playback paused.");
                        return;
                    }
                    // Some decoders report Playing before applying start-time. Keep the
                    // output muted until the requested seek is reflected in the clock.
                    if (_startPositionMs > 0)
                    {
                        if (_player.Length > 0) _startPositionMs = Math.Min(_startPositionMs, Math.Max(0, _player.Length - 1));
                        if (_player.Time < _startPositionMs - 250)
                        {
                            if (!_seekIssued && _player.IsSeekable) { _player.Time = _startPositionMs; _seekIssued = true; }
                            if (Stopwatch.GetElapsedTime(_playStart).TotalSeconds > 8) BlockOutput("Could not restore track position. Press Play to retry.");
                            return;
                        }
                        _startPositionMs = 0;
                    }
                    if (_pauseOnStart) { _player.Mute = true; _player.SetPause(true); _status = "Pausing — " + _outputName; return; }
                    if (!_routeConfirmed) { _routeConfirmed = true; BeginFade(1); }
                    _status = _outputId.Length == 0 ? "Playing — Windows default" : "Playing — " + _outputName;
                }
                if (_fading)
                {
                    double progress = _fadeSeconds <= 0 ? 1 : Stopwatch.GetElapsedTime(_fadeStart).TotalSeconds / _fadeSeconds;
                    _gain = FadeGain(_fadeFrom, _fadeTarget, progress); ApplyVolume();
                    if (progress >= 1)
                    {
                        bool pause = _pauseAfterFade, stop = _stopAfterFade; CancelFade();
                        if (stop) StopNative();
                        else if (pause) { _pauseOnStart = true; _player.SetPause(true); _status = "Pausing — " + _outputName; }
                    }
                }
                if (_player.IsPlaying && _routeConfirmed) _player.Mute = _muted;
            }
            catch (Exception exception)
            {
                try { BlockOutput("Audio check failed — playback paused. Refresh outputs."); } catch { }
                AppLog.Write("music", "Audio output check failed.", exception);
            }
        }
    }
    public static string CreateTestTone()
    {
        string path = Path.Combine(Path.GetTempPath(), "GoPresenter-output-test-" + Guid.NewGuid().ToString("N") + ".wav");
        const int rate = 48000, samples = rate;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + samples * 2);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
        writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2);
        writer.Write((short)2); writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(samples * 2);
        for (int i = 0; i < samples; i++)
        {
            double envelope = Math.Min(1, Math.Min(i / 480.0, (samples - 1 - i) / 480.0));
            writer.Write((short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 32767 * 0.1 * envelope));
        }
        return path;
    }
    private void ReleaseEngine()
    {
        _generation++; _media?.Dispose(); _media = null;
        _player?.Dispose(); _player = null!; _equalizer?.Dispose(); _equalizer = null; _libVLC?.Dispose();
    }
    public void Dispose()
    {
        _timer.Dispose();
        lock (_gate) { if (!_disposed) { StopNative(); _disposed = true; ReleaseEngine(); } }
    }
}
