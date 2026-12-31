using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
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
    [EditorProperty("状态类型", Description = "选择要显示的系统状态。", OptionsProvider = typeof(SystemStatusKindOptions))]
    public partial SystemStatusKind Kind { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [EditorProperty("显示图标", Description = "显示当前状态的图标。")]
    public partial bool ShowIcon { get; set; }

    [ManagedProperty]
    [EditorProperty("显示文字", Description = "显示当前状态的文字说明。")]
    public partial bool ShowText { get; set; }

    [ManagedProperty(DefaultValue = 24d)]
    [EditorProperty("图标大小", Description = "独立设置图标尺寸，不影响文字大小。")]
    [NumberEditor(Minimum = 1, Maximum = 512, DragPrecision = 0, Unit = "DIP")]
    public partial double IconSize { get; set; }
}
