using System.Runtime.InteropServices;
using FFmpeg.AutoGen.Abstractions;
using FFmpeg.AutoGen.Bindings.DynamicallyLoaded;
using static FFmpeg.AutoGen.Abstractions.ffmpeg;

namespace OhMyLockScreen.VideoSurface;

internal static unsafe class NativeMedia
{
    private static readonly Lazy<bool> Ready = new(() =>
    {
        DynamicallyLoadedBindings.LibrariesPath = AppContext.BaseDirectory;
        DynamicallyLoadedBindings.Initialize();
        if (avformat_version() >> 16 != 62 || avcodec_version() >> 16 != 62 ||
            avutil_version() >> 16 != 60 || swscale_version() >> 16 != 9 || swresample_version() >> 16 != 6)
        {
            throw new BadImageFormatException("FFmpeg ABI 与播放库不匹配。");
        }

        return true;
    });

    internal static void Initialize() => _ = Ready.Value;

    internal static int Check(int result)
    {
        if (result >= 0)
        {
            return result;
        }

        byte* message = stackalloc byte[256];
        av_strerror(result, message, 256);
        throw new InvalidDataException($"FFmpeg ({result}): {Marshal.PtrToStringUTF8((nint)message)}");
    }

    // AutoGen models the four size_t crop fields as ulong, including on Win32.
    internal static AVChannelLayout* Layout(AVFrame* frame) =>
        (AVChannelLayout*)((byte*)&frame->ch_layout - (8 - sizeof(nint)) * 4);

    internal static long Duration(AVFrame* frame) => *(long*)(Layout(frame) + 1);
    internal static AVAlphaMode AlphaMode(AVFrame* frame) => *(AVAlphaMode*)((long*)(Layout(frame) + 1) + 1);

    internal static readonly AVRational Ticks = new() { num = 1, den = (int)TimeSpan.TicksPerSecond };
}

internal sealed unsafe class MediaInput : IDisposable
{
    private const int BufferSize = 65536;
    private readonly FileStream _file;
    private readonly avio_alloc_context_read_packet _read;
    private readonly avio_alloc_context_seek _seek;
    private static readonly AVFormatContext_io_open DenyNestedInput = (_, _, _, _, _) => -13;
    private AVIOContext* _io;
    private AVFormatContext* _format;
    internal AVStream* Stream { get; }
    internal long Start { get; }
    internal long Duration { get; }
    internal bool HasAudio { get; }

    internal MediaInput(string path, AVMediaType type)
    {
        NativeMedia.Initialize();
        _file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        _read = Read;
        _seek = SeekFile;
        try
        {
            var buffer = (byte*)av_malloc(BufferSize);
            if (buffer == null)
            {
                throw new OutOfMemoryException();
            }

            _io = avio_alloc_context(buffer, BufferSize, 0, null, _read, null, _seek);
            if (_io == null)
            {
                av_free(buffer);
                throw new OutOfMemoryException();
            }

            var format = avformat_alloc_context();
            if (format == null)
            {
                throw new OutOfMemoryException();
            }

            format->pb = _io;
            format->flags |= AVFMT_FLAG_CUSTOM_IO;
            format->io_open = DenyNestedInput;
            int result = avformat_open_input(&format, null, null, null);
            _format = format;
            NativeMedia.Check(result);
            NativeMedia.Check(avformat_find_stream_info(format, null));
            int index = NativeMedia.Check(av_find_best_stream(format, type, -1, -1, null, 0));
            Stream = format->streams[index];
            HasAudio = av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0) >= 0;
            var videoIndex = av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            var video = videoIndex >= 0 ? format->streams[videoIndex] : Stream;
            Start = video->start_time == AV_NOPTS_VALUE ? 0 :
                av_rescale_q(video->start_time, video->time_base, Stream->time_base);
            Duration = Stream->duration > 0 ? ToTicks(Stream->duration) :
                format->duration > 0 ? format->duration * 10 : 0;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private int Read(void* opaque, byte* buffer, int size)
    {
        try
        {
            int count = _file.Read(new Span<byte>(buffer, size));
            return count == 0 ? AVERROR_EOF : count;
        }
        catch (Exception)
        {
            return -5;
        }
    }

    private long SeekFile(void* opaque, long offset, int whence)
    {
        try
        {
            return (whence & AVSEEK_SIZE) != 0 ? _file.Length :
                _file.Seek(offset, (SeekOrigin)(whence & ~AVSEEK_FORCE));
        }
        catch (Exception)
        {
            return -5;
        }
    }

    internal long ToTicks(long timestamp) => av_rescale_q(timestamp, Stream->time_base, NativeMedia.Ticks);

    internal void Seek(long ticks)
    {
        if (ticks == 0 && Marshal.PtrToStringUTF8((nint)_format->iformat->name) is "mpeg" or "mpegts")
        {
            NativeMedia.Check(av_seek_frame(_format, -1, 0, AVSEEK_FLAG_BYTE));
            return;
        }
        long timestamp = Start + av_rescale_q(ticks, NativeMedia.Ticks, Stream->time_base);
        NativeMedia.Check(av_seek_frame(_format, Stream->index, timestamp, AVSEEK_FLAG_BACKWARD));
    }

    internal bool ReadPacket(AVPacket* packet, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            av_packet_unref(packet);
            int result = av_read_frame(_format, packet);
            if (result == AVERROR_EOF)
            {
                return false;
            }

            NativeMedia.Check(result);
            if (packet->stream_index == Stream->index)
            {
                return true;
            }
        }
    }

    public void Dispose()
    {
        fixed (AVFormatContext** format = &_format)
        {
            avformat_close_input(format);
        }

        if (_io != null)
        {
            av_free(_io->buffer);
            fixed (AVIOContext** io = &_io)
            {
                avio_context_free(io);
            }
        }
        _file.Dispose();
        GC.KeepAlive(_read);
        GC.KeepAlive(_seek);
    }
}
