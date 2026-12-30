using System.Collections;
using System.Globalization;
using System.Text.Json;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Helpers.UI;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.ViewModels;

internal static class ManagedPropertyFormatter
{
    private static readonly Dictionary<Type, string> Aliases = new()
    {
        [typeof(bool)] = "bool",
        [typeof(byte)] = "byte",
        [typeof(sbyte)] = "sbyte",
        [typeof(short)] = "short",
        [typeof(ushort)] = "ushort",
        [typeof(int)] = "int",
        [typeof(uint)] = "uint",
        [typeof(long)] = "long",
        [typeof(ulong)] = "ulong",
        [typeof(nint)] = "nint",
        [typeof(nuint)] = "nuint",
        [typeof(float)] = "float",
        [typeof(double)] = "double",
        [typeof(decimal)] = "decimal",
        [typeof(char)] = "char",
        [typeof(string)] = "string",
        [typeof(object)] = "object",
        [typeof(void)] = "void"
    };

    internal static string Format(object? value) => value switch
    {
        null => "null",
        "" => "\"\"",
        string text => text,
        bool flag => flag ? "true" : "false",
        Enum item => item.ToString(),
        Color color => color.A == 255
            ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}",
        Brush brush => FormatBrush(brush),
        Thickness t => FormattableString.Invariant($"{t.Left}, {t.Top}, {t.Right}, {t.Bottom}"),
        CornerRadius r => FormattableString.Invariant($"{r.TopLeft}, {r.TopRight}, {r.BottomRight}, {r.BottomLeft}"),
        DateTime date => date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateTimeOffset date => date.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
        decimal number => number.ToString("G29", CultureInfo.InvariantCulture),
        Dictionary<string, JsonElement> properties => JsonSerializer.Serialize(properties),
        Dictionary<string, WallpaperEngineFileAsset> files => JsonSerializer.Serialize(files),
        ICollection items when value.GetType().Assembly == typeof(object).Assembly => $"{items.Count} 项",
        _ when value.GetType().IsPrimitive || value is Half or Int128 or UInt128 or TimeSpan or Guid =>
            Convert.ToString(value, CultureInfo.InvariantCulture)!,
        // 未知插件对象的 ToString 或枚举器可能运行自定义逻辑。
        _ => TypeName(value.GetType())
    };

    internal static string TypeName(Type type)
    {
        if (Aliases.TryGetValue(type, out var alias))
        {
            return alias;
        }

        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return TypeName(underlying) + "?";
        }

        if (type.IsArray)
        {
            return $"{TypeName(type.GetElementType()!)}[{new string(',', type.GetArrayRank() - 1)}]";
        }

        return type.IsGenericType
            ? $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>"
            : type.Name;
    }

    internal static string DefaultValue(ManagedProperty property)
    {
        if (property.Declaration.DefaultValueFactory is { } factory)
        {
            return $"{factory}()";
        }

        // 特性实例无法区分显式 null 与未指定默认值。
        if (property.Declaration.DefaultValue == null && !property.PropertyInfo.CustomAttributes.Any(attribute =>
                attribute.AttributeType == typeof(ManagedPropertyAttribute) &&
                attribute.NamedArguments.Any(argument => argument.MemberName == nameof(ManagedPropertyAttribute.DefaultValue))))
        {
            return $"default({TypeName(property.ValueType)})";
        }

        return Format(property.Declaration.DefaultValue);
    }

    private static string FormatBrush(Brush brush)
    {
        var summary = BrushEditorOperations.FormatSummary(brush);
        if (BrushEditorOperations.Stops(brush) is { } stops)
        {
            summary += $"（{stops.Count} 个色标）";
        }
        else if (brush is AcrylicBrush acrylic)
        {
            summary += $" {Format(acrylic.TintColor)}";
        }

        return brush.Opacity == 1 ? summary : FormattableString.Invariant($"{summary} × {brush.Opacity}");
    }
}
