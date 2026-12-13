using System.Diagnostics;
using System.IO;

namespace GoPresenter.Helpers;

/// <summary>Two native players, one playlist transport. No playback control runs in VLC callbacks.</summary>
public sealed class MusicSession : IDisposable
{
    private readonly object _gate = new();
    private readonly System.Threading.Timer _timer;
    private MusicPlayer _active, _standby;
    private readonly MusicQueue _queue = new(0);
    private List<string> _playlist = new();
    private MusicPlayer? _ended;
    private bool _disposed, _wantPlaying, _paused, _preparing, _armed, _startingMix, _mixing, _nextRequested, _waitingPause;
    private int _preparedIndex = -1;
    private long _mixStart, _pauseAt, _prepareAt, _resumeAt, _lastSeek;
    private double _mixDuration, _crossfade = 10, _fade = 0.6;
    private bool _autoAdvance = true;
    private bool _trimHead;
    public bool TrimSilence { get; set; } = true;
    public string SilenceStatus => !TrimSilence ? "Silence trim off" : MusicSilence.Get(CurrentTrack) is MusicBounds bounds ? $"Silence trim: start {bounds.Start:0.00}s / end {bounds.End:0.00}s" : "Analyzing track edges…";
    private string _message = "";
    private string _tone = "Flat";
    public MusicSession() : this(() => new MusicPlayer()) { }
    internal MusicSession(Func<MusicPlayer> factory)
    {
        _active = factory(); _standby = factory(); _standby.MixLevel = 0;
        Wire(_active); Wire(_standby);
        _timer = new System.Threading.Timer(_ => Tick(), null, 60, 60);
    }
    public event Action<string?>? TrackChanged;
    public event Action<bool>? PlayStateChanged;
    public event Action<TimeSpan, TimeSpan>? ProgressChanged;
    public event Action? PlaylistChanged;
    public event Action<string>? PlaybackFailed;
    public IReadOnlyList<string> Playlist => _playlist;
    public int CurrentIndex { get { lock (_gate) return _queue.Current; } }
    public string? CurrentTrack => At(CurrentIndex);
    public string? NextTrack { get { lock (_gate) return At(_preparedIndex >= 0 ? _preparedIndex : _queue.PeekNext()); } }
    public int? NextIndex { get { lock (_gate) return _preparedIndex >= 0 ? _preparedIndex : _queue.PeekNext(); } }
    public TimeSpan Position => _active.Position;
    public TimeSpan Duration => _active.Duration;
    public TimeSpan NextPosition { get { lock (_gate) return _preparedIndex >= 0 ? _standby.Position : TimeSpan.Zero; } }
    public TimeSpan NextDuration { get { lock (_gate) return _preparedIndex >= 0 ? _standby.Duration : TimeSpan.Zero; } }
    public bool IsPlaying => _active.IsPlaying || (_mixing && _standby.IsPlaying);
    public bool IsMixing { get { lock (_gate) return _mixing; } }
    public double MixProgress { get { lock (_gate) return _mixing ? _standby.MixLevel : 0; } }
    public string NextStatus { get { lock (_gate) return _mixing ? "Crossfading" : _startingMix ? "Starting next track" : _armed ? "Ready" : _preparing ? "Loading" : _message.Length > 0 ? _message : "Waiting"; } }
    public string OutputId => _active.OutputId;
    public string OutputName => _active.OutputName;
    public string OutputStatus => _active.OutputStatus;
    public string? ReportedOutputId => _active.ReportedOutputId;
    public bool OutputBlocked => _active.OutputBlocked;
    public int Volume { get => _active.Volume; set { lock (_gate) { _active.Volume = value; _standby.Volume = value; } } }
    public bool Muted { get { lock (_gate) return _active.Muted; } set { lock (_gate) { _active.Muted = value; _standby.Muted = value; } } }
    public bool BoostEnabled { get => _active.BoostEnabled; set { lock (_gate) { _active.BoostEnabled = value; _standby.BoostEnabled = value; } } }
    public double FadeSeconds { get => _fade; set { lock (_gate) { _fade = value; _active.FadeSeconds = value; if (_mixing) _standby.FadeSeconds = value; } } }
    public bool ReplayGainEnabled => _active.ReplayGainEnabled;
    public bool AutoAdvance { get => _autoAdvance; set { lock (_gate) { _autoAdvance = value; if (!value && !_mixing) CancelPrepared(); } } }
    public double CrossfadeSeconds { get => _crossfade; set { lock (_gate) _crossfade = double.IsFinite(value) ? Math.Clamp(value, 0, 15) : 10; } }
    public MusicRepeatMode Repeat { get => _queue.Repeat; set { lock (_gate) { if (!_mixing) CancelPrepared(); _queue.Repeat = value; _queue.Invalidate(); if(value != MusicRepeatMode.Off) { _autoAdvance = true; if(_crossfade<=0) _crossfade=10; } } } }
    public bool Shuffle { get => _queue.Shuffle; set { lock (_gate) { if (!_mixing) CancelPrepared(); _queue.Shuffle = value; _queue.Invalidate(); } } }
    public string Tone => _tone;
    private string? At(int? index) => index >= 0 && index < _playlist.Count ? _playlist[index.Value] : null;
    private void Wire(MusicPlayer player)
    {
        player.TrackEnded += () => Interlocked.Exchange(ref _ended, player);
        player.PlayStateChanged += playing => { if (ReferenceEquals(player, _active)) PlayStateChanged?.Invoke(playing); };
        player.ProgressChanged += (position, duration) => { if (ReferenceEquals(player, _active)) ProgressChanged?.Invoke(position, duration); };
        player.PlaybackFailed += error => { if (ReferenceEquals(player, _active)) PlaybackFailed?.Invoke(error); };
    }

