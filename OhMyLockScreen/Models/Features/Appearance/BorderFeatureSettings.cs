using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Helpers.Serialization;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Models.Features.Appearance;

public partial class BorderFeatureSettings : ManagedObject, IFeatureSettings
{
    [ManagedProperty(DefaultValueFactory = nameof(CreateDefaultBorderBrush))]
    [EditorProperty("边框画刷", Description = "设置边框的颜色或填充方式。")]
    public partial Brush? BorderBrush { get; set; }

    [ManagedProperty(DefaultValueFactory = nameof(CreateDefaultBorderThickness))]
    [JsonConverter(typeof(ThicknessJsonConverter))]
    [EditorProperty("边框粗细", Description = "分别设置四条边的宽度。")]
    [NumberEditor(Minimum = 0)]
    public partial Thickness BorderThickness { get; set; }

    [ManagedProperty]
    [JsonConverter(typeof(CornerRadiusJsonConverter))]
    [EditorProperty("圆角", Description = "分别调整四个角的圆角半径。")]
    [NumberEditor(Minimum = 0)]
    public partial CornerRadius CornerRadius { get; set; }

    [ManagedProperty]
    [JsonConverter(typeof(ThicknessJsonConverter))]
    [EditorProperty("内边距", Description = "设置内容与边框之间的距离。")]
    [NumberEditor(Minimum = 0)]
    public partial Thickness Padding { get; set; }

    private static Thickness CreateDefaultBorderThickness() => new(1);

    private static SolidColorBrush CreateDefaultBorderBrush()
    {
        // Copy the color: editing a feature must never mutate a shared theme brush.
        var resources = Application.Current?.Resources;
        var color = resources != null
            && resources.TryGetValue("SystemControlForegroundBaseHighBrush", out var value)
            && value is SolidColorBrush brush
                ? brush.Color
                : Colors.White;
        return new SolidColorBrush(color);
    }
}
