using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;

namespace OhMyLockScreen.Models.Features.Appearance;

[AutoJsonTypeName("omls.features.appearance.font")]
public partial class FontFeatureSettings : ManagedObject, IFeatureSettings
{
    [ManagedProperty(DefaultValue = "")]
    [SchemaAnnotation("字体家族名称；留空时恢复继承父级或系统默认字体，可用 omls.getFontFamilies() 查询可用字体。")]
    [EditorProperty("字体", Description = "选择系统字体，或继承上级字体。", Template = "Font")]
    public partial string FontFamilyName { get; set; }

    [ManagedProperty(DefaultValue = (ushort)400)]
    [SchemaAnnotation("OpenType 字重数值（如 400=Regular、500=Medium、600=SemiBold、700=Bold）。", Minimum = 100, Maximum = 900)]
    [EditorProperty("字重", Description = "调整文字笔画的粗细。", OptionsProvider = typeof(FontWeightsOptions))]
    public partial ushort FontWeight { get; set; }
}
