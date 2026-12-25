using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Svg;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.Media;
using Windows.Foundation;
using Windows.Graphics.Display;
using Windows.Storage.Streams;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Shared.Controls.MediaControls;

/// <summary>封面按控件大小居中裁剪，原始 SVG 遮罩控制边缘的主题色模糊。</summary>
public sealed class CoverImageControl : MediaPartControl
{
    private const float MaxEffectTargetDimension = 1024f;
    private const float DefaultBlurAmount = 8f;

    public static readonly DependencyProperty ShowSideDimProperty = DependencyProperty.Register(
        nameof(ShowSideDim), typeof(bool), typeof(CoverImageControl),
        new PropertyMetadata(true, (sender, _) => ((CoverImageControl)sender)._canvas?.Invalidate()));

    public static readonly DependencyProperty IsPlaceholderProperty = DependencyProperty.Register(
        nameof(IsPlaceholder), typeof(bool), typeof(CoverImageControl),
        new PropertyMetadata(false, (sender, _) => ((CoverImageControl)sender).UpdateState()));

    private CanvasControl? _canvas;
    private CanvasDevice? _device;
    private DisplayInformation? _displayInformation;
    private XamlRoot? _xamlRoot;
    private double _lastXamlRootScale = double.NaN;
    private CanvasBitmap? _bitmap;
    private CanvasRenderTarget? _edgeMask;
    private CanvasRenderTarget? _sideMask;
    private ReadOnlyMemory<byte> _requestedCover;
    private bool _requestedPlaceholder;
    private bool _hasRequest;
    private double _appliedMaxDip = double.NaN;
    private int _version;
    private int _resourceVersion;

    public bool ShowSideDim
    {
        get => (bool)GetValue(ShowSideDimProperty);
        set => SetValue(ShowSideDimProperty, value);
    }

    public bool IsPlaceholder
    {
        get => (bool)GetValue(IsPlaceholderProperty);
        set => SetValue(IsPlaceholderProperty, value);
    }

    public CoverImageControl()
    {
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachDpiObservation();
        CreateCanvas();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            return;
        }

