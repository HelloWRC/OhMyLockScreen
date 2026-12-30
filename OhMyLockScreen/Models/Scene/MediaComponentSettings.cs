using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Models.Media;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Scene;

[Bindable]
public abstract partial class MediaSettingsBase : ManagedObject, IComponentSettings
{
    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("为 true 且当前无活动媒体会话时自动隐藏组件；编辑器中会以占位数据配合斜条纹遮罩提示该隐藏状态。")]
    public partial bool HideWhenNoMedia { get; set; }
}

[AutoJsonTypeName("omls.media")]
[Bindable]
public partial class MediaComponentSettings : MediaSettingsBase
{
    [ManagedProperty(DefaultValue = MediaVariant.Lite)]
    [SchemaAnnotation("预设媒体组合组件的 6 种外观布局形态。")]
    public partial MediaVariant Variant { get; set; }
}

[AutoJsonTypeName("omls.mediaText")]
[Bindable]
public partial class MediaTextComponentSettings : MediaSettingsBase
{
    [ManagedProperty(DefaultValue = MediaTextField.Title)]
    public partial MediaTextField Field { get; set; }
}

[AutoJsonTypeName("omls.mediaController")]
[Bindable]
public partial class MediaControllerComponentSettings : MediaSettingsBase
{
    [ManagedProperty(DefaultValue = MediaAction.PlayPause)]
    public partial MediaAction Action { get; set; }
}

[AutoJsonTypeName("omls.mediaCover")]
[Bindable]
public partial class MediaCoverComponentSettings : MediaSettingsBase
{
    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("为 true 时在专辑封面边缘叠加从封面主色过渡的渐暗遮罩。")]
    public partial bool ShowSideDim { get; set; }
}

[AutoJsonTypeName("omls.mediaProgress")]
[Bindable]
public partial class MediaProgressComponentSettings : MediaSettingsBase;
