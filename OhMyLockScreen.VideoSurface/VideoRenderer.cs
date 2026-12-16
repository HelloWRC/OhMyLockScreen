using System.Runtime.InteropServices;
using FFmpeg.AutoGen.Abstractions;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using Windows.UI.Xaml.Media;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using Vector4 = System.Numerics.Vector4;

namespace OhMyLockScreen.VideoSurface;

internal sealed class VideoRenderer : IDisposable
{
    private readonly Device _device;
    private readonly DeviceContext _context;
    private readonly VertexShader _vertex;
    private readonly PixelShader _pixel;
    private readonly SamplerState _sampler;
    private readonly Buffer _constants;
    private readonly Texture2D?[] _textures = new Texture2D?[4];
    private readonly ShaderResourceView?[] _views = new ShaderResourceView?[4];
    private RenderTargetView? _target;
    private bool _disposed;
    internal SwapChain1 Chain { get; }
    internal nint DecoderDevice { get; }
    internal bool IsSoftwareRenderer { get; }

    private struct Parameters
    {
        public Vector4 Viewport;
        public Vector4 Format;
        public Vector4 Range;
        public Vector4 Coefficients;
    }

    internal VideoRenderer(bool software = false)
    {
        try
        {
            bool usedWarp = false;
            try
            {
                _device = new Device(DriverType.Hardware, DeviceCreationFlags.BgraSupport |
                    (software ? DeviceCreationFlags.None : DeviceCreationFlags.VideoSupport));
            }
            catch (SharpDXException)
            {
                usedWarp = software;
                _device = new Device(software ? DriverType.Warp : DriverType.Hardware, DeviceCreationFlags.BgraSupport);
                software = true;
            }
            _context = _device.ImmediateContext;
            if (!software)
            {
                using var protection = _context.QueryInterface<Multithread>();
                protection.SetMultithreadProtected(true);
                DecoderDevice = _device.NativePointer;
            }
            using var factory = new Factory2();
            using var dxgi = _device.QueryInterface<SharpDX.DXGI.Device1>();
            IsSoftwareRenderer = usedWarp || IsSoftwareAdapter(dxgi);
            dxgi.MaximumFrameLatency = 1;
            var description = new SwapChainDescription1
            {
                Width = 1,
                Height = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = Usage.RenderTargetOutput,
                BufferCount = 2,
                SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = AlphaMode.Premultiplied
            };
            Chain = new SwapChain1(factory, _device, ref description);
            _vertex = new VertexShader(_device, Shader("Video.vs"));
            _pixel = new PixelShader(_device, Shader("Video.ps"));
            _constants = new Buffer(_device, 64, ResourceUsage.Default, BindFlags.ConstantBuffer,
                CpuAccessFlags.None, ResourceOptionFlags.None, 0);
            var sampler = SamplerStateDescription.Default();
            sampler.Filter = Filter.MinMagMipLinear;
            sampler.AddressU = sampler.AddressV = sampler.AddressW = TextureAddressMode.Clamp;
            _sampler = new SamplerState(_device, sampler);
            _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            _context.VertexShader.Set(_vertex);
            _context.PixelShader.Set(_pixel);
            _context.PixelShader.SetSampler(0, _sampler);
            _context.PixelShader.SetConstantBuffer(0, _constants);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static bool IsSoftwareAdapter(SharpDX.DXGI.Device1 dxgi)
    {
        try
        {
            using var adapter = dxgi.Adapter;
            using var adapter1 = adapter.QueryInterface<Adapter1>();
            var desc = adapter1.Description1;
            return (desc.Flags & (AdapterFlags.Software | AdapterFlags.Remote)) != 0
                || (desc.VendorId == 0x1414 && desc.DeviceId == 0x008C);
        }
        catch (SharpDXException)
        {
            return false;
        }
    }

    private static byte[] Shader(string name)
    {
        using var stream = typeof(VideoRenderer).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"缺少着色器 {name}");
        byte[] code = new byte[stream.Length];
        stream.ReadExactly(code);
        return code;
    }

    internal static (int Width, int Height) Size(double width, double height, double dpi)
    {
        double scale = Math.Min(dpi, 4096 / Math.Max(width, height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    internal void Resize(double width, double height, double dpi)
    {
        var size = Size(width, height, dpi);
        if (_target == null || Chain.Description1.Width != size.Width || Chain.Description1.Height != size.Height)
        {
            _context.OutputMerger.ResetTargets();
            _target?.Dispose();
            _target = null;
            Chain.ResizeBuffers(2, size.Width, size.Height, Format.Unknown, SwapChainFlags.None);
            using var buffer = Chain.GetBackBuffer<Texture2D>(0);
            _target = new RenderTargetView(_device, buffer);
            _context.Rasterizer.SetViewport(0, 0, size.Width, size.Height);
        }
        using var chain = Chain.QueryInterface<SwapChain2>();
        chain.MatrixTransform = new RawMatrix3x2 { M11 = (float)(width / size.Width), M22 = (float)(height / size.Height) };
    }

    private Texture2D Texture(int slot, int width, int height, Format format)
    {
        var texture = _textures[slot];
        if (texture != null && texture.Description.Width == width && texture.Description.Height == height &&
            texture.Description.Format == format)
        {
            return texture;
        }

        _views[slot]?.Dispose();
        _views[slot] = null;
        texture?.Dispose();
        texture = _textures[slot] = new Texture2D(_device, new Texture2DDescription
        {
            Width = width,
            Height = height,
            ArraySize = 1,
            MipLevels = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            BindFlags = BindFlags.ShaderResource
        });
        if (format is Format.NV12 or Format.P010)
        {
            var luma = format == Format.NV12 ? Format.R8_UNorm : Format.R16_UNorm;
            if (slot == 0)
            {
                _views[1]?.Dispose();
                _textures[1]?.Dispose();
                _textures[1] = null;
                _views[0] = Plane(texture, luma);
                _views[1] = Plane(texture, format == Format.NV12 ? Format.R8G8_UNorm : Format.R16G16_UNorm);
            }
            else
            {
                _views[slot] = Plane(texture, luma);
            }
        }
        else
        {
            _views[slot] = new ShaderResourceView(_device, texture);
        }
        return texture;
    }

    private ShaderResourceView Plane(Texture2D texture, Format format) =>
        new(_device, texture, new ShaderResourceViewDescription
        {
            Dimension = ShaderResourceViewDimension.Texture2D,
            Format = format,
            Texture2D = new ShaderResourceViewDescription.Texture2DResource { MipLevels = 1 }
        });

    private unsafe void Upload(int slot, AVFrame* source, int plane, int width, int height, Format format)
    {
        var texture = Texture(slot, width, height, format);
        _context.UpdateSubresource(new DataBox((nint)source->data[(uint)plane], source->linesize[(uint)plane], 0), texture);
    }

    internal unsafe void Draw(VideoFrame frame, Stretch stretch)
    {
        var source = frame.Pixels;
        int width = source->width;
        int height = source->height;
        int planes;
        float u = 1, v = 1;
        float maskU = 1, maskV = 1;
        float alphaScale = 0;
        Vector4 range = default;
        if (frame.Hardware)
        {
            var pointer = (nint)source->data[0];
            Marshal.AddRef(pointer);
            using var decoded = new Texture2D(pointer);
            var desc = decoded.Description;
            if (desc.Format is not (Format.NV12 or Format.P010))
            {
                throw new NotSupportedException($"不支持的硬解纹理 {desc.Format}");
            }

            var texture = Texture(0, desc.Width, desc.Height, desc.Format);
            _context.CopySubresourceRegion(decoded, (int)(nint)source->data[1], null, texture, 0);
            u = (float)width / desc.Width;
            v = (float)height / desc.Height;
            planes = 2;
            bool full = source->color_range == AVColorRange.AVCOL_RANGE_JPEG;
            float maximum = desc.Format == Format.P010 ? 65535f / 256 : 255;
            range = new Vector4(full ? 0 : 16 / maximum, full ? 1 : maximum / 219, 128 / maximum,
                full ? 1 : maximum / 224);
        }
        else if ((AVPixelFormat)source->format is AVPixelFormat.AV_PIX_FMT_BGRA or AVPixelFormat.AV_PIX_FMT_RGBA)
        {
            var format = (AVPixelFormat)source->format == AVPixelFormat.AV_PIX_FMT_BGRA
                ? Format.B8G8R8A8_UNorm
                : Format.R8G8B8A8_UNorm;
            Upload(0, source, 0, width, height, format);
            planes = 1;
        }
        else if (VideoFrame.TryGetPlanarLayout((AVPixelFormat)source->format, out var planar))
        {
            var planeFormat = planar.Bits > 8 ? Format.R16_UNorm : Format.R8_UNorm;
            int chromaWidth = (width + (1 << planar.ChromaShiftX) - 1) >> planar.ChromaShiftX;
            int chromaHeight = (height + (1 << planar.ChromaShiftY) - 1) >> planar.ChromaShiftY;
            Upload(0, source, 0, width, height, planeFormat);
            Upload(1, source, 1, chromaWidth, chromaHeight, planeFormat);
            Upload(2, source, 2, chromaWidth, chromaHeight, planeFormat);
            planes = 3;

            bool full = planar.FullRange || source->color_range == AVColorRange.AVCOL_RANGE_JPEG;
            float storageMax = planar.Bits > 8 ? 65535f : 255f;
            float shift = 1 << (planar.Bits - 8);
            float maxVal = (1 << planar.Bits) - 1;
            range = new Vector4(
                full ? 0 : 16 * shift / storageMax,
                full ? storageMax / maxVal : storageMax / (219 * shift),
                128 * shift / storageMax,
                full ? storageMax / maxVal : storageMax / (224 * shift));

            if (planar.HasAlpha)
            {
                Upload(3, source, 3, width, height, planeFormat);
                alphaScale = storageMax / maxVal;
            }
        }
        else
        {
            throw new NotSupportedException($"不支持的视频像素格式 {(AVPixelFormat)source->format}");
        }
        if (frame.Alpha != null)
        {
            if (frame.HardwareAlpha)
            {
                var pointer = (nint)frame.Alpha->data[0];
                Marshal.AddRef(pointer);
                using var decoded = new Texture2D(pointer);
                var desc = decoded.Description;
                if (desc.Format is not (Format.NV12 or Format.P010))
                {
                    throw new NotSupportedException($"不支持的硬解透明纹理 {desc.Format}");
                }

                var texture = Texture(3, desc.Width, desc.Height, desc.Format);
                _context.CopySubresourceRegion(decoded, (int)(nint)frame.Alpha->data[1], null, texture, 0);
                maskU = (float)width / desc.Width;
                maskV = (float)height / desc.Height;
                alphaScale = desc.Format == Format.P010 ? 65535f / (1023 << 6) : 1f;
            }
            else
            {
                Upload(3, frame.Alpha, 0, width, height, Format.R8_UNorm);
                alphaScale = 1;
            }
        }

        var output = Chain.Description1;
        double aspect = width * frame.Aspect / height;
        if (frame.Rotation % 2 != 0)
        {
            aspect = 1 / aspect;
        }

        float ratio = (float)(output.Width / (output.Height * aspect));
        float scale = stretch == Stretch.Uniform ? Math.Min(ratio, 1) : Math.Max(ratio, 1);
        var crop = stretch switch
        {
            Stretch.Fill => System.Numerics.Vector2.One,
            Stretch.None => new System.Numerics.Vector2((float)output.Width / width, (float)output.Height / height),
            _ => new System.Numerics.Vector2(ratio / scale, 1 / scale)
        };
        var parameters = new Parameters
        {
            Viewport = new Vector4(crop, u, v),
            Format = new Vector4(planes, frame.Rotation, alphaScale,
                NativeMedia.AlphaMode(source) == AVAlphaMode.AVALPHA_MODE_PREMULTIPLIED ? 1 : 0),
            Range = range,
            Coefficients = source->colorspace switch
            {
                AVColorSpace.AVCOL_SPC_BT2020_NCL => new Vector4(.2627f, .0593f, maskU, maskV),
                AVColorSpace.AVCOL_SPC_BT709 => new Vector4(.2126f, .0722f, maskU, maskV),
                AVColorSpace.AVCOL_SPC_UNSPECIFIED when height >= 720 => new Vector4(.2126f, .0722f, maskU, maskV),
                _ => new Vector4(.299f, .114f, maskU, maskV)
            }
        };
        _context.UpdateSubresource(ref parameters, _constants);
        _context.PixelShader.SetShaderResources(0, _views);
        // FlipSequential 的 Present 会解绑后缓冲区，每帧绘制前都要重新绑定。
        _context.OutputMerger.SetRenderTargets(_target);
        _context.Draw(3, 0);
        Chain.Present(0, PresentFlags.None);
    }

    internal void Trim()
    {
        using var device = _device.QueryInterface<SharpDX.DXGI.Device3>();
        device.Trim();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _context?.ClearState();
        _target?.Dispose();
        foreach (var view in _views)
        {
            view?.Dispose();
        }

        foreach (var texture in _textures)
        {
            texture?.Dispose();
        }

        _sampler?.Dispose();
        _constants?.Dispose();
        _pixel?.Dispose();
        _vertex?.Dispose();
        Chain?.Dispose();
        _context?.Flush();
        _context?.Dispose();
        _device?.Dispose();
    }
}
