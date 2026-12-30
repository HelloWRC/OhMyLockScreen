using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.Scripting;
using OhMyLockScreen.Shared.Attributes.Schema;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.ViewModels;

internal static class ManagedPropertyInput
{
    private const string DateFormat = "yyyy-MM-dd HH:mm:ss.FFFFFFFK";

    internal static string Format(object? value, Type valueType) => value switch
    {
        null => "",
        string text => text,
        DateTime date => date.ToString(DateFormat, CultureInfo.InvariantCulture),
        TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
        SolidColorBrush { Opacity: 1, Transform: null, RelativeTransform: null } solid =>
            ManagedPropertyFormatter.Format(solid.Color),
        Brush or IDictionary => FormatJson(value, valueType),
        _ => ManagedPropertyFormatter.Format(value)
    };

    private static string FormatJson(object value, Type type)
    {
        try
        {
            return JsonSerializer.Serialize(value, type, McpJsonOptionsFactory.GetOptions());
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            // 自定义画刷可能没有场景 JSON 表示，仍允许输入新值或清除覆盖。
            return "";
        }
    }

    internal static string Placeholder(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum) return "枚举成员名称";
        if (type == typeof(bool)) return "true 或 false";
        if (type == typeof(string)) return "文本，可留空";
        if (type == typeof(DateTime)) return "日期时间，如 2026-01-01 12:00:00";
        if (type == typeof(TimeSpan)) return "时长，如 01:30:00 或 2.00:00:00";
        if (type == typeof(Thickness)) return "1、2 或 4 个数值，如 8, 4, 8, 4（左、上、右、下）";
        if (type == typeof(CornerRadius)) return "1 或 4 个非负数，从左上角顺时针排列，如 8, 4, 8, 4";
        if (type == typeof(Color)) return "#RRGGBB 或 #AARRGGBB";
        if (typeof(Brush).IsAssignableFrom(type)) return "#RRGGBB、#AARRGGBB 或画刷 JSON";
        if (typeof(IDictionary).IsAssignableFrom(type)) return "JSON 对象，如 {}";
        if (type == typeof(double) || type == typeof(float) || type == typeof(decimal)) return "数值，如 0.8";
        return type.IsPrimitive ? "整数" : ManagedPropertyFormatter.TypeName(type);
    }

    internal static object? Parse(string text, ManagedProperty property)
    {
        var type = Nullable.GetUnderlyingType(property.ValueType) ?? property.ValueType;
        if (type == typeof(string)) return text;

        text = text.Trim();
        object? value;
        try
        {
            value = ParseValue(text, type, property.OwnerType);
        }
        catch (Exception error) when (error is FormatException or OverflowException or ArgumentException
            or JsonException or InvalidCastException or InvalidOperationException or NotSupportedException)
        {
            throw new FormatException($"请输入{Placeholder(type)}。", error);
        }

        if (value == null)
        {
            throw new FormatException("请使用空值开关设置 null。");
        }
        if (value is Dictionary<string, WallpaperEngineFileAsset> files &&
            files.Values.Any(asset => string.IsNullOrWhiteSpace(asset?.BlobId)))
        {
            throw new FormatException("每个文件都需要提供 BlobId。");
        }
        if (value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal)
        {
            ValidateNumber(Convert.ToDouble(value, CultureInfo.InvariantCulture), text, property);
        }
        return value;
    }

    private static object? ParseValue(string text, Type type, Type ownerType)
    {
        var culture = CultureInfo.InvariantCulture;
        if (type.IsEnum)
        {
            return Enum.IsDefined(type, text) ? Enum.Parse(type, text) : throw new FormatException();
        }
        if (type == typeof(DateTime))
        {
            return DateTime.ParseExact(text, [DateFormat, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mm", "yyyy-MM-dd"],
                culture, DateTimeStyles.RoundtripKind);
        }
        if (type == typeof(TimeSpan)) return TimeSpan.ParseExact(text, "c", culture);
        if (type == typeof(double)) return double.Parse(text, NumberStyles.Float, culture);
        if (type == typeof(float)) return float.Parse(text, NumberStyles.Float, culture);
        if (type == typeof(decimal)) return decimal.Parse(text, NumberStyles.Float, culture);
        if (type.IsPrimitive) return Convert.ChangeType(text, type, culture);

        if (type == typeof(Thickness) || type == typeof(CornerRadius))
        {
            var parts = new JsonArray();
            foreach (var part in text.Split(','))
            {
                var number = double.Parse(part, NumberStyles.Float, culture);
                if (!double.IsFinite(number) ||
                    number < 0 && (type == typeof(CornerRadius) || ownerType == typeof(BorderFeatureSettings)))
                {
                    throw new FormatException();
                }
                parts.Add(number);
            }
            return type == typeof(Thickness)
                ? ScriptObjectMapper.DeserializeThicknessNode(parts)
                : ScriptObjectMapper.DeserializeCornerRadiusNode(parts);
        }

        var options = McpJsonOptionsFactory.GetOptions();
        if (type == typeof(Color) || (type == typeof(Brush) || type == typeof(SolidColorBrush)) && text.StartsWith('#'))
        {
            var color = ScriptObjectMapper.DeserializeColorNode(JsonValue.Create(text)!, options);
            return type == typeof(Color) ? color : new SolidColorBrush(color);
        }
        return JsonSerializer.Deserialize(text, type, options);
    }

    private static void ValidateNumber(double number, string text, ManagedProperty property)
    {
        // 网格轨道的最大尺寸以 Infinity 表示不设上限，数值溢出不能当成显式输入。
        if (property.Declaration.DefaultValue is double.PositiveInfinity &&
            text.Equals("Infinity", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (!double.IsFinite(number))
        {
            throw new FormatException("请输入有限数值。");
        }
        if (property.Declaration.Coerce == null &&
            property.PropertyInfo.GetCustomAttribute<SchemaAnnotationAttribute>() is { } bounds)
        {
            if (number < bounds.Minimum)
                throw new FormatException(FormattableString.Invariant($"数值不能小于 {bounds.Minimum}。"));
            if (number > bounds.Maximum)
                throw new FormatException(FormattableString.Invariant($"数值不能大于 {bounds.Maximum}。"));
        }
    }
}
