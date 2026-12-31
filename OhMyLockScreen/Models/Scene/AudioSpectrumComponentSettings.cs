using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Models.Audio;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.audioSpectrum")]
[Bindable]
public partial class AudioSpectrumComponentSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty(DefaultValue = SpectrumDock.Bottom)]
    [SchemaAnnotation("频谱柱贴靠并向外生长的边。")]
    [EditorProperty("贴靠方向", Description = "选择频谱柱从哪一侧向外生长。", OptionsProvider = typeof(SpectrumDockOptions))]
    public partial SpectrumDock Dock { get; set; }

    [ManagedProperty(DefaultValue = SpectrumColorSource.MediaCover)]
    [EditorProperty("颜色来源", Description = "选择媒体封面主题色或前景画刷。", OptionsProvider = typeof(SpectrumColorSourceOptions))]
    public partial SpectrumColorSource ColorSource { get; set; }

    [ManagedProperty(DefaultValue = 64)]
    [SchemaAnnotation("频谱柱数量。", Minimum = 8, Maximum = 256)]
    [EditorProperty("柱数", Description = "设置频谱柱的数量。")]
    public partial int BarCount { get; set; }

    [ManagedProperty(DefaultValue = 2d)]
    [SchemaAnnotation("相邻频谱柱间距。", Minimum = 0, Maximum = 20, Unit = "DIP")]
    [EditorProperty("间距", Description = "调整相邻频谱柱之间的空隙。")]
    [NumberEditor(Step = 0.5, DragPrecision = 1)]
    public partial double Gap { get; set; }

    [ManagedProperty(DefaultValue = 1d)]
    [SchemaAnnotation("频谱响应灵敏度乘数。", Minimum = 0.1, Maximum = 5)]
    [EditorProperty("灵敏度", Description = "数值越大，频谱柱对声音的响应越明显。")]
    [NumberEditor(Step = 0.1, DragPrecision = 1)]
    public partial double Sensitivity { get; set; }
}
