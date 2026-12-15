using System.Buffers.Binary;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen.Abstractions;
using SharpDX;
using static FFmpeg.AutoGen.Abstractions.ffmpeg;
using static FFmpeg.AutoGen.Abstractions.AVPixelFormat;

namespace OhMyLockScreen.VideoSurface;

internal sealed class HardwareDecodeUnavailableException(string message, Exception? inner = null)
    : Exception(message, inner);

internal sealed unsafe class MediaDecoder : IDisposable
{
    private static readonly AVCodecContext_get_format ChooseHardwareFormat = SelectFormat;
    private readonly MediaInput _input;
    private AVCodecContext* _codec;
    private AVCodecContext* _alpha;
    private AVPacket* _packet;
    private AVPacket* _alphaPacket;
    private AVFrame* _frame;
    private AVFrame* _mask;
    private int* _hardwareFallback;
    private nint _activeDevice;
    private bool _draining;
    private bool _hasDecodedFrame;
    private long _lastSeek;
    private long _nextTime;
    private readonly long _interval;

    internal long Duration => _input.Duration;
    internal bool HasAudio => _input.HasAudio;
    internal int Rotation { get; }
    internal double Aspect { get; }
    internal AVFrame* Frame => _frame;
    internal AVFrame* Mask => _mask;
    internal long Timestamp { get; private set; }
    internal long End => _nextTime;
    internal int ThreadCount => _codec != null ? _codec->thread_count : 0;
    internal bool IsHardwareActive => _activeDevice != 0;

