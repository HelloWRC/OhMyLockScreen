using System.Runtime.InteropServices.WindowsRuntime;
using FFmpeg.AutoGen.Abstractions;
using Windows.Graphics.Imaging;
using static FFmpeg.AutoGen.Abstractions.ffmpeg;
using static FFmpeg.AutoGen.Abstractions.AVPixelFormat;

namespace OhMyLockScreen.VideoSurface;

internal sealed unsafe class VideoFrame : IDisposable
{
    private AVFrame* _pixels;
    private AVFrame* _alpha;
    internal AVFrame* Pixels => _pixels;
    internal AVFrame* Alpha => _alpha;
    internal bool Hardware => _pixels->format == (int)AV_PIX_FMT_D3D11;
    internal bool HardwareAlpha => _alpha != null && _alpha->format == (int)AV_PIX_FMT_D3D11;
    internal long Time { get; }
    internal long CycleStart { get; }
    internal int Rotation { get; }
    internal double Aspect { get; }

    internal VideoFrame(MediaDecoder decoder, long cycleStart)
        : this(decoder.Frame, decoder.Mask, cycleStart + Math.Max(0, decoder.Timestamp),
            cycleStart, decoder.Rotation, decoder.Aspect)
    {
    }

    private VideoFrame(AVFrame* frame, AVFrame* mask, long time, long cycleStart, int rotation, double aspect)
    {
        Time = time;
        CycleStart = cycleStart;
        Rotation = rotation;
        Aspect = aspect;
        _pixels = av_frame_clone(frame);
        _alpha = mask == null ? null : av_frame_clone(mask);
        if (_pixels == null || (mask != null && _alpha == null))
        {
            Dispose();
            throw new OutOfMemoryException();
        }
    }

    internal VideoFrame Retain() => new(_pixels, _alpha, Time, CycleStart, Rotation, Aspect);

    internal readonly record struct PlanarLayout(int ChromaShiftX, int ChromaShiftY, int Bits, bool HasAlpha, bool FullRange)
    {
        internal int PlaneCount => HasAlpha ? 4 : 3;
    }

    internal static bool TryGetPlanarLayout(AVPixelFormat format, out PlanarLayout layout)
    {
        layout = format switch
        {
            AV_PIX_FMT_YUV420P => new(1, 1, 8, false, false),
            AV_PIX_FMT_YUVJ420P => new(1, 1, 8, false, true),
            AV_PIX_FMT_YUV422P => new(1, 0, 8, false, false),
            AV_PIX_FMT_YUVJ422P => new(1, 0, 8, false, true),
            AV_PIX_FMT_YUV444P => new(0, 0, 8, false, false),
            AV_PIX_FMT_YUVJ444P => new(0, 0, 8, false, true),
            AV_PIX_FMT_YUVA420P => new(1, 1, 8, true, false),
            AV_PIX_FMT_YUVA422P => new(1, 0, 8, true, false),
            AV_PIX_FMT_YUVA444P => new(0, 0, 8, true, false),
            AV_PIX_FMT_YUV420P10LE => new(1, 1, 10, false, false),
            AV_PIX_FMT_YUV422P10LE => new(1, 0, 10, false, false),
            AV_PIX_FMT_YUV444P10LE => new(0, 0, 10, false, false),
            AV_PIX_FMT_YUVA420P10LE => new(1, 1, 10, true, false),
            AV_PIX_FMT_YUVA422P10LE => new(1, 0, 10, true, false),
            AV_PIX_FMT_YUVA444P10LE => new(0, 0, 10, true, false),
            AV_PIX_FMT_YUV420P12LE => new(1, 1, 12, false, false),
            AV_PIX_FMT_YUV422P12LE => new(1, 0, 12, false, false),
            AV_PIX_FMT_YUV444P12LE => new(0, 0, 12, false, false),
            AV_PIX_FMT_YUVA422P12LE => new(1, 0, 12, true, false),
            AV_PIX_FMT_YUVA444P12LE => new(0, 0, 12, true, false),
            AV_PIX_FMT_YUV420P16LE => new(1, 1, 16, false, false),
            AV_PIX_FMT_YUV422P16LE => new(1, 0, 16, false, false),
            AV_PIX_FMT_YUV444P16LE => new(0, 0, 16, false, false),
            AV_PIX_FMT_YUVA420P16LE => new(1, 1, 16, true, false),
            AV_PIX_FMT_YUVA422P16LE => new(1, 0, 16, true, false),
            AV_PIX_FMT_YUVA444P16LE => new(0, 0, 16, true, false),
            _ => default
        };
        return layout.Bits != 0;
    }

    private static bool CanUploadDirectly(AVFrame* frame)
    {
        var format = (AVPixelFormat)frame->format;
        if (format is AV_PIX_FMT_BGRA or AV_PIX_FMT_RGBA)
        {
            return frame->linesize[0] > 0;
        }

        if (!TryGetPlanarLayout(format, out var layout))
        {
            return false;
        }

        for (uint i = 0; i < (uint)layout.PlaneCount; i++)
        {
            if (frame->linesize[i] <= 0)
            {
                return false;
            }
        }

        return true;
    }

    internal void PrepareForUpload(PixelConverter converter)
    {
        if (Hardware || CanUploadDirectly(_pixels))
        {
            return;
        }

        var bgra = converter.Convert(_pixels, _pixels->width);
        fixed (AVFrame** pixels = &_pixels)
        {
            av_frame_free(pixels);
        }

        _pixels = bgra;
    }

