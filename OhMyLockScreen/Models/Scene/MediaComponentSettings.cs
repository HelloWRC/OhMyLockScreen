using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using OhMyLockScreen.Shared.Models.Media;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Scene;

[Bindable]
public abstract partial class MediaSettingsBase : ObservableObject, IComponentSettings
{
    [ObservableProperty]
    [property: SchemaAnnotation("为 true 且当前无活动媒体会话时自动隐藏组件；编辑器中会以占位数据配合斜条纹遮罩提示该隐藏状态。")]
    private bool _hideWhenNoMedia = true;
}

[AutoJsonTypeName("omls.media")]
[Bindable]
public partial class MediaComponentSettings : MediaSettingsBase
{
    [ObservableProperty]
    [property: SchemaAnnotation("预设媒体组合组件的 6 种外观布局形态。")]
    private MediaVariant _variant = MediaVariant.Lite;
}

[AutoJsonTypeName("omls.mediaText")]
[Bindable]
public partial class MediaTextComponentSettings : MediaSettingsBase
{
    [ObservableProperty] private MediaTextField _field = MediaTextField.Title;
}

[AutoJsonTypeName("omls.mediaController")]
[Bindable]
public partial class MediaControllerComponentSettings : MediaSettingsBase
{
    [ObservableProperty] private MediaAction _action = MediaAction.PlayPause;
}

[AutoJsonTypeName("omls.mediaCover")]
[Bindable]
public partial class MediaCoverComponentSettings : MediaSettingsBase
{
    [ObservableProperty]
    [property: SchemaAnnotation("为 true 时在专辑封面边缘叠加从封面主色过渡的渐暗遮罩。")]
    private bool _showSideDim = true;
}

[AutoJsonTypeName("omls.mediaProgress")]
[Bindable]
public partial class MediaProgressComponentSettings : MediaSettingsBase;
