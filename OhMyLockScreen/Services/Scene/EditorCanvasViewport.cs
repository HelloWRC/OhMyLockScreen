using Windows.Foundation;

namespace OhMyLockScreen.Services.Scene;

/// <summary>场景编辑器「组件」页画布逻辑分辨率模式。</summary>
public enum EditorCanvasResolutionMode
{
    Screen,
    Fit,
    Preset
}

/// <summary>逻辑分辨率预设项。</summary>
public readonly record struct EditorCanvasResolutionPreset(
    int Width,
    int Height,
    string AspectLabel,
    int GroupIndex)
{
    public string Id => $"{Width}x{Height}";
    public string Label => $"{Width}×{Height} {AspectLabel}";
}

/// <summary>场景编辑器画布缩放与滚动过渡动画状态（cubic-bezier(0, 0, 0, 1)，167 ms）。</summary>
public sealed class EditorCanvasViewportTransition
{
    public const double DurationMilliseconds = 167.0;

    private double _startZoom = 1.0;
    private Point _startPan;
    private double _elapsedMilliseconds;

    public bool IsInitialized { get; private set; }
    public bool IsAnimating { get; private set; }
    public double CurrentZoom { get; private set; } = 1.0;
    public Point CurrentPan { get; private set; }
    public double TargetZoom { get; private set; } = 1.0;
    public Point TargetPan { get; private set; }

    /// <summary>计算 cubic-bezier(0, 0, 0, 1) 在归一化时间上的缓动值。</summary>
    public static double EvaluateDecelerateEase(double progress)
    {
        if (!double.IsFinite(progress) || progress <= 0)
        {
            return 0;
        }

        if (progress >= 1)
        {
            return 1;
        }

        // cubic-bezier(0, 0, 0, 1): x(t) = t^3 => t = cbrt(x), y(t) = t^2(3 - 2t)
        var t = Math.Cbrt(progress);
        return t * t * (3.0 - 2.0 * t);
    }

    public void Reset()
    {
        IsInitialized = false;
        IsAnimating = false;
        CurrentZoom = 1.0;
        CurrentPan = default;
        TargetZoom = 1.0;
        TargetPan = default;
        _startZoom = 1.0;
        _startPan = default;
        _elapsedMilliseconds = 0;
    }

    public void SnapTo(double zoom, Point pan)
    {
        IsInitialized = true;
        IsAnimating = false;
        CurrentZoom = zoom;
        CurrentPan = pan;
        TargetZoom = zoom;
        TargetPan = pan;
        _startZoom = zoom;
        _startPan = pan;
        _elapsedMilliseconds = 0;
    }

    public void AnimateTo(double zoom, Point pan)
    {
        if (!IsInitialized
            || (Math.Abs(CurrentZoom - zoom) < 1e-9
                && Math.Abs(CurrentPan.X - pan.X) < 1e-6
                && Math.Abs(CurrentPan.Y - pan.Y) < 1e-6))
        {
            SnapTo(zoom, pan);
            return;
        }

        _startZoom = CurrentZoom;
        _startPan = CurrentPan;
        TargetZoom = zoom;
        TargetPan = pan;
        _elapsedMilliseconds = 0;
        IsAnimating = true;
    }

    /// <summary>推进过渡动画；若动画仍在进行返回 true，已到达目标值返回 false。</summary>
    public bool Advance(double elapsedMilliseconds)
    {
        if (!IsAnimating)
        {
            return false;
        }

        if (!double.IsFinite(elapsedMilliseconds) || elapsedMilliseconds < 0)
        {
            elapsedMilliseconds = 0;
        }

        _elapsedMilliseconds += elapsedMilliseconds;
        if (_elapsedMilliseconds >= DurationMilliseconds)
        {
            CurrentZoom = TargetZoom;
            CurrentPan = TargetPan;
            _startZoom = TargetZoom;
            _startPan = TargetPan;
            _elapsedMilliseconds = DurationMilliseconds;
            IsAnimating = false;
            return false;
        }

        var eased = EvaluateDecelerateEase(_elapsedMilliseconds / DurationMilliseconds);
        CurrentZoom = _startZoom + ((TargetZoom - _startZoom) * eased);
        CurrentPan = new Point(
            _startPan.X + ((TargetPan.X - _startPan.X) * eased),
            _startPan.Y + ((TargetPan.Y - _startPan.Y) * eased));
        return true;
    }
}

/// <summary>场景编辑器逻辑画幅与缩放/平移计算模型。</summary>
public static class EditorCanvasViewport
{
    public const double MinZoom = 0.10;
    public const double MaxZoom = 5.00;
    public const double MaxAutoZoom = 1.00;
    public const double AutoFitPadding = 24.0;
    public const double MinVisibleCanvasPx = 64.0;
    public const double WheelZoomBase = 1.15;
    public const double WheelPanMultiplier = 0.5;
    public const int DefaultPrimaryWidth = 1920;
    public const int DefaultPrimaryHeight = 1080;

    private const double ZoomEpsilon = 0.001;
    private const double AspectRatioTolerance = 0.015;

