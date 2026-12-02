using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Shared.Models.FeatureHost;

public partial class FeatureInfo : SettingsWithClientSettingsBase<IFeatureSettings>
{
    [ObservableProperty] private string _id = "";

    [ObservableProperty]
    [property: SchemaAnnotation("为 false 时跳过挂载该特性而不清除 Settings 配置，并在编辑器面板保持半透明可交互状态。")]
    private bool _isEnabled = true;
}