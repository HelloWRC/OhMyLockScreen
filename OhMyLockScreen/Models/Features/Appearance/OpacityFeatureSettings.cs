using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using OhMyLockScreen.Shared.Controls.UI;

namespace OhMyLockScreen.Models.Features.Appearance;

[AutoJsonTypeName("omls.features.appearance.opacity")]
public partial class OpacityFeatureSettings : ObservableObject, IFeatureSettings
{
    public const double DefaultOpacity = 1.0;
    public const OpacityBlendMode DefaultBlendMode = OpacityBlendMode.Normal;

    private double _opacity = DefaultOpacity;
    private OpacityBlendMode _blendMode = DefaultBlendMode;

    [SchemaAnnotation("整组编组合成不透明度（0 完全透明，1 完全不透明）。", Minimum = 0, Maximum = 1)]
    public double Opacity
    {
        get => _opacity;
        set => SetProperty(ref _opacity, OpacityEffectHelper.SanitizeOpacity(value, DefaultOpacity));
    }

    [SchemaAnnotation("该节点编组与后方已渲染内容之间的 Composition 硬件混合模式。")]
    public OpacityBlendMode BlendMode
    {
        get => _blendMode;
        set => SetProperty(ref _blendMode, OpacityEffectHelper.SanitizeBlendMode(value));
    }
}
