using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Models.Features.Appearance;

public partial class ForegroundFeatureSettings : ManagedObject, IFeatureSettings
{
    [ManagedProperty]
    [EditorProperty("前景", Description = "设置文字和图标使用的画刷。")]
    public partial Brush? Foreground { get; set; }
}
