using System.Globalization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.date")]
public partial class DateComponentSettings : ManagedObject, IComponentSettings
{
    public const string DefaultFormat = "yyyy年M月d日 dddd";
    private static readonly CultureInfo DefaultCulture = CultureInfo.GetCultureInfo("zh-CN");

    [ManagedProperty(DefaultValue = DefaultFormat)]
    [SchemaAnnotation("日期格式化字符串（遵循 .NET DateTimeOffset 标准或自定义格式），留空或无效时回退为默认格式 yyyy年M月d日 dddd。")]
    public partial string Format { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("为 true 时按 TimeZoneId 指定的时区显示日期；为 false 时跟随系统时区。")]
    public partial bool UseCustomTimeZone { get; set; }

    [ManagedProperty(DefaultValue = "")]
    [SchemaAnnotation("自定义时区标识符（支持 Windows 或 IANA 时区 ID），仅在 UseCustomTimeZone 为 true 时生效。")]
    public partial string TimeZoneId { get; set; }

    public static bool IsValidFormat(string? format, IFormatProvider? formatProvider = null) =>
        TryFormatDate(DateTimeOffset.UnixEpoch, format, formatProvider ?? DefaultCulture, out _);

    public static bool TryFormatDate(
        DateTimeOffset value,
        string? format,
        IFormatProvider? formatProvider,
        out string formatted)
    {
        var provider = formatProvider ?? DefaultCulture;
        if (string.IsNullOrWhiteSpace(format))
        {
            formatted = value.ToString(DefaultFormat, provider);
            return true;
        }

        try
        {
            formatted = value.ToString(format, provider);
            return true;
        }
        catch (FormatException)
        {
            formatted = value.ToString(DefaultFormat, provider);
            return false;
        }
    }
}
