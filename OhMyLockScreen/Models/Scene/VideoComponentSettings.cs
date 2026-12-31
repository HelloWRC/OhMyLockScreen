using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using Windows.UI.Xaml.Data;
using Stretch = Windows.UI.Xaml.Media.Stretch;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.video")]
[Bindable]
public partial class VideoComponentSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty]
    [SchemaAnnotation("视频文件在当前场景中的 SHA-256 Blob ID。", Pattern = "^[0-9a-f]{64}$")]
    [EditorProperty(Hidden = true)]
    public partial string? BlobId { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("视频文件的原始文件名，仅用于编辑器界面展示。")]
    [EditorProperty(Hidden = true)]
    public partial string? FileName { get; set; }

    [ManagedProperty(DefaultValue = Stretch.UniformToFill)]
    [SchemaAnnotation("视频内容在组件区域内的缩放模式（None、Fill、Uniform、UniformToFill）。")]
    [EditorProperty("缩放模式", Description = "选择内容如何适应可用空间。", OptionsProvider = typeof(StretchOptions))]
    public partial Stretch Stretch { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("是否播放视频音频轨道，默认关闭。")]
    [EditorProperty("启用声音", Description = "播放视频中的声音。")]
    public partial bool EnableSound { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("是否仅播放一次；结束后停留在最后一帧。")]
    [EditorProperty("仅播放一次", Description = "视频播完后停在最后一帧。")]
    public partial bool PlayOnce { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("是否与当前场景的动态视频背景共享播放时钟及播放/暂停状态；当背景不是视频时自动回退为独立播放。")]
    [EditorProperty("与背景同步时钟", Description = "跟随视频背景的播放进度和暂停状态，没有视频背景时独立播放。")]
    public partial bool SyncWithBackgroundClock { get; set; }
}