        DetachDpiObservation();
        ReleaseCanvas();
    }

    private void AttachDpiObservation()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && XamlRoot is { } xamlRoot)
        {
            if (ReferenceEquals(_xamlRoot, xamlRoot))
            {
                return;
            }

            DetachDpiObservation();
            _xamlRoot = xamlRoot;
            _lastXamlRootScale = xamlRoot.RasterizationScale;
            _xamlRoot.Changed += OnXamlRootChanged;
            return;
        }

        if (_displayInformation != null)
        {
            return;
        }

        try
        {
            _displayInformation = DisplayInformation.GetForCurrentView();
            _displayInformation.DpiChanged += OnDpiChanged;
        }
        catch
        {
            _displayInformation = null;
        }
    }

    private void DetachDpiObservation()
    {
        var xamlRoot = _xamlRoot;
        _xamlRoot = null;
        _lastXamlRootScale = double.NaN;
        if (xamlRoot != null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            xamlRoot.Changed -= OnXamlRootChanged;
        }

        var display = _displayInformation;
        _displayInformation = null;
        if (display != null)
        {
            display.DpiChanged -= OnDpiChanged;
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            return;
        }

        var scale = sender.RasterizationScale;
        if (double.Equals(_lastXamlRootScale, scale))
        {
            return;
        }

        _lastXamlRootScale = scale;
        UpdateCanvasBounds(invalidateMeasure: true);
        _canvas?.Invalidate();
    }

    private void OnDpiChanged(DisplayInformation sender, object args)
    {
        UpdateCanvasBounds(invalidateMeasure: true);
        _canvas?.Invalidate();
    }

    private double GetEffectiveDpi()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)
            && XamlRoot is { RasterizationScale: > 0 } xamlRoot
            && double.IsFinite(xamlRoot.RasterizationScale))
        {
            return xamlRoot.RasterizationScale * CoverImageCanvasLayout.StandardDpi;
        }

        var canvasDpi = _canvas?.Dpi ?? 0f;
        var displayDpi = _displayInformation?.LogicalDpi ?? 0f;
        var dpi = Math.Max(
            float.IsFinite(canvasDpi) && canvasDpi > 0 ? canvasDpi : 0f,
            float.IsFinite(displayDpi) && displayDpi > 0 ? displayDpi : 0f);
        return dpi > 0 ? dpi : CoverImageCanvasLayout.StandardDpi;
    }

    private int GetMaxBitmapSizeInPixels() =>
        _device?.MaximumBitmapSizeInPixels ?? CoverImageCanvasLayout.DefaultMaxBitmapSizeInPixels;

    private void UpdateCanvasBounds(bool invalidateMeasure)
    {
        if (_canvas == null)
        {
            return;
        }

        var maxDip = CoverImageCanvasLayout.ComputeMaxDipDimension(GetEffectiveDpi(), GetMaxBitmapSizeInPixels());
        _canvas.MaxWidth = maxDip;
        _canvas.MaxHeight = maxDip;
        if (!double.Equals(_appliedMaxDip, maxDip))
        {
            _appliedMaxDip = maxDip;
            if (invalidateMeasure)
            {
                InvalidateMeasure();
            }
        }
    }

    private void CreateCanvas()
    {
        if (_canvas != null)
        {
            return;
        }

        _canvas = new CanvasControl();
        _canvas.CreateResources += OnCreateResources;
        _canvas.Draw += OnDraw;
        UpdateCanvasBounds(invalidateMeasure: false);
        Content = _canvas;
    }

    private void OnCreateResources(CanvasControl sender, Microsoft.Graphics.Canvas.UI.CanvasCreateResourcesEventArgs args)
    {
        _device = sender.Device;
        UpdateCanvasBounds(invalidateMeasure: true);
        ++_version;
        _bitmap?.Dispose();
        _bitmap = null;
        _hasRequest = false;
        args.TrackAsyncAction(LoadResourcesAsync(sender).AsAsyncAction());
    }

    private async Task LoadResourcesAsync(CanvasControl canvas)
    {
        // Capture the agile device on the UI thread; do not use CanvasControl after await.
        var device = canvas.Device;
        var version = ++_resourceVersion;
        CanvasRenderTarget? edge = null;
        CanvasRenderTarget? side = null;
        try
        {
            edge = await LoadMaskAsync(device, "CoverEdgeMask.svg", 509, 509).ConfigureAwait(false);
            side = await LoadMaskAsync(device, "CoverSideMask.svg", 509, 199).ConfigureAwait(false);
            Task? coverLoading = null;
            await RunOnViewAsync(() =>
            {
                if (version != _resourceVersion || !ReferenceEquals(canvas, _canvas))
                {
                    return;
                }

                _edgeMask?.Dispose();
                _sideMask?.Dispose();
                _edgeMask = edge;
                _sideMask = side;
                edge = side = null;
                coverLoading = LoadCoverAsync();
            }).ConfigureAwait(false);

            if (coverLoading != null)
            {
                await coverLoading.ConfigureAwait(false);
            }
        }
        finally
        {
            edge?.Dispose();
            side?.Dispose();
        }
    }

    private static async Task<CanvasRenderTarget> LoadMaskAsync(CanvasDevice device, string name, float width, float height)
    {
        var file = await StorageFile.GetFileFromApplicationUriAsync(new Uri($"ms-appx:///OhMyLockScreen.Shared/Assets/Media/{name}"));
        using var stream = await file.OpenReadAsync();
        using var document = await CanvasSvgDocument.LoadAsync(device, stream);
        var target = new CanvasRenderTarget(device, width, height, 96);
        using var session = target.CreateDrawingSession();
        session.Clear(Colors.Transparent);
        session.DrawSvg(document, new Size(width, height));
        return target;
    }

    protected override void UpdateState()
    {
        InvalidateMeasure();
        if (_canvas != null)
        {
            _ = LoadCoverAsync();
            _canvas.Invalidate();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Preserve Image-like intrinsic measurement for an unstyled independent cover,
        // while clamping to the Win2D CanvasControl maximum bitmap bounds.
        UpdateCanvasBounds(invalidateMeasure: false);
        var size = CoverImageCanvasLayout.MeasureDesiredSize(
            availableSize,
            State.CoverWidth,
            State.CoverHeight,
            GetEffectiveDpi(),
            GetMaxBitmapSizeInPixels());
        base.MeasureOverride(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        UpdateCanvasBounds(invalidateMeasure: false);
        var clampedSize = CoverImageCanvasLayout.ClampCanvasSize(
            finalSize,
            GetEffectiveDpi(),
            GetMaxBitmapSizeInPixels());
        base.ArrangeOverride(clampedSize);
        return finalSize;
    }

    private async Task LoadCoverAsync()
    {
        var canvas = _canvas;
        var device = _device;
        var cover = State.Cover;
        var isPlaceholder = IsPlaceholder;
        if (canvas == null || device == null
            || (_hasRequest && _requestedCover.Equals(cover) && _requestedPlaceholder == isPlaceholder))
        {
            return;
        }

        var version = ++_version;
        _hasRequest = true;
        _requestedCover = cover;
        _requestedPlaceholder = isPlaceholder;
        _bitmap?.Dispose();
        _bitmap = null;
        CanvasBitmap? bitmap = null;
        try
        {
            if (!cover.IsEmpty)
            {
                using var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                {
                    writer.WriteBytes(cover.ToArray());
                    await writer.StoreAsync();
                }

                stream.Seek(0);
                bitmap = await CanvasBitmap.LoadAsync(device, stream);
            }

            await RunOnViewAsync(() =>
            {
                if (version == _version && ReferenceEquals(canvas, _canvas))
                {
                    _bitmap = bitmap;
                    bitmap = null;
                    canvas.Invalidate();
                }
            }).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            IAppHost.TryGetService<ILogger<CoverImageControl>>()?.LogDebug(exception, "无法呈现媒体封面");
        }
        finally
        {
            bitmap?.Dispose();
        }
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var width = (float)sender.ActualWidth;
        var height = (float)sender.ActualHeight;
        if (width <= 0 || height <= 0 || (!State.HasSession && !IsPlaceholder))
        {
            return;
        }

        var theme = State.ThemeColor;
        var dark = Color.FromArgb(255, (byte)((theme >> 16 & 255) * 0.58),
            (byte)((theme >> 8 & 255) * 0.58), (byte)((theme & 255) * 0.58));
        args.DrawingSession.Clear(dark);
        if (_bitmap == null)
        {
            return;
        }

        var bitmapWidth = (float)_bitmap.Size.Width;
        var bitmapHeight = (float)_bitmap.Size.Height;
        if (bitmapWidth <= 0 || bitmapHeight <= 0)
        {
            return;
        }

        var destRect = new Rect(0, 0, width, height);
        var sourceRect = ComputeSourceCropRect(bitmapWidth, bitmapHeight, width, height);
        args.DrawingSession.DrawImage(_bitmap, destRect, sourceRect);

        var hasEdgeMask = _edgeMask != null;
        var hasSideMask = ShowSideDim && _sideMask != null;
        if (!hasEdgeMask && !hasSideMask)
        {
            return;
        }

        DrawMaskedBlurOverlay(sender, args.DrawingSession, _bitmap, sourceRect, destRect, dark, hasEdgeMask, hasSideMask);
    }

    internal static Rect ComputeSourceCropRect(float bitmapWidth, float bitmapHeight, float destWidth, float destHeight)
    {
        var scale = Math.Max(destWidth / bitmapWidth, destHeight / bitmapHeight);
        var sourceWidth = Math.Min(bitmapWidth, destWidth / scale);
        var sourceHeight = Math.Min(bitmapHeight, destHeight / scale);
        var sourceX = Math.Max(0f, (bitmapWidth - sourceWidth) * 0.5f);
        var sourceY = Math.Max(0f, (bitmapHeight - sourceHeight) * 0.5f);
        return new Rect(sourceX, sourceY, sourceWidth, sourceHeight);
    }

    internal static (int Width, int Height, float BlurAmount) ComputeEffectTarget(
        float destWidth, float destHeight, float dpi, int maxBitmapPixels)
    {
        var dpiScale = dpi > 0 ? dpi / 96f : 1f;
        var desiredWidth = Math.Max(1f, destWidth * dpiScale);
        var desiredHeight = Math.Max(1f, destHeight * dpiScale);
        var maxDimension = maxBitmapPixels > 0
            ? Math.Min(MaxEffectTargetDimension, maxBitmapPixels)
            : MaxEffectTargetDimension;
        var downscale = Math.Min(1f, maxDimension / Math.Max(desiredWidth, desiredHeight));
        var targetWidth = Math.Max(1, (int)MathF.Ceiling(desiredWidth * downscale));
        var targetHeight = Math.Max(1, (int)MathF.Ceiling(desiredHeight * downscale));
        var blurAmount = Math.Clamp(DefaultBlurAmount * dpiScale * downscale, 0.5f, 24f);
        return (targetWidth, targetHeight, blurAmount);
    }

    private void DrawMaskedBlurOverlay(CanvasControl sender, CanvasDrawingSession targetSession, CanvasBitmap bitmap,
        Rect sourceRect, Rect destRect, Color dark, bool hasEdgeMask, bool hasSideMask)
    {
        var (targetWidth, targetHeight, blurAmount) = ComputeEffectTarget(
            (float)destRect.Width, (float)destRect.Height, sender.Dpi, sender.Device.MaximumBitmapSizeInPixels);
        try
        {
            // Render the blur + mask graph on a bounded offscreen target so oversized or high-DPI
            // controls never exceed Direct2D's tiling/intermediate surface limits (D2DERR_INTERMEDIATE_TOO_LARGE).
            using var sourceTarget = new CanvasRenderTarget(sender.Device, targetWidth, targetHeight, 96);
            using (var sourceSession = sourceTarget.CreateDrawingSession())
            {
                sourceSession.Clear(Colors.Transparent);
                sourceSession.DrawImage(bitmap, new Rect(0, 0, targetWidth, targetHeight), sourceRect);
            }

            using var blur = new GaussianBlurEffect
            {
                Source = sourceTarget,
                BlurAmount = blurAmount,
                BorderMode = EffectBorderMode.Hard
            };
            using var tint = new ColorSourceEffect { Color = Color.FromArgb(180, dark.R, dark.G, dark.B) };
            using var themedBlur = new CompositeEffect { Sources = { blur, tint } };
            using var overlayTarget = new CanvasRenderTarget(sender.Device, targetWidth, targetHeight, 96);
            using (var overlaySession = overlayTarget.CreateDrawingSession())
            {
                overlaySession.Clear(Colors.Transparent);
                if (hasEdgeMask && _edgeMask != null)
                {
                    // The edge mask belongs to the centered image square in the design.
                    var size = Math.Max((float)targetWidth, targetHeight);
                    DrawMasked(overlaySession, themedBlur, _edgeMask,
                        Matrix3x2.CreateScale(size / 509f) * Matrix3x2.CreateTranslation((targetWidth - size) * 0.5f, (targetHeight - size) * 0.5f),
                        targetWidth, targetHeight);
                }

                if (hasSideMask && _sideMask != null)
                {
                    DrawMasked(overlaySession, themedBlur, _sideMask,
                        Matrix3x2.CreateScale(targetWidth / 509f, targetHeight / 165f),
                        targetWidth, targetHeight);
                }
            }

            targetSession.DrawImage(overlayTarget, destRect, new Rect(0, 0, targetWidth, targetHeight));
            targetSession.Flush();
        }
        catch (COMException exception) when (!sender.Device.IsDeviceLost(exception.HResult))
        {
            IAppHost.TryGetService<ILogger<CoverImageControl>>()?.LogWarning(exception,
                "媒体封面模糊遮罩渲染失败 (HResult=0x{HResult:X8}, Control={Width}x{Height}, Dpi={Dpi}, Target={TargetWidth}x{TargetHeight})",
                exception.HResult, destRect.Width, destRect.Height, sender.Dpi, targetWidth, targetHeight);
        }
    }

    private static void DrawMasked(CanvasDrawingSession session, ICanvasImage image, CanvasRenderTarget mask,
        Matrix3x2 transform, float width, float height)
    {
        using var scaledMask = new Transform2DEffect { Source = mask, TransformMatrix = transform };
        using var effect = new AlphaMaskEffect { Source = image, AlphaMask = scaledMask };
        session.DrawImage(effect, new Rect(0, 0, width, height), new Rect(0, 0, width, height));
    }

    private void ReleaseCanvas()
    {
        // CanvasControl owns the device; only release our reference to it.
        _device = null;
        _appliedMaxDip = double.NaN;
        ++_version;
        ++_resourceVersion;
        _hasRequest = false;
        _bitmap?.Dispose();
        _bitmap = null;
        _edgeMask?.Dispose();
        _edgeMask = null;
        _sideMask?.Dispose();
        _sideMask = null;
        if (_canvas is { } canvas)
        {
            _canvas = null;
            canvas.CreateResources -= OnCreateResources;
            canvas.Draw -= OnDraw;
            canvas.RemoveFromVisualTree();
            Content = null;
        }
    }
}
