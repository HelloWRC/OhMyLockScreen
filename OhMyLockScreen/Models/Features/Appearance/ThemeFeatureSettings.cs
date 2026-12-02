using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Models.Features.Appearance;

public partial class ThemeFeatureSettings : ObservableObject, IFeatureSettings
{
    [ObservableProperty]
    [property: SchemaAnnotation("覆盖当前节点及其子树继承的 UWP 元素主题（Default 继承上层，ScenePresenter 默认为 Dark）。")]
    private ElementTheme _requestedTheme = ElementTheme.Default;
}
