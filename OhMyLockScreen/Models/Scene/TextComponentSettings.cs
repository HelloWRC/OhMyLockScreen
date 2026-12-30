using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Core.Attributes.Serialization;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.text")]
public partial class TextComponentSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty(DefaultValue = "Hello, OhMyLockScreen!")]
    public partial string Text { get; set; }
}