    internal MediaDecoder(string path, nint device = 0, bool audio = false)
    {
        _input = new MediaInput(path, audio ? AVMediaType.AVMEDIA_TYPE_AUDIO : AVMediaType.AVMEDIA_TYPE_VIDEO);
        try
        {
            var stream = _input.Stream;
            var parameters = stream->codecpar;
            var rate = stream->avg_frame_rate;
            _interval = rate.num > 0 && rate.den > 0
                ? Math.Max(1, TimeSpan.TicksPerSecond * (long)rate.den / rate.num)
                : TimeSpan.TicksPerSecond / 30;
            var sar = stream->sample_aspect_ratio.num > 0 ? stream->sample_aspect_ratio : parameters->sample_aspect_ratio;
            Aspect = sar.num > 0 && sar.den > 0 ? (double)sar.num / sar.den : 1;
            var matrix = av_packet_side_data_get(parameters->coded_side_data, parameters->nb_coded_side_data,
                AVPacketSideDataType.AV_PKT_DATA_DISPLAYMATRIX);
            // AVPacketSideData.size is a native size_t, including its alignment on x86.
            if (matrix != null && ((nuint*)matrix)[1] >= 36)
            {
                var angle = -av_display_rotation_get(in *(int9*)matrix->data);
                Rotation = ((int)Math.Round(angle / 90) % 4 + 4) % 4;
            }

            _frame = av_frame_alloc();
            _packet = av_packet_alloc();
            _hardwareFallback = (int*)NativeMemory.AllocZeroed(sizeof(int));
            if (_frame == null || _packet == null)
            {
                throw new OutOfMemoryException();
            }

            bool withAlpha = false;
            if (!audio && parameters->codec_id is AVCodecID.AV_CODEC_ID_VP8 or AVCodecID.AV_CODEC_ID_VP9)
            {
                var alpha = av_dict_get(stream->metadata, "alpha_mode", null, 0);
                withAlpha = alpha != null && *alpha->value == '1';
            }

            OpenDecoders(audio ? 0 : device, withAlpha);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void OpenDecoders(nint device, bool withAlpha)
    {
        var decoder = avcodec_find_decoder(_input.Stream->codecpar->codec_id);
        if (device != 0 && decoder != null && SupportsHardware(decoder))
        {
            try
            {
                _activeDevice = device;
                Volatile.Write(ref *_hardwareFallback, 0);
                if (withAlpha)
                {
                    OpenAlpha(device);
                }

                _codec = OpenCodec(device);
                return;
            }
            catch (HardwareDecodeUnavailableException)
            {
                FreeCodecs();
            }
        }

        _activeDevice = 0;
        Volatile.Write(ref *_hardwareFallback, 0);
        if (withAlpha)
        {
            OpenAlpha(0);
        }

        _codec = OpenCodec(0);
    }

    private AVCodecContext* OpenCodec(nint device)
    {
        var parameters = _input.Stream->codecpar;
        var decoder = avcodec_find_decoder(parameters->codec_id);
        if (decoder == null)
        {
            throw new NotSupportedException($"缺少解码器 {parameters->codec_id}");
        }

        var context = avcodec_alloc_context3(decoder);
        if (context == null)
        {
            throw new OutOfMemoryException();
        }

        bool hardwareConfigured = false;
        try
        {
            NativeMedia.Check(avcodec_parameters_to_context(context, parameters));
            context->pkt_timebase = _input.Stream->time_base;
            context->thread_count = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);
            if (device != 0 && SupportsHardware(decoder))
            {
                var reference = av_hwdevice_ctx_alloc(AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA);
                if (reference == null)
                {
                    throw new HardwareDecodeUnavailableException("D3D11VA 不可用。");
                }

                context->hw_device_ctx = reference;
                var hardware = (AVD3D11VADeviceContext*)((AVHWDeviceContext*)reference->data)->hwctx;
                Marshal.AddRef(device);
                hardware->device = (ID3D11Device*)device;
                hardwareConfigured = true;
                NativeMedia.Check(av_hwdevice_ctx_init(reference));
                context->opaque = _hardwareFallback;
                context->get_format = ChooseHardwareFormat;
                context->thread_count = 1;
                context->extra_hw_frames = 6;
            }
            NativeMedia.Check(avcodec_open2(context, decoder, null));
            return context;
        }
        catch (Exception error)
        {
            avcodec_free_context(&context);
            if (hardwareConfigured && error is not HardwareDecodeUnavailableException and not OutOfMemoryException)
            {
                ThrowIfDeviceRemoved(device);
                throw new HardwareDecodeUnavailableException("D3D11VA 解码器初始化失败。", error);
            }

            throw;
        }
    }

    private static void ThrowIfDeviceRemoved(nint device)
    {
        if (device == 0)
        {
            return;
        }

        Marshal.AddRef(device);
        using var d3d = new SharpDX.Direct3D11.Device(device);
        var reason = d3d.DeviceRemovedReason;
        if (reason.Failure)
        {
            throw new SharpDXException(reason);
        }
    }

    private static bool SupportsHardware(AVCodec* codec)
    {
        for (int i = 0; ; i++)
        {
            var config = avcodec_get_hw_config(codec, i);
            if (config == null)
            {
                return false;
            }

            if (config->pix_fmt == AV_PIX_FMT_D3D11)
            {
                return true;
            }
        }
    }

    private static AVPixelFormat SelectFormat(AVCodecContext* context, AVPixelFormat* formats)
    {
        for (var format = formats; *format != AV_PIX_FMT_NONE; format++)
        {
            if (*format == AV_PIX_FMT_D3D11)
            {
                return *format;
            }
        }

        // 不在 thread_count=1 的硬解上下文里静默软解，交由上层重建为多线程软解。
        if (context->opaque != null)
        {
            Volatile.Write(ref *(int*)context->opaque, 1);
        }

        return AV_PIX_FMT_NONE;
    }

    private void OpenAlpha(nint device)
    {
        _alpha = OpenCodec(device);
        if (_alphaPacket == null)
        {
            _alphaPacket = av_packet_alloc();
        }
        if (_mask == null)
        {
            _mask = av_frame_alloc();
        }
        if (_alphaPacket == null || _mask == null)
        {
            throw new OutOfMemoryException();
        }
    }

    private void SendAlpha()
    {
        // Matroska BlockAddID 1 carries an independently compressed VP8/VP9 luma plane.
        ulong size = 0;
        var data = av_packet_get_side_data(_packet, AVPacketSideDataType.AV_PKT_DATA_MATROSKA_BLOCKADDITIONAL, &size);
        if (data == null || size <= 8 || BinaryPrimitives.ReadUInt64BigEndian(new ReadOnlySpan<byte>(data, 8)) != 1)
        {
            if (_alpha != null)
            {
                throw new InvalidDataException("WebM 透明通道数据缺失。");
            }

            return;
        }
        if (_alpha == null)
        {
            OpenAlpha(_activeDevice);
        }
        av_packet_unref(_alphaPacket);
        NativeMedia.Check(av_new_packet(_alphaPacket, checked((int)size - 8)));
        Buffer.MemoryCopy(data + 8, _alphaPacket->data, size - 8, size - 8);
        _alphaPacket->pts = _packet->pts;
        _alphaPacket->dts = _packet->dts;
        _alphaPacket->duration = _packet->duration;
        _alphaPacket->flags = _packet->flags;
        CheckDecode(avcodec_send_packet(_alpha, _alphaPacket));
    }

    private void CheckDecode(int result)
    {
        if (result >= 0)
        {
            if (_activeDevice != 0 && Volatile.Read(ref *_hardwareFallback) != 0)
            {
                throw new HardwareDecodeUnavailableException("当前视频流不支持 D3D11VA 硬解。");
            }

            return;
        }

        ThrowIfDeviceRemoved(_activeDevice);
        if (_activeDevice != 0 && (Volatile.Read(ref *_hardwareFallback) != 0 || !_hasDecodedFrame))
        {
            throw new HardwareDecodeUnavailableException("当前视频流不支持 D3D11VA 硬解。");
        }

        NativeMedia.Check(result);
    }

    private void FallbackToSoftware()
    {
        bool hadAlpha = _alpha != null;
        FreeCodecs();
        _activeDevice = 0;
        Volatile.Write(ref *_hardwareFallback, 0);
        if (hadAlpha)
        {
            OpenAlpha(0);
        }

        _codec = OpenCodec(0);
        Seek(_lastSeek);
    }

    internal bool Read(CancellationToken token)
    {
        while (true)
        {
            try
            {
                return ReadCore(token);
            }
            catch (HardwareDecodeUnavailableException) when (_activeDevice != 0 && !_hasDecodedFrame)
            {
                FallbackToSoftware();
            }
        }
    }

    private bool ReadCore(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int result = avcodec_receive_frame(_codec, _frame);
            if (result == AVERROR_EOF)
            {
                return false;
            }

            if (result != AVERROR(EAGAIN))
            {
                CheckDecode(result);
                break;
            }
            if (_activeDevice != 0 && Volatile.Read(ref *_hardwareFallback) != 0)
            {
                throw new HardwareDecodeUnavailableException("当前视频流不支持 D3D11VA 硬解。");
            }
            if (_draining)
            {
                throw new InvalidDataException("解码器无法排空。");
            }

            if (_input.ReadPacket(_packet, token))
            {
                if (_codec->codec_id is AVCodecID.AV_CODEC_ID_VP8 or AVCodecID.AV_CODEC_ID_VP9)
                {
                    SendAlpha();
                }

                CheckDecode(avcodec_send_packet(_codec, _packet));
            }
            else
            {
                _draining = true;
                CheckDecode(avcodec_send_packet(_codec, null));
                if (_alpha != null)
                {
                    CheckDecode(avcodec_send_packet(_alpha, null));
                }
            }
        }

        if (_alpha != null)
        {
            CheckDecode(avcodec_receive_frame(_alpha, _mask));
            bool validFormat = _mask->format is (int)AV_PIX_FMT_D3D11 or (int)AV_PIX_FMT_YUV420P;
            if (_mask->width != _frame->width || _mask->height != _frame->height ||
                _mask->best_effort_timestamp != _frame->best_effort_timestamp || !validFormat)
            {
                throw new InvalidDataException("WebM 透明通道与颜色帧不匹配。");
            }
        }
        _hasDecodedFrame = true;
        var timestamp = _frame->best_effort_timestamp;
        Timestamp = timestamp == AV_NOPTS_VALUE ? _nextTime : _input.ToTicks(timestamp - _input.Start);
        var duration = NativeMedia.Duration(_frame);
        _nextTime = Timestamp + (duration > 0 ? _input.ToTicks(duration) : _interval);
        return true;
    }

    internal void Seek(long position)
    {
        _lastSeek = position;
        _input.Seek(position);
        avcodec_flush_buffers(_codec);
        if (_alpha != null)
        {
            avcodec_flush_buffers(_alpha);
        }

        _draining = false;
        _nextTime = position;
    }

    private void FreeCodecs()
    {
        fixed (AVCodecContext** codec = &_codec, alpha = &_alpha)
        {
            avcodec_free_context(codec);
            avcodec_free_context(alpha);
        }
    }

    public void Dispose()
    {
        fixed (AVPacket** packet = &_packet, alphaPacket = &_alphaPacket)
        {
            av_packet_free(packet);
            av_packet_free(alphaPacket);
        }
        fixed (AVFrame** frame = &_frame, mask = &_mask)
        {
            av_frame_free(frame);
            av_frame_free(mask);
        }
        FreeCodecs();
        if (_hardwareFallback != null)
        {
            NativeMemory.Free(_hardwareFallback);
            _hardwareFallback = null;
        }
        _input.Dispose();
    }
}