    private static readonly (double Ratio, string Label)[] StandardAspectRatios =
    [
        (16.0 / 9.0, "16:9"),
        (16.0 / 10.0, "16:10"),
        (3.0 / 2.0, "3:2"),
        (4.0 / 3.0, "4:3"),
        (5.0 / 4.0, "5:4"),
        (32.0 / 9.0, "32:9"),
        (1.0, "1:1"),
        (9.0 / 16.0, "9:16"),
        (10.0 / 16.0, "10:16"),
        (2.0 / 3.0, "2:3"),
        (3.0 / 4.0, "3:4"),
        (4.0 / 5.0, "4:5"),
        (9.0 / 32.0, "9:32")
    ];

    public static IReadOnlyList<EditorCanvasResolutionPreset> ResolutionPresets { get; } = (EditorCanvasResolutionPreset[])
    [
        // 16:9
        new(1280, 720, "16:9", 0),
        new(1366, 768, "16:9", 0),
        new(1536, 864, "16:9", 0),
        new(1920, 1080, "16:9", 0),
        new(2048, 1152, "16:9", 0),
        new(2560, 1440, "16:9", 0),
        new(3840, 2160, "16:9", 0),
        // 16:10
        new(1280, 800, "16:10", 1),
        new(1440, 900, "16:10", 1),
        new(1536, 960, "16:10", 1),
        new(1920, 1200, "16:10", 1),
        new(2048, 1280, "16:10", 1),
        new(2560, 1600, "16:10", 1),
        // 3:2
        new(1440, 960, "3:2", 2),
        new(1500, 1000, "3:2", 2),
        new(2160, 1440, "3:2", 2),
        // 21:9 & 32:9
        new(2560, 1080, "21:9", 3),
        new(3440, 1440, "21:9", 3),
        new(5120, 1440, "32:9", 3)
    ];

    public static IReadOnlyList<double> ZoomStops { get; } = (double[])
    [
        0.10, 0.25, 0.50, 0.75, 1.00, 1.25, 1.50, 2.00, 2.50, 3.00, 4.00, 5.00
    ];

    public static string FormatResolutionSetting(EditorCanvasResolutionMode mode, EditorCanvasResolutionPreset? preset) =>
        mode switch
        {
            EditorCanvasResolutionMode.Fit => "fit",
            EditorCanvasResolutionMode.Preset when preset is { } p => p.Id,
            _ => "screen"
        };

    public static (EditorCanvasResolutionMode Mode, EditorCanvasResolutionPreset? Preset) ParseResolutionSetting(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (EditorCanvasResolutionMode.Screen, null);
        }

        var trimmed = value.Trim();
        if (string.Equals(trimmed, "screen", StringComparison.OrdinalIgnoreCase))
        {
            return (EditorCanvasResolutionMode.Screen, null);
        }

        if (string.Equals(trimmed, "fit", StringComparison.OrdinalIgnoreCase))
        {
            return (EditorCanvasResolutionMode.Fit, null);
        }

        if (FindPresetById(trimmed) is { } preset)
        {
            return (EditorCanvasResolutionMode.Preset, preset);
        }

