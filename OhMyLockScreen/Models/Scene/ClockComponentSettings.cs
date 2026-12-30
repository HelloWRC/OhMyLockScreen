using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.clock")]
public partial class ClockComponentSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty(DefaultValue = true, Notify = new[] { nameof(ShowMinuteSeparator), nameof(ShowSecondSeparator) })]
    public partial bool ShowHours { get; set; }

    [ManagedProperty(DefaultValue = true, Notify = new[] { nameof(ShowMinuteSeparator), nameof(ShowSecondSeparator) })]
    public partial bool ShowMinutes { get; set; }

    [ManagedProperty(Notify = new[] { nameof(ShowSecondSeparator) })]
    public partial bool ShowSeconds { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("为 true 时时钟冒号分隔符按秒交替闪烁。")]
    public partial bool FlashSeparator { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("为 true 时按 TimeZoneId 指定的时区显示时间；为 false 时跟随系统时区。")]
    public partial bool UseCustomTimeZone { get; set; }

    [ManagedProperty(DefaultValue = "")]
    [SchemaAnnotation("自定义时区标识符（支持 Windows 或 IANA 时区 ID），仅在 UseCustomTimeZone 为 true 时生效。")]
    public partial string TimeZoneId { get; set; }

    [JsonIgnore]
    public bool ShowMinuteSeparator => ShowHours && ShowMinutes;

    [JsonIgnore]
    public bool ShowSecondSeparator => (ShowHours || ShowMinutes) && ShowSeconds;
}
