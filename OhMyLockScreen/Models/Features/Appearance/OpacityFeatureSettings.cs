using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Controls.UI;

namespace OhMyLockScreen.Models.Features.Appearance;

[AutoJsonTypeName("omls.features.appearance.opacity")]
public partial class OpacityFeatureSettings : ManagedObject, IFeatureSettings
{
    public const double DefaultOpacity = 1.0;
    public const OpacityBlendMode DefaultBlendMode = OpacityBlendMode.Normal;

    [ManagedProperty(DefaultValue = DefaultOpacity, Coerce = nameof(CoerceOpacity))]
    [SchemaAnnotation("整组编组合成不透明度（0 完全透明，1 完全不透明）。", Minimum = 0, Maximum = 1)]
    public partial double Opacity { get; set; }

    [ManagedProperty(DefaultValue = DefaultBlendMode, Coerce = nameof(CoerceBlendMode))]
    [SchemaAnnotation("该节点编组与后方已渲染内容之间的 Composition 硬件混合模式。")]
    public partial OpacityBlendMode BlendMode { get; set; }

    private static double CoerceOpacity(double value) => OpacityEffectHelper.SanitizeOpacity(value, DefaultOpacity);

    private static OpacityBlendMode CoerceBlendMode(OpacityBlendMode value) => OpacityEffectHelper.SanitizeBlendMode(value);
}
