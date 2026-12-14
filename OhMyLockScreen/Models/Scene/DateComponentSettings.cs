using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.date")]
public partial class DateComponentSettings : ObservableObject, IComponentSettings
{
    [ObservableProperty]
    [property: SchemaAnnotation("为 true 时按 TimeZoneId 指定的时区显示日期；为 false 时跟随系统时区。")]
    private bool _useCustomTimeZone;
    [ObservableProperty]
    [property: SchemaAnnotation("自定义时区标识符（支持 Windows 或 IANA 时区 ID），仅在 UseCustomTimeZone 为 true 时生效。")]
    private string _timeZoneId = "";
}
