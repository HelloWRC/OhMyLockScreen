using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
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
    public partial Brush? BorderBrush { get; set; }

    [ManagedProperty(DefaultValueFactory = nameof(CreateDefaultBorderThickness))]
    [JsonConverter(typeof(ThicknessJsonConverter))]
    public partial Thickness BorderThickness { get; set; }

    [ManagedProperty]
    [JsonConverter(typeof(CornerRadiusJsonConverter))]
    public partial CornerRadius CornerRadius { get; set; }

    [ManagedProperty]
    [JsonConverter(typeof(ThicknessJsonConverter))]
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
