using OhMyLockScreen.Core.Properties;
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
    public partial SpectrumDock Dock { get; set; }

    [ManagedProperty(DefaultValue = SpectrumColorSource.MediaCover)]
    public partial SpectrumColorSource ColorSource { get; set; }

    [ManagedProperty(DefaultValue = 64)]
    [SchemaAnnotation("频谱柱数量。", Minimum = 8, Maximum = 256)]
    public partial int BarCount { get; set; }

    [ManagedProperty(DefaultValue = 2d)]
    [SchemaAnnotation("相邻频谱柱间距。", Minimum = 0, Maximum = 20, Unit = "DIP")]
    public partial double Gap { get; set; }

    [ManagedProperty(DefaultValue = 1d)]
    [SchemaAnnotation("频谱响应灵敏度乘数。", Minimum = 0.1, Maximum = 5)]
    public partial double Sensitivity { get; set; }
}
