#if !AUDIO_HOST
using OhMyLockScreen.Shared.Attributes.Schema;
#endif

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
#if !AUDIO_HOST
    [SchemaAnnotation("从当前播放媒体的封面提取主题色；无有效媒体时回退至默认主题色。")]
#endif
    MediaCover,
#if !AUDIO_HOST
    [SchemaAnnotation("直接使用组件的前景（Foreground）画刷着色。")]
#endif
    Foreground
}

/// <summary>单边幅度平方谱；发布后不再修改底层数据，不包含视图资源。</summary>
public sealed record AudioSpectrumSnapshot
{
    public static AudioSpectrumSnapshot Unavailable { get; } = new();
    public bool IsAvailable
    {
        get; init;
    }
    public ReadOnlyMemory<float> Power
    {
        get; init;
    }
    public int SampleRate
    {
        get; init;
    }
    public DateTimeOffset Timestamp
    {
        get; init;
    }
}
