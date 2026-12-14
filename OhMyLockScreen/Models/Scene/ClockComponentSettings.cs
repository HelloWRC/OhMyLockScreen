using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.clock")]
public partial class ClockComponentSettings : ObservableObject, IComponentSettings
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMinuteSeparator), nameof(ShowSecondSeparator))]
    private bool _showHours = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMinuteSeparator), nameof(ShowSecondSeparator))]
    private bool _showMinutes = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSecondSeparator))]
    private bool _showSeconds;
    [ObservableProperty]
    [property: SchemaAnnotation("为 true 时时钟冒号分隔符按秒交替闪烁。")]
    private bool _flashSeparator;
    [ObservableProperty]
    [property: SchemaAnnotation("为 true 时按 TimeZoneId 指定的时区显示时间；为 false 时跟随系统时区。")]
    private bool _useCustomTimeZone;
    [ObservableProperty]
    [property: SchemaAnnotation("自定义时区标识符（支持 Windows 或 IANA 时区 ID），仅在 UseCustomTimeZone 为 true 时生效。")]
    private string _timeZoneId = "";

    [JsonIgnore]
    public bool ShowMinuteSeparator => ShowHours && ShowMinutes;

    [JsonIgnore]
    public bool ShowSecondSeparator => (ShowHours || ShowMinutes) && ShowSeconds;
}
