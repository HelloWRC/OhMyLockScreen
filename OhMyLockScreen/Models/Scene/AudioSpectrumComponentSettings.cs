using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using OhMyLockScreen.Shared.Models.Audio;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.audioSpectrum")]
[Bindable]
public partial class AudioSpectrumComponentSettings : ObservableObject, IComponentSettings
{
    [ObservableProperty]
    [property: SchemaAnnotation("频谱柱贴靠并向外生长的边。")]
    private SpectrumDock _dock = SpectrumDock.Bottom;
    [ObservableProperty]
    private SpectrumColorSource _colorSource = SpectrumColorSource.MediaCover;
    [ObservableProperty]
    [property: SchemaAnnotation("频谱柱数量。", Minimum = 8, Maximum = 256)]
    private int _barCount = 64;
    [ObservableProperty]
    [property: SchemaAnnotation("相邻频谱柱间距。", Minimum = 0, Maximum = 20, Unit = "DIP")]
    private double _gap = 2;
    [ObservableProperty]
    [property: SchemaAnnotation("频谱响应灵敏度乘数。", Minimum = 0.1, Maximum = 5)]
    private double _sensitivity = 1;
}
