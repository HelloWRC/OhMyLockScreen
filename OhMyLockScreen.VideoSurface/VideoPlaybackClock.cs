namespace OhMyLockScreen.VideoSurface;

public enum VideoPlaybackState
{
    Closed, Opening, Buffering, Playing, Paused, Ended, Failed
}

public readonly record struct VideoPlaybackStatistics(
    bool HardwareAccelerated, long PresentedFrames, long DroppedFrames, int QueueDepth, TimeSpan ClockOffset);

public sealed class VideoLoopEventArgs : EventArgs
{
    public bool Cancel { get; set; }
}

/// <summary>跨视图共享的单调时间轴。仅共享时间和音源所有权，不保存 XAML 对象。</summary>
public sealed class VideoPlaybackClock
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private long _position;
    private long _origin;
    private long _revision;
    private bool _playing;
    private readonly Dictionary<string, object> _voices = new(StringComparer.OrdinalIgnoreCase);

    public VideoPlaybackClock() : this(TimeProvider.System) { }

    internal VideoPlaybackClock(TimeProvider time) => _time = time;

    public TimeSpan Position => TimeSpan.FromTicks(Snapshot().Time);
    public bool IsPlaying => Snapshot().Playing;
    internal event Action? Changed;

    internal (long Time, long Revision, bool Playing) Snapshot()
    {
        lock (_gate)
        {
            long elapsed = _playing ? _time.GetElapsedTime(_origin).Ticks : 0;
            return (_position + elapsed, _revision, _playing);
        }
    }

    public void Play()
    {
        lock (_gate)
        {
            if (_playing)
            {
                return;
            }

            _origin = _time.GetTimestamp();
            _playing = true;
        }
        Changed?.Invoke();
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (!_playing)
            {
                return;
            }

            _position = Snapshot().Time;
            _playing = false;
        }
        Changed?.Invoke();
    }

    public void Seek(TimeSpan position)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(position, TimeSpan.Zero);
        lock (_gate)
        {
            _position = position.Ticks;
            _origin = _time.GetTimestamp();
            _revision++;
        }
        Changed?.Invoke();
    }

    internal bool AcquireVoice(string source, object owner)
    {
        lock (_gate)
        {
            return _voices.TryAdd(source, owner) || ReferenceEquals(_voices[source], owner);
        }
    }

    internal void ReleaseVoice(string source, object owner)
    {
        lock (_gate)
        {
            if (_voices.TryGetValue(source, out var current) && ReferenceEquals(current, owner))
            {
                _voices.Remove(source);
            }
        }
    }
}
