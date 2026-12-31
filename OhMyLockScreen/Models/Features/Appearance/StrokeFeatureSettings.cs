using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Controls.UI;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Models.Features.Appearance;

[AutoJsonTypeName("omls.features.appearance.stroke")]
public partial class StrokeFeatureSettings : ManagedObject, IFeatureSettings
{
    public const double DefaultThickness = 2;
    public const double MaxThickness = 64;
    public const StrokePosition DefaultPosition = StrokePosition.Outside;
    public const bool DefaultIsHollow = false;

    [ManagedProperty(DefaultValueFactory = nameof(CreateDefaultStrokeBrush))]
    [EditorProperty("描边画刷", Description = "选择描边的颜色或渐变。")]
    public partial Brush? StrokeBrush { get; set; }

    [ManagedProperty(DefaultValue = DefaultIsHollow)]
    [SchemaAnnotation("为 true 时仅渲染描边外环并镂空节点自身原内容。")]
    [EditorProperty("镂空", Description = "仅显示描边，隐藏原有内容。")]
    public partial bool IsHollow { get; set; }

    [ManagedProperty(DefaultValue = DefaultThickness, Coerce = nameof(CoerceThickness))]
    [SchemaAnnotation("描边粗细。", Minimum = 0, Maximum = MaxThickness, Unit = "DIP")]
    [EditorProperty("描边粗细", Description = "设置沿内容轮廓绘制的线条宽度。")]
    public partial double Thickness { get; set; }

    [ManagedProperty(DefaultValue = DefaultPosition, Coerce = nameof(CoercePosition))]
    [SchemaAnnotation("描边相对于原始轮廓边缘的位置。")]
    [EditorProperty("描边位置", Description = "选择描边位于轮廓的内侧、中心或外侧。", OptionsProvider = typeof(PositionsOptions))]
    public partial StrokePosition Position { get; set; }

    private static double CoerceThickness(double value) => Sanitize(value, 0, MaxThickness, DefaultThickness);

    private static StrokePosition CoercePosition(StrokePosition value) => Enum.IsDefined(value) ? value : DefaultPosition;

    internal static SolidColorBrush CreateDefaultStrokeBrush()
    {
        // 复制颜色值，避免修改特性时污染共享的主题画刷实例。
        var resources = Application.Current?.Resources;
        var color = resources != null
            && resources.TryGetValue("SystemControlForegroundBaseHighBrush", out var value)
            && value is SolidColorBrush brush
                ? brush.Color
                : Colors.White;
        return new SolidColorBrush(color);
    }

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
