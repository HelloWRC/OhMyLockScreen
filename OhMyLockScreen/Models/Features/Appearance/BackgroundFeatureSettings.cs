using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Models.Features.Appearance;

public partial class BackgroundFeatureSettings : ManagedObject, IFeatureSettings
{
    [ManagedProperty]
    public partial Brush? Background { get; set; }
}