    internal SoftwareBitmap Capture()
    {
        var source = _pixels;
        var alphaSource = _alpha;
        AVFrame* transfer = null;
        AVFrame* alphaTransfer = null;
        AVFrame* bgra = null;
        try
        {
            if (Hardware)
            {
                transfer = av_frame_alloc();
                if (transfer == null)
                {
                    throw new OutOfMemoryException();
                }

                NativeMedia.Check(av_hwframe_transfer_data(transfer, source, 0));
                NativeMedia.Check(av_frame_copy_props(transfer, source));
                source = transfer;
            }
            if (HardwareAlpha)
            {
                alphaTransfer = av_frame_alloc();
                if (alphaTransfer == null)
                {
                    throw new OutOfMemoryException();
                }

                NativeMedia.Check(av_hwframe_transfer_data(alphaTransfer, alphaSource, 0));
                NativeMedia.Check(av_frame_copy_props(alphaTransfer, alphaSource));
                alphaSource = alphaTransfer;
            }
            int width = Math.Clamp(checked((int)Math.Round(source->width * Aspect)), 1, 16384);
            int height = source->height;
            using var converter = new PixelConverter();
            bgra = converter.Convert(source, width);
            bool premultiplied = NativeMedia.AlphaMode(source) == AVAlphaMode.AVALPHA_MODE_PREMULTIPLIED;
            bool alpha16 = alphaSource != null && (AVPixelFormat)alphaSource->format == AV_PIX_FMT_P010LE;
            int outputWidth = Rotation % 2 == 0 ? width : height;
            int outputHeight = Rotation % 2 == 0 ? height : width;
            byte[] bytes = GC.AllocateUninitializedArray<byte>(checked(width * height * 4));
            fixed (byte* destination = bytes)
            {
                for (int y = 0; y < height; y++)
                {
                    var row = bgra->data[0] + y * bgra->linesize[0];
                    for (int x = 0; x < width; x++)
                    {
                        int index = Rotation switch
                        {
                            1 => x * height + height - y - 1,
                            2 => (height - y - 1) * width + width - x - 1,
                            3 => (width - x - 1) * height + y,
                            _ => y * width + x
                        };
                        byte* pixel = destination + index * 4;
                        *(uint*)pixel = *(uint*)(row + x * 4);
                        if (alphaSource != null)
                        {
                            int ax = x * alphaSource->width / width;
                            int ay = y * alphaSource->height / height;
                            byte* alphaRow = alphaSource->data[0] + ay * alphaSource->linesize[0];
                            pixel[3] = alpha16
                                ? (byte)((*(ushort*)(alphaRow + ax * 2) * 255 + 32736) / 65472)
                                : alphaRow[ax];
                        }

                        if (pixel[3] < 255 && !premultiplied)
                        {
                            for (int i = 0; i < 3; i++)
                            {
                                pixel[i] = (byte)((pixel[i] * pixel[3] + 127) / 255);
                            }
                        }
                    }
                }
            }
            return SoftwareBitmap.CreateCopyFromBuffer(bytes.AsBuffer(), BitmapPixelFormat.Bgra8,
                outputWidth, outputHeight, BitmapAlphaMode.Premultiplied);
        }
        finally
        {
            av_frame_free(&transfer);
            av_frame_free(&alphaTransfer);
            av_frame_free(&bgra);
        }
    }

    public void Dispose()
    {
        fixed (AVFrame** pixels = &_pixels, alpha = &_alpha)
        {
            av_frame_free(pixels);
            av_frame_free(alpha);
        }
    }
}

internal sealed unsafe class PixelConverter : IDisposable
{
    private SwsContext* _context;

    internal AVFrame* Convert(AVFrame* source, int width)
    {
        _context = sws_getCachedContext(_context, source->width, source->height, (AVPixelFormat)source->format,
            width, source->height, AV_PIX_FMT_BGRA, (int)SwsFlags.SWS_BILINEAR, null, null, null);
        if (_context == null)
        {
            throw new NotSupportedException("无法转换视频像素格式。");
        }

        int space = source->colorspace switch
        {
            AVColorSpace.AVCOL_SPC_BT709 => SWS_CS_ITU709,
            AVColorSpace.AVCOL_SPC_BT2020_NCL => SWS_CS_BT2020,
            AVColorSpace.AVCOL_SPC_UNSPECIFIED when source->height >= 720 => SWS_CS_ITU709,
            _ => SWS_CS_ITU601
        };
        var coefficients = (int4*)sws_getCoefficients(space);
        int full = source->color_range == AVColorRange.AVCOL_RANGE_JPEG ? 1 : 0;
        sws_setColorspaceDetails(_context, in *coefficients, full, in *coefficients, 1, 0, 65536, 65536);
        var output = av_frame_alloc();
        if (output == null)
        {
            throw new OutOfMemoryException();
        }

        try
        {
            output->format = (int)AV_PIX_FMT_BGRA;
            output->width = width;
            output->height = source->height;
            NativeMedia.Check(av_frame_get_buffer(output, 32));
            NativeMedia.Check(av_frame_copy_props(output, source));
            NativeMedia.Check(sws_scale(_context, source->data.ToArray(), source->linesize.ToArray(), 0,
                source->height, output->data.ToArray(), output->linesize.ToArray()));
            return output;
        }
        catch
        {
            av_frame_free(&output);
            throw;
        }
    }

    public void Dispose() => sws_freeContext(_context);
}
