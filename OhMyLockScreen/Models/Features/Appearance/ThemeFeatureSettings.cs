using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Models.Features.Appearance;

public partial class ThemeFeatureSettings : ManagedObject, IFeatureSettings
{
    [ManagedProperty(DefaultValue = ElementTheme.Default)]
    [SchemaAnnotation("覆盖当前节点及其子树继承的 UWP 元素主题（Default 继承上层，ScenePresenter 默认为 Dark）。")]
    [EditorProperty("主题", Description = "选择浅色、深色或继承上级的主题。", OptionsProvider = typeof(ThemesOptions))]
    public partial ElementTheme RequestedTheme { get; set; }
}
