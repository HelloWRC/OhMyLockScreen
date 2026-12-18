using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Shared.Models.Audio;

public enum SpectrumDock
{
    Top,
    Bottom,
    Left,
    Right
}

public enum SpectrumColorSource
{
    [SchemaAnnotation("从当前播放媒体的封面提取主题色；无有效媒体时回退至默认主题色。")]
    MediaCover,
    [SchemaAnnotation("直接使用组件的前景（Foreground）画刷着色。")]
    Foreground
}
