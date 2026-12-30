using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;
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
public partial class ParallaxFeatureSettings : ManagedObject, IFeatureSettings
{
    private const double DefaultStrength = 100;
    private const double DefaultAttitudeStrength = 0;

    [ManagedProperty]
    [SchemaAnnotation("为 false 时继承场景 Background 的鼠标与姿态视差强度；为 true 时使用本特性独立的强度值。")]
    public partial bool OverrideStrength { get; set; }

    [ManagedProperty(DefaultValue = DefaultStrength, Coerce = nameof(CoerceStrength))]
    [SchemaAnnotation("图层独立的鼠标视差强度百分比（仅 OverrideStrength=true 时生效，0 禁用）。", Minimum = 0, Maximum = 200, Unit = "%")]
    public partial double Strength { get; set; }

    [ManagedProperty(DefaultValue = DefaultAttitudeStrength, Coerce = nameof(CoerceAttitudeStrength))]
    [SchemaAnnotation("图层独立的姿态视差强度百分比（仅 OverrideStrength=true 时生效，默认 0 禁用）。", Minimum = 0, Maximum = 200, Unit = "%")]
    public partial double AttitudeStrength { get; set; }

    private static double CoerceStrength(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 200) : DefaultStrength;

    private static double CoerceAttitudeStrength(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 200) : DefaultAttitudeStrength;
}
