using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Shared.Abstractions.Controls;

namespace OhMyLockScreen.Controls.Editor;

public abstract class LayoutSettingsControlBase : FeatureSettingsControlBase<LayoutFeatureSettings>;
public abstract class TransformSettingsControlBase : FeatureSettingsControlBase<TransformSettingsBase>;
public abstract class ParallaxSettingsControlBase : FeatureSettingsControlBase<ParallaxFeatureSettings>;
public abstract class StrokeSettingsControlBase : FeatureSettingsControlBase<StrokeFeatureSettings>;
public abstract class ShadowSettingsControlBase : FeatureSettingsControlBase<ShadowFeatureSettings>;
public abstract class OpacitySettingsControlBase : FeatureSettingsControlBase<OpacityFeatureSettings>;
