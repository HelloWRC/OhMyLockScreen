using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using SharpDX;

namespace OhMyLockScreen.VideoSurface;

// Scheduling follows osu!framework Video/VideoDecoder (ppy Pty Ltd, MIT).
internal sealed class FrameQueue : IDisposable
{
    private const int Capacity = 3;
    private const long SeekThreshold = 2500 * TimeSpan.TicksPerMillisecond;
    private readonly Queue<VideoFrame> _frames = new(Capacity);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _path;
    private readonly Task _worker;
    private long _generation;
    private long _target;
    private long _clockTime = long.MinValue;
    private long _dropped;
    private bool _paused;
    private bool _disposed;
    private Exception? _error;
    private long _duration;
    private volatile bool _hasAudio;
    internal bool HasAudio => _hasAudio;
    internal long Duration => Interlocked.Read(ref _duration);
    internal long Dropped => Interlocked.Read(ref _dropped);
    internal int Count
    {
        get
        {
            lock (_frames)
            {
                return _frames.Count;
            }
        }
    }
    internal Task Completion => _worker;

    internal FrameQueue(string path, nint device, long target)
    {
        _path = path;
        _target = target;
        if (device != 0)
        {
            Marshal.AddRef(device);
        }

        _worker = Task.Factory.StartNew(() => Run(device), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void Run(nint device)
    {
        try
        {
            try
            {
                Decode(device);
            }
            catch (HardwareDecodeUnavailableException) when (device != 0 && !_stop.IsCancellationRequested)
            {
                lock (_frames)
                {
                    if (_frames.TryPeek(out var first))
                    {
                        _target = first.Time;
                    }

                    Clear();
                }
                Decode(0);
            }
        }
        catch (Exception error)
        {
            lock (_frames)
            {
                _error = error;
            }
        }
        finally
        {
            if (device != 0)
            {
                Marshal.Release(device);
            }
        }
    }

    private void Decode(nint device)
    {
        using var decoder = new MediaDecoder(_path, device);
        using var converter = new PixelConverter();
        Interlocked.Exchange(ref _duration, decoder.Duration);
        _hasAudio = decoder.HasAudio;
        long generation = -1;
        long cycle = 0;
        long skipUntil = 0;
        bool hasFrame = false;
        bool pending = false;
        var token = _stop.Token;
        while (true)
        {
            long target;
            long requested;
            lock (_frames)
            {
                while (!_disposed && (_frames.Count >= Capacity || (_paused && generation == _generation && hasFrame)))
                {
                    Monitor.Wait(_frames);
                }

                if (_disposed)
                {
                    return;
                }

                target = _target;
                requested = _generation;
            }

            if (generation != requested)
            {
                long local = Duration > 0 ? target % Duration : target;
                cycle = target - local;
                if (generation >= 0 || local > 0)
                {
                    decoder.Seek(local);
                }

                generation = requested;
                skipUntil = local;
                pending = false;
                hasFrame = false;
            }

            if (!pending && !decoder.Read(token))
            {
                if (!hasFrame && skipUntil == 0)
                {
                    throw new InvalidDataException("视频没有可用帧。");
                }

                long length = hasFrame ? Math.Max(1, decoder.End) : Duration;
                if (length <= 0)
                {
                    throw new InvalidDataException("无法确定视频时长。");
                }

                Interlocked.Exchange(ref _duration, length);
                cycle += length;
                decoder.Seek(0);
                skipUntil = 0;
                hasFrame = false;
                continue;
            }

            pending = false;
            hasFrame = true;
            var frame = new VideoFrame(decoder, cycle);
            try
            {
                // In variable-rate media a frame's packet duration can end before the next PTS.
                while (decoder.Timestamp < skipUntil && decoder.Read(token))
                {
                    if (decoder.Timestamp > skipUntil)
                    {
                        pending = true;
                        break;
                    }
                    frame.Dispose();
                    frame = new VideoFrame(decoder, cycle);
                }
                skipUntil = long.MinValue;

                // 解码或格式转换落后于播放时钟时，在像素转换前跳过已过期帧，避免播放变慢却不丢帧。
                long clock = CurrentClockTime(generation);
                if (clock != long.MinValue && Duration > 0 && clock - frame.Time > SeekThreshold)
                {
                    long local = clock % Duration;
                    cycle = clock - local;
                    decoder.Seek(local);
                    skipUntil = local;
                    pending = false;
                    hasFrame = false;
                    Interlocked.Increment(ref _dropped);
                    continue;
                }
                while (clock != long.MinValue && cycle + decoder.End <= clock && decoder.Read(token))
                {
                    if (cycle + Math.Max(0, decoder.Timestamp) > clock)
                    {
                        pending = true;
                        break;
                    }
                    frame.Dispose();
                    Interlocked.Increment(ref _dropped);
                    frame = new VideoFrame(decoder, cycle);
                    clock = CurrentClockTime(generation);
                }

                frame.PrepareForUpload(converter);
                lock (_frames)
                {
                    if (_disposed || generation != _generation)
                    {
                        continue;
                    }

                    _frames.Enqueue(frame);
                    frame = null;
                }
            }
            finally
            {
                frame?.Dispose();
            }
        }
    }

    internal void Pause(bool paused)
    {
        lock (_frames)
        {
            if (_paused == paused)
            {
                return;
            }

            _paused = paused;
            Monitor.Pulse(_frames);
        }
    }

    private long CurrentClockTime(long generation)
    {
        lock (_frames)
        {
            return generation == _generation ? _clockTime : long.MinValue;
        }
    }

    internal void Seek(long time)
    {
        lock (_frames)
        {
            Clear();
            _target = time;
            _clockTime = long.MinValue;
            _generation++;
            Monitor.Pulse(_frames);
        }
    }

    internal VideoFrame? Take(long time, long? currentCycle, out bool boundary)
    {
        lock (_frames)
        {
            if (_error != null)
            {
                if (_error is SharpDXException or NotSupportedException)
                {
                    ExceptionDispatchInfo.Capture(_error).Throw();
                }

                throw new InvalidDataException("视频解码失败。", _error);
            }

            _clockTime = time;
            boundary = false;
            if (!_frames.TryPeek(out var head))
            {
                return null;
            }

            if (time - head.Time > SeekThreshold && Duration > 0)
            {
                Seek(time);
                return null;
            }

            VideoFrame? selected = null;
            // A non-zero first timestamp or a gap after a seek must not stall a stopped clock.
            while (_frames.TryPeek(out var next) && (next.Time <= time ||
                (!currentCycle.HasValue && next.CycleStart <= time)))
            {
                if (currentCycle.HasValue && currentCycle != next.CycleStart)
                {
                    boundary = selected == null;
                    break;
                }
                currentCycle = next.CycleStart;
                if (selected != null)
                {
                    selected.Dispose();
                    Interlocked.Increment(ref _dropped);
                }
                selected = _frames.Dequeue();
            }
            if (selected != null)
            {
                Monitor.Pulse(_frames);
            }

            return selected;
        }
    }

    private void Clear()
    {
        while (_frames.TryDequeue(out var frame))
        {
            frame.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_frames)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stop.Cancel();
            Clear();
            Monitor.Pulse(_frames);
        }
        _ = _worker.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }
}
