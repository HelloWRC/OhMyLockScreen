using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;

namespace OhMyLockScreen.Models.Features.Appearance;

[AutoJsonTypeName("omls.features.appearance.font")]
public partial class FontFeatureSettings : ObservableObject, IFeatureSettings
{
    [ObservableProperty]
    [property: SchemaAnnotation("字体家族名称；留空时恢复继承父级或系统默认字体，可用 omls.getFontFamilies() 查询可用字体。")]
    private string _fontFamilyName = "";

    [ObservableProperty]
    [property: SchemaAnnotation("OpenType 字重数值（如 400=Regular、500=Medium、600=SemiBold、700=Bold）。", Minimum = 100, Maximum = 900)]
    private ushort _fontWeight = 400;
}
