using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Models.SystemStatus;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.systemStatus")]
[Bindable]
public partial class SystemStatusComponentSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty(DefaultValue = SystemStatusKind.Battery)]
    public partial SystemStatusKind Kind { get; set; }

    [ManagedProperty(DefaultValue = true)]
    public partial bool ShowIcon { get; set; }

    [ManagedProperty]
    public partial bool ShowText { get; set; }

    [ManagedProperty(DefaultValue = 24d)]
    public partial double IconSize { get; set; }
}
