using Windows.Foundation;

namespace OhMyLockScreen.Shared.Helpers.UI;

/// <summary>计算媒体封面 Win2D 画布在当前 DPI 与设备最大位图尺寸限制下的安全 DIP 尺寸。</summary>
internal static class CoverImageCanvasLayout
{
    internal const double StandardDpi = 96.0;

    /// <summary>设备尚未初始化前的保守像素上限（Direct3D Feature Level 9_3 最低位图上限）。</summary>
    internal const int DefaultMaxBitmapSizeInPixels = 4096;

    internal static double ComputeMaxDipDimension(double dpi, int maxBitmapSizeInPixels)
    {
        var effectiveDpi = double.IsFinite(dpi) && dpi > 0 ? dpi : StandardDpi;
        var effectiveMaxPixels = maxBitmapSizeInPixels > 0
            ? maxBitmapSizeInPixels
            : DefaultMaxBitmapSizeInPixels;

        // 预留 1 像素余量并向下取整，避免 Win2D DIP 到像素舍入后超出设备 MaximumBitmapSizeInPixels。
        var safeMaxPixels = effectiveMaxPixels > 1 ? effectiveMaxPixels - 1 : effectiveMaxPixels;
        var maxDip = safeMaxPixels * StandardDpi / effectiveDpi;
        return maxDip >= 1.0 ? Math.Floor(maxDip) : Math.Max(0.0, maxDip);
    }

    internal static Size ClampCanvasSize(Size requestedSize, double dpi, int maxBitmapSizeInPixels) =>
        ClampCanvasSize(requestedSize.Width, requestedSize.Height, dpi, maxBitmapSizeInPixels);

    internal static Size ClampCanvasSize(double width, double height, double dpi, int maxBitmapSizeInPixels)
    {
        var maxDip = ComputeMaxDipDimension(dpi, maxBitmapSizeInPixels);
        return new Size(
            ClampDimension(width, maxDip),
            ClampDimension(height, maxDip));
    }

    internal static Size MeasureDesiredSize(
        Size availableSize,
        double coverWidth,
        double coverHeight,
        double dpi,
        int maxBitmapSizeInPixels)
    {
        var width = availableSize.Width;
        var height = availableSize.Height;
        var safeCoverWidth = double.IsFinite(coverWidth) && coverWidth > 0 ? coverWidth : 0;
        var safeCoverHeight = double.IsFinite(coverHeight) && coverHeight > 0 ? coverHeight : 0;

        if (double.IsPositiveInfinity(width) && double.IsPositiveInfinity(height))
        {
            width = safeCoverWidth;
            height = safeCoverHeight;
        }
        else if (double.IsPositiveInfinity(height))
        {
            var finiteWidth = double.IsFinite(width) && width > 0 ? width : 0;
            height = safeCoverWidth > 0 ? finiteWidth * safeCoverHeight / safeCoverWidth : 0;
        }
        else if (double.IsPositiveInfinity(width))
        {
            var finiteHeight = double.IsFinite(height) && height > 0 ? height : 0;
            width = safeCoverHeight > 0 ? finiteHeight * safeCoverWidth / safeCoverHeight : 0;
        }

        return ClampCanvasSize(width, height, dpi, maxBitmapSizeInPixels);
    }

    private static double ClampDimension(double value, double maxDip)
    {
        if (double.IsNaN(value) || value <= 0)
        {
            return 0;
        }

        if (double.IsPositiveInfinity(value) || value > maxDip)
        {
            return maxDip;
        }

        return value;
    }
}
