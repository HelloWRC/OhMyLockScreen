using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using FFmpeg.AutoGen.Abstractions;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.MediaProperties;
using Windows.Media.Render;
using WinRT;
using static FFmpeg.AutoGen.Abstractions.ffmpeg;

namespace OhMyLockScreen.VideoSurface;

internal sealed class VideoAudio : IDisposable
{
    internal const int Rate = 48000;
    private const int Channels = 2;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<Block> _blocks = Channel.CreateBounded<Block>(16);
    private readonly VideoPlaybackClock _clock;
    private readonly string _path;
    private readonly long _duration;
    private readonly bool _loop;
    private readonly Lock _gate = new();
    private AudioGraph? _graph;
    private AudioFrameInputNode? _node;
    private long _cursor = -1;
    private Block? _current;
    private bool _disposed;
    private long _submitted;
    private long _offset;
    internal long Submitted => Interlocked.Read(ref _submitted);
    internal TimeSpan Offset => TimeSpan.FromSeconds((double)Interlocked.Read(ref _offset) / Rate);
    internal Exception? Failure { get; private set; }
    internal sealed record Block(long Start, float[] Samples, int Count);

    internal VideoAudio(VideoPlaybackClock clock, string path, long duration, bool loop)
    {
        _clock = clock;
        _path = path;
        _duration = duration;
        _loop = loop;
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        var token = _stop.Token;
        try
        {
            var settings = new AudioGraphSettings(AudioRenderCategory.Media)
            {
                QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency,
                EncodingProperties = AudioEncodingProperties.CreatePcm(Rate, Channels, 32)
            };
            settings.EncodingProperties.Subtype = MediaEncodingSubtypes.Float;
            var result = await AudioGraph.CreateAsync(settings);
            using var graph = result.Graph;
            if (token.IsCancellationRequested)
            {
                return;
            }

            if (graph == null)
            {
                throw new InvalidOperationException($"AudioGraph: {result.Status}");
            }

            var device = await graph.CreateDeviceOutputNodeAsync();
            using var output = device.DeviceOutputNode;
            if (token.IsCancellationRequested)
            {
                return;
            }

            if (output == null)
            {
                throw new InvalidOperationException($"AudioDevice: {device.Status}");
            }

            using var node = graph.CreateFrameInputNode(settings.EncodingProperties);
            node.AddOutgoingConnection(output);
            node.QuantumStarted += Fill;
            node.AudioFrameCompleted += FrameCompleted;
            try
            {
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    _graph = graph;
                    _node = node;
                }
                var producer = Task.Run(() => Produce(token), token);
                if (await _blocks.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    lock (_gate)
                    {
                        if (!_disposed)
                        {
                            graph.Start();
                        }
                    }
                }
                await producer.ConfigureAwait(false);
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    _node = null;
                    _graph = null;
                }
                node.QuantumStarted -= Fill;
                node.AudioFrameCompleted -= FrameCompleted;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Debug.WriteLine($"视频音频不可用：{error}");
            Failure = error;
            _stop.Cancel();
        }
    }

    private static void FrameCompleted(AudioFrameInputNode sender, AudioFrameCompletedEventArgs args) =>
        args.Frame.Dispose();

    private static long Samples(long ticks) => (long)Math.Round(ticks * (double)Rate / TimeSpan.TicksPerSecond);

    private async Task Produce(CancellationToken token)
    {
        try
        {
            using var decoder = new MediaDecoder(_path, audio: true);
            long duration = _duration > 0 ? _duration : decoder.Duration;
            long time = _clock.Position.Ticks;
            while (!token.IsCancellationRequested)
            {
                long local = duration > 0 ? time % duration : time;
                long cycle = time - local;
                if (time > 0)
                {
                    decoder.Seek(Math.Max(0, local - TimeSpan.TicksPerSecond / 4));
                }

                using var resampler = new Resampler();
                long limit = duration <= 0 ? long.MaxValue : Samples(cycle + duration);
                bool wrote = false;
                while (decoder.Read(token))
                {
                    var block = resampler.Convert(decoder, Samples(cycle + decoder.Timestamp), limit);
                    if (block.Start >= limit)
                    {
                        break;
                    }

                    if (block.Count > 0)
                    {
                        await _blocks.Writer.WriteAsync(block, token).ConfigureAwait(false);
                        wrote = true;
                    }
                }
                if (resampler.Drain(limit) is { } tail)
                {
                    await _blocks.Writer.WriteAsync(tail, token).ConfigureAwait(false);
                }

                if (!_loop || duration <= 0 || (!wrote && local == 0))
                {
                    return;
                }

                time = Math.Max(cycle + duration, _clock.Position.Ticks);
            }
        }
        finally
        {
            _blocks.Writer.TryComplete();
        }
    }

    private sealed unsafe class Resampler : IDisposable
    {
        private SwrContext* _context;
        private long _next;

        internal Block Convert(MediaDecoder decoder, long start, long limit)
        {
            var frame = decoder.Frame;
            if (_context == null)
            {
                AVChannelLayout output;
                av_channel_layout_default(&output, Channels);
                fixed (SwrContext** context = &_context)
                {
                    NativeMedia.Check(swr_alloc_set_opts2(context, &output, AVSampleFormat.AV_SAMPLE_FMT_FLT,
                        Rate, NativeMedia.Layout(frame), (AVSampleFormat)frame->format, frame->sample_rate, 0, null));
                }

                NativeMedia.Check(swr_init(_context));
                _next = start;
            }
            if (Math.Abs(start - _next) > Rate / 100)
            {
                _next = start;
            }

            int input = frame->nb_samples;
            long frameDuration = NativeMedia.Duration(frame);
            if (frameDuration > 0 && decoder.End > decoder.Timestamp)
            {
                input = Math.Min(input, (int)Math.Ceiling((decoder.End - decoder.Timestamp) *
                    (double)frame->sample_rate / TimeSpan.TicksPerSecond));
            }

            return Read(frame->extended_data, input, limit);
        }

        internal Block? Drain(long limit) => _context == null || _next >= limit ? null : Read(null, 0, limit);

        private Block Read(byte** source, int count, long limit)
        {
            int capacity = NativeMedia.Check(swr_get_out_samples(_context, count));
            float[] samples = new float[capacity * Channels];
            fixed (float* data = samples)
            {
                byte* destination = (byte*)data;
                int written = NativeMedia.Check(swr_convert(_context, &destination, capacity, source, count));
                var block = new Block(_next, samples, (int)Math.Clamp(limit - _next, 0, written));
                _next += written;
                return block;
            }
        }

        public void Dispose()
        {
            fixed (SwrContext** context = &_context)
            {
                swr_free(context);
            }
        }
    }

    private unsafe void Fill(AudioFrameInputNode sender, FrameInputNodeQuantumStartedEventArgs args)
    {
        int count = args.RequiredSamples;
        if (count <= 0)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed || _graph == null)
            {
                return;
            }

            AudioFrame? frame = null;
            try
            {
                long now = Samples(_clock.Position.Ticks) + _graph.LatencyInSamples;
                if (_cursor < 0 || Math.Abs(_cursor - now) > Rate / 50)
                {
                    _cursor = now;
                }

                Interlocked.Exchange(ref _offset, _cursor - now);
                uint bytes = checked((uint)(count * Channels * sizeof(float)));
                frame = new AudioFrame(bytes);
                using (var buffer = frame.LockBuffer(AudioBufferAccessMode.Write))
                using (var reference = buffer.CreateReference())
                {
                    buffer.Length = bytes;
                    using var access = ((IWinRTObject)reference).NativeObject.As<WinRT.Interop.IUnknownVftbl>(new Guid("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d"));
                    nint pointer = access.ThisPtr;
                    var getBuffer = (delegate* unmanaged[Stdcall]<nint, float**, uint*, int>)(*(nint**)pointer)[3];
                    float* data;
                    uint capacity;
                    Marshal.ThrowExceptionForHR(getBuffer(pointer, &data, &capacity));
                    if (capacity < bytes)
                    {
                        throw new InvalidOperationException("音频缓冲区过小。");
                    }

                    var samples = new Span<float>(data, count * Channels);
                    samples.Clear();
                    if (_clock.IsPlaying)
                    {
                        CopyTo(samples, count);
                    }
                }
                sender.AddFrame(frame);
                frame = null;
            }
            catch (Exception error)
            {
                frame?.Dispose();
                Debug.WriteLine($"音频输出失败：{error}");
                Failure = error;
                _stop.Cancel();
            }
        }
    }

    private void CopyTo(Span<float> samples, int count)
    {
        long end = _cursor + count;
        while (_current != null || _blocks.Reader.TryRead(out _current))
        {
            long start = Math.Max(_cursor, _current.Start);
            long last = _current.Start + _current.Count;
            int length = (int)(Math.Min(end, last) - start);
            if (length > 0)
            {
                _current.Samples.AsSpan((int)(start - _current.Start) * Channels, length * Channels)
                    .CopyTo(samples[((int)(start - _cursor) * Channels)..]);
                Interlocked.Add(ref _submitted, length);
            }
            if (last > end)
            {
                break;
            }

            _current = null;
        }
        _cursor = end;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                if (_node != null)
                {
                    _node.OutgoingGain = 0;
                }
            }
            catch (Exception error)
            {
                Debug.WriteLine($"停止视频音频失败：{error.Message}");
            }
        }
        _stop.Cancel();
    }
}
