using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Models.Features.Appearance;

public partial class BackgroundFeatureSettings : ManagedObject, IFeatureSettings
{
    [ManagedProperty]
    [EditorProperty("背景", Description = "选择背景的颜色、渐变或图像。")]
    public partial Brush? Background { get; set; }
}
