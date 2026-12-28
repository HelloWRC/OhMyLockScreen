using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;

namespace OhMyLockScreen.Models.Features.Layout;

[AutoJsonTypeName(Parallax3DFeatureSettings.FeatureId)]
public sealed class Parallax3DFeatureSettings : ParallaxFeatureSettings
{
    public const string FeatureId = "omls.features.layout.parallax3d";
}

[AutoJsonTypeName("omls.features.layout.parallax")]
public partial class ParallaxFeatureSettings : ObservableObject, IFeatureSettings
{
    private const double DefaultStrength = 100;
    private const double DefaultAttitudeStrength = 0;

    [ObservableProperty]
    [property: SchemaAnnotation("为 false 时继承场景 Background 的鼠标与姿态视差强度；为 true 时使用本特性独立的强度值。")]
    private bool _overrideStrength;

    private double _strength = DefaultStrength;
    private double _attitudeStrength = DefaultAttitudeStrength;

    [SchemaAnnotation("图层独立的鼠标视差强度百分比（仅 OverrideStrength=true 时生效，0 禁用）。", Minimum = 0, Maximum = 200, Unit = "%")]
    public double Strength
    {
        get => _strength;
        set => SetProperty(ref _strength, double.IsFinite(value)
            ? Math.Clamp(value, 0, 200)
            : DefaultStrength);
    }

    [SchemaAnnotation("图层独立的姿态视差强度百分比（仅 OverrideStrength=true 时生效，默认 0 禁用）。", Minimum = 0, Maximum = 200, Unit = "%")]
    public double AttitudeStrength
    {
        get => _attitudeStrength;
        set => SetProperty(ref _attitudeStrength, double.IsFinite(value)
            ? Math.Clamp(value, 0, 200)
            : DefaultAttitudeStrength);
    }
}
