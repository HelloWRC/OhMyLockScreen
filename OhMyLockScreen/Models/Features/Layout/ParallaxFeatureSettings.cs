using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;

namespace OhMyLockScreen.Models.Features.Layout;

[AutoJsonTypeName("omls.features.layout.parallax")]
public partial class ParallaxFeatureSettings : ObservableObject, IFeatureSettings
{
    private const double DefaultStrength = 100;

    [ObservableProperty]
    [property: SchemaAnnotation("为 false 时继承场景 Background.ParallaxStrength；为 true 时使用本特性独立的 Strength 值。")]
    private bool _overrideStrength;

    private double _strength = DefaultStrength;

    [SchemaAnnotation("图层独立的视差强度百分比（仅 OverrideStrength=true 时生效，0 禁用）。", Minimum = 0, Maximum = 200, Unit = "%")]
    public double Strength
    {
        get => _strength;
        set => SetProperty(ref _strength, double.IsFinite(value)
            ? Math.Clamp(value, 0, 200)
            : DefaultStrength);
    }
}
