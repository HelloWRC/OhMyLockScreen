namespace OhMyLockScreen.Shared.Models.Weather;

/// <summary>天气组件按主字号与默认字号（16）比例计算的联动尺寸。</summary>
public readonly record struct WeatherScaleMetrics(
    double Scale,
    double PrimaryFontSize,
    double SecondaryFontSize,
    double SymbolSize,
    double AlertIconSize,
    double AlertFallbackIconFontSize,
    double RainIconFontSize,
    double PillCornerRadius,
    double RootSpacing,
    double SummaryTextSpacing,
    double AlertHorizontalSpacing,
    double AlertVerticalSpacing,
    double AlertTitleLeftMargin,
    double AlertTitleRightMargin,
    double RainHorizontalPadding,
    double RainContentSpacing)
{
    public const double DefaultFontSize = 16;
    public const double DefaultSecondaryFontSize = 14;
    public const double DefaultSymbolSize = 22;
    public const double DefaultAlertIconSize = 22;
    public const double DefaultAlertFallbackIconFontSize = 13;
    public const double DefaultRainIconFontSize = 14;
    public const double DefaultPillCornerRadius = 11;
    public const double DefaultRootSpacing = 6;
    public const double DefaultSummaryTextSpacing = 6;
    public const double DefaultAlertHorizontalSpacing = 4;
    public const double DefaultAlertVerticalSpacing = 2;
    public const double DefaultAlertTitleLeftMargin = 4;
    public const double DefaultAlertTitleRightMargin = 8;
    public const double DefaultRainHorizontalPadding = 8;
    public const double DefaultRainContentSpacing = 4;

    public static double CalculateScale(double fontSize) =>
        double.IsFinite(fontSize) && fontSize > 0 ? fontSize / DefaultFontSize : 1;

    public static WeatherScaleMetrics FromFontSize(double fontSize) => FromScale(CalculateScale(fontSize));

    public static WeatherScaleMetrics FromScale(double scale)
    {
        var factor = double.IsFinite(scale) && scale > 0 ? scale : 1;
        return new WeatherScaleMetrics(
            Scale: factor,
            PrimaryFontSize: DefaultFontSize * factor,
            SecondaryFontSize: DefaultSecondaryFontSize * factor,
            SymbolSize: DefaultSymbolSize * factor,
            AlertIconSize: DefaultAlertIconSize * factor,
            AlertFallbackIconFontSize: DefaultAlertFallbackIconFontSize * factor,
            RainIconFontSize: DefaultRainIconFontSize * factor,
            PillCornerRadius: DefaultPillCornerRadius * factor,
            RootSpacing: DefaultRootSpacing * factor,
            SummaryTextSpacing: DefaultSummaryTextSpacing * factor,
            AlertHorizontalSpacing: DefaultAlertHorizontalSpacing * factor,
            AlertVerticalSpacing: DefaultAlertVerticalSpacing * factor,
            AlertTitleLeftMargin: DefaultAlertTitleLeftMargin * factor,
            AlertTitleRightMargin: DefaultAlertTitleRightMargin * factor,
            RainHorizontalPadding: DefaultRainHorizontalPadding * factor,
            RainContentSpacing: DefaultRainContentSpacing * factor);
    }

    public static double ResolveSymbolHeight(
        double baseSymbolHeight,
        double contentHeight,
        double availableHeight,
        bool isHeightConstrained)
    {
        var clampedAvailable = double.IsFinite(availableHeight) ? Math.Max(0, availableHeight) : double.PositiveInfinity;
        if (isHeightConstrained && double.IsFinite(clampedAvailable))
        {
            return clampedAvailable;
        }

        var normalizedBase = double.IsFinite(baseSymbolHeight) ? Math.Max(0, baseSymbolHeight) : 0;
        var normalizedContent = double.IsFinite(contentHeight) ? Math.Max(0, contentHeight) : 0;
        return Math.Min(Math.Max(normalizedBase, normalizedContent), clampedAvailable);
    }
}
