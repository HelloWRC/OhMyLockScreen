using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.clock")]
public partial class ClockComponentSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty(DefaultValue = true, Notify = new[] { nameof(ShowMinuteSeparator), nameof(ShowSecondSeparator) })]
    [EditorProperty("显示小时", Description = "在时钟中显示小时。")]
    public partial bool ShowHours { get; set; }

    [ManagedProperty(DefaultValue = true, Notify = new[] { nameof(ShowMinuteSeparator), nameof(ShowSecondSeparator) })]
    [EditorProperty("显示分钟", Description = "在时钟中显示分钟。")]
    public partial bool ShowMinutes { get; set; }

    [ManagedProperty(Notify = new[] { nameof(ShowSecondSeparator) })]
    [EditorProperty("显示秒数", Description = "在时钟中显示秒数。")]
    public partial bool ShowSeconds { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("为 true 时时钟冒号分隔符按秒交替闪烁。")]
    [EditorProperty("分隔符闪烁", Description = "让时钟的冒号每秒交替闪烁。")]
    public partial bool FlashSeparator { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("为 true 时按 TimeZoneId 指定的时区显示时间；为 false 时跟随系统时区。")]
    [EditorProperty("自定义时区", Description = "关闭时使用系统时区。")]
    public partial bool UseCustomTimeZone { get; set; }

    [ManagedProperty(DefaultValue = "")]
    [SchemaAnnotation("自定义时区标识符（支持 Windows 或 IANA 时区 ID），仅在 UseCustomTimeZone 为 true 时生效。")]
    [EditorProperty("时区", Description = "选择用于显示时间和日期的时区。")]
    [EditorVisibleWhen(nameof(UseCustomTimeZone), true)]
    public partial string TimeZoneId { get; set; }

    [JsonIgnore]
    public bool ShowMinuteSeparator => ShowHours && ShowMinutes;

    [JsonIgnore]
    public bool ShowSecondSeparator => (ShowHours || ShowMinutes) && ShowSeconds;
}
