using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Core.Attributes.Serialization;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.text")]
public partial class TextComponentSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty(DefaultValue = "Hello, OhMyLockScreen!")]
    [EditorProperty("文本", Description = "支持输入多行文字。", Template = "Multiline")]
    public partial string Text { get; set; }
}
