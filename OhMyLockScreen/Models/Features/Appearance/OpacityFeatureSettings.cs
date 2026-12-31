using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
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
    [EditorProperty("不透明度", Description = "调整可见程度，0% 为完全透明。")]
    [NumberEditor(Multiplier = 100, Unit = "%", Precision = 1)]
    public partial double Opacity { get; set; }

    [ManagedProperty(DefaultValue = DefaultBlendMode, Coerce = nameof(CoerceBlendMode))]
    [SchemaAnnotation("该节点编组与后方已渲染内容之间的 Composition 硬件混合模式。")]
    [EditorProperty("混合方式", Description = "选择当前内容与下方画面的混合方式。", OptionsProvider = typeof(BlendModesOptions))]
    public partial OpacityBlendMode BlendMode { get; set; }

    private static double CoerceOpacity(double value) => OpacityEffectHelper.SanitizeOpacity(value, DefaultOpacity);

    private static OpacityBlendMode CoerceBlendMode(OpacityBlendMode value) => OpacityEffectHelper.SanitizeBlendMode(value);
}