    public void SetPlaylist(IEnumerable<string> files)
    {
        lock (_gate)
        {
            Stop(); _playlist = files.ToList(); _queue.Reset(_playlist.Count);
            _active.SetPlaylist(_playlist); _standby.SetPlaylist(_playlist);
            PlaylistChanged?.Invoke(); TrackChanged?.Invoke(null);
        }
    }
    public void LoadFolder(string folder) => SetPlaylist(MusicLibrary.Scan(folder));
    public void AddTracks(IEnumerable<string> files)
    {
        lock (_gate)
        {
            var added = files.Where(File.Exists).ToArray();
            _playlist.AddRange(added); _queue.Extend(_playlist.Count);
            _active.AppendTracks(added); _standby.AppendTracks(added); PlaylistChanged?.Invoke();
        }
    }
    public void PlayAt(int index) => TryPlayAt(index);
    public void EditPlaylist(IEnumerable<string> files, int currentIndex)
    {
        lock (_gate)
        {
            if (_mixing || _startingMix) throw new InvalidOperationException("Wait for the crossfade to finish before editing the queue.");
            var updated = files.ToList();
            if (_queue.Current >= 0 && (currentIndex < 0 || currentIndex >= updated.Count || updated[currentIndex] != CurrentTrack))
                throw new InvalidOperationException("Keep the current track in the queue until playback has stopped and a new playlist is loaded.");
            CancelPrepared(); _playlist = updated; _queue.Reset(updated.Count);
            if (currentIndex >= 0) _queue.Commit(currentIndex, false);
            _active.ReplacePlaylistKeepingPlayback(updated, currentIndex);
            _standby.ReplacePlaylistKeepingPlayback(updated, -1);
            PlaylistChanged?.Invoke();
        }
    }
    public void PlayAt(int index, double seconds) => TryPlayAt(index, seconds);
    public bool TryPlayAt(int index, double seconds = 0) => Start(index, seconds, true);
    private bool Start(int index, double seconds, bool remember)
    {
        lock (_gate)
        {
            if (_disposed || index < 0 || index >= _playlist.Count) return false;
            CancelPrepared(); _ended = null; _paused = false; _message = "";
            _trimHead = seconds <= 0;
            if(TrimSilence) { _ = MusicSilence.Request(_playlist[index]); var bounds = MusicSilence.Get(_playlist[index]); if(seconds<=0 && bounds!=null) seconds=bounds.Start; }
            _active.FadeSeconds = _fade; _active.MixLevel = 1;
            if (!_active.TryPlayAt(index, seconds)) return false;
            _queue.Commit(index, remember); _wantPlaying = true; TrackChanged?.Invoke(_playlist[index]); return true;
        }
    }
    public void Toggle()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_paused)
            {
                if (_mixing) { _mixStart += Stopwatch.GetTimestamp() - _pauseAt; _standby.Toggle(); }
                _active.Toggle(); _paused = false; _wantPlaying = true; return;
            }
            if (_active.IsPlaying)
            {
                if (!_mixing && (_preparing || _startingMix)) CancelPrepared();
                _active.Toggle(); if (_mixing) _standby.Toggle();
                _paused = true; _pauseAt = Stopwatch.GetTimestamp(); return;
            }
            if (_queue.Current < 0 || _active.HasEnded) TryPlayAt(Math.Max(0, _queue.Current));
            else { _active.Toggle(); _wantPlaying = true; }
        }
    }
    public void QueueNext(int index) { lock (_gate) { if (_mixing) throw new InvalidOperationException("Finish the current mix with Next before choosing another queued track."); CancelPrepared(); _queue.QueueNext(index); _message = "Next track queued"; } }
    public void Next()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_mixing) { Promote(); return; }
            int? next = _queue.PeekNext(manual: true);
            if (!next.HasValue) { Stop(); return; }
            if (!_active.IsPlaying || _paused) { TryPlayAt(next.Value); return; }
            if (_preparedIndex != next.Value) { CancelPrepared(); Prepare(next.Value); }
            _nextRequested = true; _wantPlaying = true;
        }
    }
    public void Previous()
    {
        lock (_gate)
        {
            if (Position.TotalSeconds > 3) { Seek(TimeSpan.Zero); return; }
            int previous = _queue.Previous();
            Start(previous, 0, false);
        }
    }
    public void Seek(TimeSpan position) { lock (_gate) { _lastSeek = Stopwatch.GetTimestamp(); CancelPrepared(); _active.Seek(position); } }
    public void Stop()
    {
        lock (_gate)
        {
            _wantPlaying = false; _paused = false; _active.Stop(); CancelPrepared(); _ended = null;
        }
    }
    public void FadeOutAndStop()
    {
        lock (_gate)
        {
            _wantPlaying = false; _paused = false;
            _active.FadeOutAndStop(); _standby.FadeOutAndStop();
            _mixing = _startingMix = _preparing = _armed = false; _preparedIndex = -1; _ended = null;
        }
    }
    public void SelectOutput(string id, string name)
    {
        lock (_gate) { CancelPrepared(); _active.SelectOutput(id, name); _standby.SelectOutput(id, name); }
    }
    public void SetReplayGain(bool enabled)
    {
        lock (_gate) { CancelPrepared(); _active.SetReplayGain(enabled); _standby.SetReplayGain(enabled); }
    }
    public void SetTone(string tone) { lock (_gate) { _tone = tone; _active.SetTone(tone); _standby.SetTone(tone); } }
    public void RefreshOutputs() { lock (_gate) { _active.RefreshOutputs(); _standby.RefreshOutputs(); } }
    private void CancelPrepared()
    {
        _standby.Stop(); _standby.MixLevel = 0; _active.MixLevel = 1;
        _mixing = _startingMix = _preparing = _armed = _nextRequested = _waitingPause = false; _preparedIndex = -1;
    }
    private void Prepare(int index)
    {
        if(TrimSilence) _ = MusicSilence.Request(_playlist[index]);
        _standby.Stop(); _standby.MixLevel = 0; _standby.FadeSeconds = 0;
        _preparedIndex = index; _prepareAt = Stopwatch.GetTimestamp();
        _preparing = _standby.TryPlayAt(index); _armed = _waitingPause = false;
        if (!_preparing) { _queue.MarkFailed(index); _preparedIndex = -1; _message = "Could not load next track"; }
    }
    private void Promote()
    {
        _active.Stop();
        (_active, _standby) = (_standby, _active);
        _active.MixLevel = 1; _active.FadeSeconds = _fade; _standby.MixLevel = 0;
        _queue.Commit(_preparedIndex); _preparedIndex = -1;
        _mixing = _startingMix = _preparing = _armed = _nextRequested = _waitingPause = _trimHead = false; _ended = null; _message = "";
        TrackChanged?.Invoke(CurrentTrack);
        PlayStateChanged?.Invoke(_active.IsPlaying);
    }
    private void Tick()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                if (_active.OutputBlocked) { if (_wantPlaying) CancelPrepared(); _wantPlaying = false; return; }
                if (!_wantPlaying || _paused) return;
                if (_preparedIndex >= 0 && !_mixing && (_standby.OutputBlocked ||
                    (_startingMix && Stopwatch.GetElapsedTime(_resumeAt).TotalSeconds > 8)))
                {
                    _queue.MarkFailed(_preparedIndex); CancelPrepared(); _message = "Incoming track could not resume — choose another"; return;
                }
                if (_preparing)
                {
                    if (_standby.OutputBlocked || Stopwatch.GetElapsedTime(_prepareAt).TotalSeconds > 10)
                    {
                        _queue.MarkFailed(_preparedIndex); CancelPrepared(); _message = "Next track unavailable — choose another";
                    }
                    else if (_waitingPause && _standby.IsPaused) { _preparing = false; _armed = true; }
                    else if (!_waitingPause && _standby.ReadyToOutput) { _standby.Toggle(); _waitingPause = true; }
                }
                bool ended = ReferenceEquals(Interlocked.Exchange(ref _ended, null), _active) || _active.HasEnded;
                if (_mixing)
                {
                    if (_standby.OutputBlocked || _standby.HasEnded) { _queue.MarkFailed(_preparedIndex); CancelPrepared(); _message = "Incoming track failed or ended early"; return; }
                    double progress = _mixDuration <= 0 ? 1 : Stopwatch.GetElapsedTime(_mixStart).TotalSeconds / _mixDuration;
                    _active.MixLevel = 1 - Math.Clamp(progress, 0, 1); _standby.MixLevel = Math.Clamp(progress, 0, 1);
                    if (progress >= 1 || ended) Promote();
                    return;
                }
                var currentBounds = TrimSilence ? MusicSilence.Get(CurrentTrack) : null;
                var nextBounds = TrimSilence ? MusicSilence.Get(NextTrack) : null;
                if(_trimHead && currentBounds!=null) { if(Position.TotalSeconds < currentBounds.Start && _active.ReadyToOutput) _active.Seek(TimeSpan.FromSeconds(currentBounds.Start)); _trimHead=false; }
                double end = currentBounds?.End ?? Duration.TotalSeconds;
                double remaining = Math.Max(0, end - Position.TotalSeconds);
                double overlap = Math.Min(_crossfade, Math.Max(0,end-(currentBounds?.Start??0)) / 2);
                if (_preparedIndex >= 0 && _standby.Duration.TotalSeconds > 0) overlap = Math.Min(overlap, (nextBounds!=null ? nextBounds.End-nextBounds.Start : _standby.Duration.TotalSeconds) / 2);
                if (_armed && (_nextRequested || ended || (_autoAdvance && overlap > 0 && Duration.TotalSeconds > 0 && remaining <= overlap)))
                {
                    _standby.Seek(TimeSpan.FromSeconds(nextBounds?.Start??0)); _standby.Toggle(); _armed = false; _startingMix = true; _resumeAt = Stopwatch.GetTimestamp();
                }
                if (_startingMix && !_preparing && _standby.ReadyToOutput)
                {
                    _mixDuration = ended ? 0 : Math.Min(overlap, remaining);
                    _mixStart = Stopwatch.GetTimestamp(); _standby.FadeSeconds = _fade; _mixing = true;
                    if (_mixDuration <= 0) Promote();
                    return;
                }
                if (ended && _preparedIndex < 0)
                {
                    if (!_autoAdvance || !_queue.PeekNext().HasValue) { _wantPlaying = false; return; }
                    Prepare(_queue.PeekNext()!.Value); _nextRequested = true;
                }
                if (_autoAdvance && _preparedIndex < 0 && _active.ReadyToOutput &&
                    Stopwatch.GetElapsedTime(_lastSeek).TotalSeconds > 0.5 && _queue.PeekNext() is int next) Prepare(next);
            }
            catch (Exception exception)
            {
                _wantPlaying = false; CancelPrepared(); _active.Stop();
                _message = "Music transport stopped after an error"; PlaybackFailed?.Invoke(exception.Message);
                AppLog.Write("music", "Music deck transport failed.", exception);
            }
        }
    }
    public void Dispose()
    {
        _timer.Dispose();
        lock (_gate) { if (!_disposed) { _disposed = true; _active.Dispose(); _standby.Dispose(); } }
    }
}
