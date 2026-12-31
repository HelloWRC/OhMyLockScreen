using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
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
    [EditorProperty("无媒体时隐藏", Description = "没有活动媒体会话时自动隐藏组件。")]
    public partial bool HideWhenNoMedia { get; set; }
}

[AutoJsonTypeName("omls.media")]
[Bindable]
public partial class MediaComponentSettings : MediaSettingsBase
{
    [ManagedProperty(DefaultValue = MediaVariant.Lite)]
    [SchemaAnnotation("预设媒体组合组件的 6 种外观布局形态。")]
    [EditorProperty("形态", Description = "选择媒体卡片的布局。", OptionsProvider = typeof(MediaVariantOptions), Order = 0)]
    public partial MediaVariant Variant { get; set; }
}

[AutoJsonTypeName("omls.mediaText")]
[Bindable]
public partial class MediaTextComponentSettings : MediaSettingsBase
{
    [ManagedProperty(DefaultValue = MediaTextField.Title)]
    [EditorProperty("显示信息", Description = "选择要显示的曲目或播放信息。", OptionsProvider = typeof(MediaTextFieldOptions), Order = 0)]
    public partial MediaTextField Field { get; set; }
}

[AutoJsonTypeName("omls.mediaController")]
[Bindable]
public partial class MediaControllerComponentSettings : MediaSettingsBase
{
    [ManagedProperty(DefaultValue = MediaAction.PlayPause)]
    [EditorProperty("控制功能", Description = "选择按下按钮时执行的播放操作。", OptionsProvider = typeof(MediaActionOptions), Order = 0)]
    public partial MediaAction Action { get; set; }
}

[AutoJsonTypeName("omls.mediaCover")]
[Bindable]
public partial class MediaCoverComponentSettings : MediaSettingsBase
{
    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("为 true 时在专辑封面边缘叠加从封面主色过渡的渐暗遮罩。")]
    [EditorProperty("侧边压暗", Description = "在封面边缘叠加渐暗效果。", Order = 0)]
    public partial bool ShowSideDim { get; set; }
}

[AutoJsonTypeName("omls.mediaProgress")]
[Bindable]
public partial class MediaProgressComponentSettings : MediaSettingsBase;
