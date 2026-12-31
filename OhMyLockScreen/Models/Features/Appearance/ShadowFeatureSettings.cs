using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Helpers.Serialization;
using Windows.UI;

namespace OhMyLockScreen.Models.Features.Appearance;

[AutoJsonTypeName("omls.features.appearance.shadow")]
public partial class ShadowFeatureSettings : ManagedObject, IFeatureSettings
{
    public const double DefaultOpacity = 0.5;
    public const double DefaultBlurRadius = 16;
    public const double DefaultOffsetX = 0;
    public const double DefaultOffsetY = 4;
    public const double MaxBlurRadius = 100;
    public const double MaxOffset = 500;

    public static Color DefaultColor => Colors.Black;

    [ManagedProperty(DefaultValueFactory = nameof(CreateDefaultColor))]
    [JsonConverter(typeof(ColorJsonConverter))]
    [EditorProperty("颜色", Description = "设置阴影颜色。")]
    public partial Color Color { get; set; }

    [ManagedProperty(DefaultValue = DefaultOpacity, Coerce = nameof(CoerceOpacity))]
    [SchemaAnnotation("投影不透明度。", Minimum = 0, Maximum = 1)]
    [EditorProperty("不透明度", Description = "调整可见程度，0% 为完全透明。")]
    [NumberEditor(Multiplier = 100, Unit = "%", Precision = 1)]
    public partial double Opacity { get; set; }

    [ManagedProperty(DefaultValue = DefaultBlurRadius, Coerce = nameof(CoerceBlurRadius))]
    [SchemaAnnotation("投影高斯模糊半径。", Minimum = 0, Maximum = MaxBlurRadius, Unit = "DIP")]
    [EditorProperty("模糊半径", Description = "数值越大，阴影边缘越柔和。")]
    public partial double BlurRadius { get; set; }

    [ManagedProperty(DefaultValue = DefaultOffsetX, Coerce = nameof(CoerceOffsetX))]
    [SchemaAnnotation("投影水平偏移。", Minimum = -MaxOffset, Maximum = MaxOffset, Unit = "DIP")]
    [EditorProperty("水平偏移", Description = "正值向右移动，负值向左移动。")]
    public partial double OffsetX { get; set; }

    [ManagedProperty(DefaultValue = DefaultOffsetY, Coerce = nameof(CoerceOffsetY))]
    [SchemaAnnotation("投影垂直偏移。", Minimum = -MaxOffset, Maximum = MaxOffset, Unit = "DIP")]
    [EditorProperty("垂直偏移", Description = "正值向下移动，负值向上移动。")]
    public partial double OffsetY { get; set; }

    private static Color CreateDefaultColor() => DefaultColor;

    private static double CoerceOpacity(double value) => Sanitize(value, 0, 1, DefaultOpacity);

    private static double CoerceBlurRadius(double value) => Sanitize(value, 0, MaxBlurRadius, DefaultBlurRadius);

    private static double CoerceOffsetX(double value) => Sanitize(value, -MaxOffset, MaxOffset, DefaultOffsetX);

    private static double CoerceOffsetY(double value) => Sanitize(value, -MaxOffset, MaxOffset, DefaultOffsetY);

    private static double Sanitize(double value, double min, double max, double fallback)
    {
        if (!double.IsFinite(value))
        {
            return fallback;
        }

        var clamped = Math.Clamp(value, min, max);
        return clamped == 0 ? 0 : clamped;
    }
}