        return (EditorCanvasResolutionMode.Screen, null);
    }

    public static EditorCanvasResolutionPreset? FindPresetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var normalized = id.Trim().Replace('×', 'x');
        foreach (var preset in ResolutionPresets)
        {
            if (string.Equals(preset.Id, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return preset;
            }
        }

        return null;
    }

    public static string FormatAspectRatio(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return string.Empty;
        }

        var ratio = (double)width / height;
        if (ratio is >= 2.30 and <= 2.42)
        {
            return "21:9";
        }

        var inverseRatio = (double)height / width;
        if (inverseRatio is >= 2.30 and <= 2.42)
        {
            return "9:21";
        }

        foreach (var (target, label) in StandardAspectRatios)
        {
            if (Math.Abs(ratio - target) / target <= AspectRatioTolerance)
            {
                return label;
            }
        }

        var divisor = Gcd(width, height);
        var reducedWidth = width / divisor;
        var reducedHeight = height / divisor;
        return reducedWidth <= 32 && reducedHeight <= 32
            ? $"{reducedWidth}:{reducedHeight}"
            : string.Empty;
    }

    public static string FormatScreenResolutionLabel(int width, int height)
    {
        var aspect = FormatAspectRatio(width, height);
        return string.IsNullOrEmpty(aspect)
            ? $"屏幕大小 ({width}×{height})"
            : $"屏幕大小 ({width}×{height} {aspect})";
    }

    public static double ComputeAutoZoom(Size viewportSize, Size canvasSize, double padding = AutoFitPadding)
    {
        if (!IsValidSize(viewportSize) || !IsValidSize(canvasSize))
        {
            return MaxAutoZoom;
        }

        var safePadding = double.IsFinite(padding) && padding >= 0 ? padding : AutoFitPadding;
        var padX = Math.Min(safePadding, viewportSize.Width * 0.1);
        var padY = Math.Min(safePadding, viewportSize.Height * 0.1);
        var availableWidth = Math.Max(1.0, viewportSize.Width - 2.0 * padX);
        var availableHeight = Math.Max(1.0, viewportSize.Height - 2.0 * padY);
        var rawZoom = Math.Min(availableWidth / canvasSize.Width, availableHeight / canvasSize.Height);
        return Math.Clamp(rawZoom, MinZoom, MaxAutoZoom);
    }

    public static Point ClampPan(Point pan, Size viewportSize, Size canvasSize, double zoom)
    {
        if (!IsValidSize(viewportSize) || !IsValidSize(canvasSize) || !double.IsFinite(zoom) || zoom <= 0)
        {
            return default;
        }

        var panX = double.IsFinite(pan.X) ? pan.X : 0;
        var panY = double.IsFinite(pan.Y) ? pan.Y : 0;
        var scaledWidth = canvasSize.Width * zoom;
        var scaledHeight = canvasSize.Height * zoom;
        var visibleX = Math.Min(MinVisibleCanvasPx, scaledWidth * 0.5);
        var visibleY = Math.Min(MinVisibleCanvasPx, scaledHeight * 0.5);
        var maxPanX = Math.Max(0, (viewportSize.Width + scaledWidth) * 0.5 - visibleX);
        var maxPanY = Math.Max(0, (viewportSize.Height + scaledHeight) * 0.5 - visibleY);
        return new Point(Math.Clamp(panX, -maxPanX, maxPanX), Math.Clamp(panY, -maxPanY, maxPanY));
    }

    public static (double Zoom, Point Pan) ZoomAroundPoint(
        double currentZoom,
        double targetZoom,
        Point currentPan,
        Point anchorInViewport,
        Size viewportSize,
        Size canvasSize)
    {
        var z0 = Math.Clamp(double.IsFinite(currentZoom) && currentZoom > 0 ? currentZoom : MaxAutoZoom, MinZoom, MaxZoom);
        var z1 = Math.Clamp(double.IsFinite(targetZoom) && targetZoom > 0 ? targetZoom : z0, MinZoom, MaxZoom);
        var safePanX = double.IsFinite(currentPan.X) ? currentPan.X : 0;
        var safePanY = double.IsFinite(currentPan.Y) ? currentPan.Y : 0;

        if (!IsValidSize(viewportSize) || !IsValidSize(canvasSize))
        {
            return (z1, new Point(safePanX, safePanY));
        }

        var anchorX = double.IsFinite(anchorInViewport.X) ? anchorInViewport.X : viewportSize.Width * 0.5;
        var anchorY = double.IsFinite(anchorInViewport.Y) ? anchorInViewport.Y : viewportSize.Height * 0.5;
        var ratio = z1 / z0;
        var dx = anchorX - viewportSize.Width * 0.5;
        var dy = anchorY - viewportSize.Height * 0.5;
        var nextPan = new Point(
            safePanX * ratio + dx * (1.0 - ratio),
            safePanY * ratio + dy * (1.0 - ratio));
        return (z1, ClampPan(nextPan, viewportSize, canvasSize, z1));
    }

    public static double StepZoomIn(double currentZoom)
    {
        var safeZoom = double.IsFinite(currentZoom) && currentZoom > 0 ? currentZoom : MaxAutoZoom;
        foreach (var stop in ZoomStops)
        {
            if (stop > safeZoom + ZoomEpsilon)
            {
                return stop;
            }
        }

        return MaxZoom;
    }

    public static double StepZoomOut(double currentZoom)
    {
        var safeZoom = double.IsFinite(currentZoom) && currentZoom > 0 ? currentZoom : MaxAutoZoom;
        for (var i = ZoomStops.Count - 1; i >= 0; i--)
        {
            if (ZoomStops[i] < safeZoom - ZoomEpsilon)
            {
                return ZoomStops[i];
            }
        }

        return MinZoom;
    }

    public static (double TranslateX, double TranslateY, Rect ArtboardRect) ComputeStageTransform(
        Size viewportSize,
        Size canvasSize,
        double zoom,
        Point pan)
    {
        var safeZoom = double.IsFinite(zoom) && zoom > 0 ? zoom : MaxAutoZoom;
        var scaledWidth = Math.Max(0, canvasSize.Width * safeZoom);
        var scaledHeight = Math.Max(0, canvasSize.Height * safeZoom);
        var tx = viewportSize.Width * 0.5 + (double.IsFinite(pan.X) ? pan.X : 0) - scaledWidth * 0.5;
        var ty = viewportSize.Height * 0.5 + (double.IsFinite(pan.Y) ? pan.Y : 0) - scaledHeight * 0.5;
        return (tx, ty, new Rect(tx, ty, scaledWidth, scaledHeight));
    }

    private static bool IsValidSize(Size size) =>
        double.IsFinite(size.Width) && double.IsFinite(size.Height) && size.Width > 0 && size.Height > 0;

    private static int Gcd(int a, int b)
    {
        a = Math.Abs(a);
        b = Math.Abs(b);
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return Math.Max(1, a);
    }
}
