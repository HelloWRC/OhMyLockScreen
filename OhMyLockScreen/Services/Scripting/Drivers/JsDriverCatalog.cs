using System.Collections.Frozen;
using System.Text;
using Acornima.Ast;
using Jint;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using OhMyLockScreen.Shared.Extensions.Scripting;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Services.Scripting.Drivers;

internal sealed class JsDriverCatalog
{
    private static readonly (string Declaration, string Function)[] Helpers =
    [
        ("clamp(value: number, min: number, max: number): number",
            "function clamp(value, min, max) { return Math.max(min, Math.min(max, value)); }"),
        ("lerp(start: number, end: number, t: number): number",
            "function lerp(start, end, t) { return start + (end - start) * t; }"),
        ("map(value: number, fromMin: number, fromMax: number, toMin: number, toMax: number): number",
            """
            function map(value, fromMin, fromMax, toMin, toMax) {
                if (fromMin === fromMax) throw new RangeError("输入范围不能为零。");
                return lerp(toMin, toMax, (value - fromMin) / (fromMax - fromMin));
            }
            """),
        ("easeIn(t: number): number", "function easeIn(t) { return t * t; }"),
        ("easeOut(t: number): number", "function easeOut(t) { return t * (2 - t); }"),
        ("easeInOut(t: number): number",
            "function easeInOut(t) { return t < 0.5 ? 2 * t * t : 1 - 2 * (1 - t) * (1 - t); }"),
        ("rgba(r: number, g: number, b: number, a?: number): Color",
            """
            function rgba(r, g, b, a = 255) {
                const channel = n => Math.round(clamp(n, 0, 255));
                return Color(channel(r), channel(g), channel(b), channel(a));
            }
            """),
        ("mixColor(start: Color, end: Color, t: number): Color",
            """
            function mixColor(start, end, t) {
                return rgba(lerp(start.r, end.r, t), lerp(start.g, end.g, t),
                            lerp(start.b, end.b, t), lerp(start.a, end.a, t));
            }
            """),
        ("hexColor(hex: string): Color",
            """
            function hexColor(hex) {
                if (!/^#(?:[0-9a-f]{6}|[0-9a-f]{8})$/i.test(hex)) throw new TypeError("需要 #RRGGBB 或 #AARRGGBB。");
                const n = parseInt(hex.slice(1), 16);
                return Color(n >> 16 & 255, n >> 8 & 255, n & 255, hex.length === 9 ? n >>> 24 : 255);
            }
            """)
    ];

    private readonly string _declarations;

    public JsDriverCatalog(IEnumerable<JsDriverSourceRegistration> sources, IEnumerable<IJsDriverTransform> transforms,
        IEnumerable<IJsDriverConverter> converters, ILogger<JsDriverCatalog> logger)
    {
        var names = new HashSet<string>(StringComparer.Ordinal)
        {
            "useValue", "undefined", "null", "true", "false", "arguments", "eval", "NaN", "Infinity",
            "Object", "Function", "Array", "Boolean", "String", "Number", "Date", "Math", "JSON",
            "Promise", "Set", "Map", "Symbol", "Error", "TypeError", "RangeError", "globalThis", "__proto__"
        };
        foreach (var helper in Helpers)
        {
            names.Add(helper.Declaration.Split('(')[0]);
        }

        bool Reserve(string name)
        {
            if (IsIdentifier(name) && names.Add(name))
            {
                return true;
            }

            logger.LogWarning("忽略无效或重复的 JS 驱动器注册 {Name}", name);
            return false;
        }

        var map = new Dictionary<Type, IJsDriverConverter>();
        var library = new StringBuilder();
        var declarations = new StringBuilder();
        foreach (var converter in JsDriverValues.BuiltIns().Concat(converters))
        {
            if (map.ContainsKey(converter.ValueType) ||
                converter.Members.Any(p => !IsIdentifier(p.Name) || p.Name == "__proto__") ||
                !Reserve(converter.Name))
            {
                continue;
            }

            var parameters = converter.Members.Select((_, i) => $"p{i}").ToArray();
            var fields = converter.Members.Select((member, i) => $"{member.Name}: p{i}");
            for (var i = 0; i < parameters.Length; i++)
            {
                if (DefaultValue(converter, i) is { } value)
                {
                    parameters[i] += $" = {value}";
                }
            }

            var function = $"function {converter.Name}({string.Join(", ", parameters)}) {{ return {{ {string.Join(", ", fields)} }}; }}";
            try
            {
                // 单个插件声明有误时，其他来源和构造函数仍应可用。
                Engine.PrepareScript(function, strict: true);
            }
            catch (ScriptPreparationException)
            {
                logger.LogWarning("忽略无效的 JS 构造函数 {Name}", converter.Name);
                continue;
            }

            library.AppendLine(function);
            map.Add(converter.ValueType, converter);
        }
        Converters = map.ToFrozenDictionary();
        Sources = sources.Where(s => s.Name.StartsWith("use", StringComparison.Ordinal) && Reserve(s.Name)).ToArray();
        Transforms = transforms.Where(t => Reserve(t.Name) && t.Parameters.All(p => IsIdentifier(p.Name))).ToArray();

        foreach (var converter in map.Values)
        {
            var signature = string.Join(", ", converter.Members.Select((member, i) =>
                $"{member.Name}{(DefaultValue(converter, i) == null ? "" : "?")}: {TypeName(member.Type)}"));
            declarations.AppendLine($"interface {converter.Name} {{");
            foreach (var p in converter.Members)
            {
                declarations.AppendLine($"    {p.Name}: {TypeName(p.Type)};");
            }

            declarations.AppendLine("}");
            declarations.AppendLine($"declare const {converter.Name}: {{ new ({signature}): {converter.Name}; ({signature}): {converter.Name} }};");
        }

        foreach (var helper in Helpers)
        {
            library.AppendLine(helper.Function);
            declarations.AppendLine($"declare function {helper.Declaration};");
        }

        foreach (var source in Sources)
        {
            Describe(source.Description);
            declarations.AppendLine($"declare function {source.Name}(): () => {TypeName(source.ValueType)};");
        }

        foreach (var transform in Transforms)
        {
            Describe(transform.Description);
            var parameters = string.Join(", ", transform.Parameters.Select(p => $"{p.Name}: {TypeName(p.Type)}"));
            declarations.AppendLine($"declare function {transform.Name}({parameters}): {TypeName(transform.ReturnType)};");
        }

        Library = Engine.PrepareScript(library.ToString(), "drivers.js", strict: true);
        _declarations = declarations.ToString();

        void Describe(string? description)
        {
            if (!string.IsNullOrWhiteSpace(description))
            {
                declarations.AppendLine($"/** {description.Replace("*/", "* /")} */");
            }
        }
    }

    public Prepared<Script> Library
    {
        get;
    }
    public IReadOnlyList<JsDriverSourceRegistration> Sources
    {
        get;
    }
    public IReadOnlyList<IJsDriverTransform> Transforms
    {
        get;
    }
    public FrozenDictionary<Type, IJsDriverConverter> Converters
    {
        get;
    }

    public string GetDeclarations(ManagedProperty property) =>
        _declarations + "/** 当前属性的基础值。仅可在初始化时声明。 */\n" +
        $"declare function useValue(): () => {TypeName(property)};\n";

    public string TypeName(ManagedProperty property)
    {
        var type = TypeName(property.ValueType);
        return property.AllowsNull && !property.ValueType.IsValueType ? type + " | null" : type;
    }

    public string TypeName(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner)
        {
            return TypeName(inner) + " | null";
        }

        if (type == typeof(string))
        {
            return "string";
        }

        if (type == typeof(bool))
        {
            return "boolean";
        }

        if (type == typeof(double[]))
        {
            return "number[]";
        }

        if (type == typeof(Brush))
        {
            return "SolidColorBrush | { $type: string, Opacity?: number }";
        }

        if (type == typeof(Dictionary<string, System.Text.Json.JsonElement>))
        {
            return "Record<string, unknown>";
        }

        if (type == typeof(Dictionary<string, WallpaperEngineFileAsset>))
        {
            return "Record<string, { BlobId: string, FileName: string | null }>";
        }

        if (type.IsEnum)
        {
            return string.Join(" | ", Enum.GetNames(type).Select(name => $"'{name}'"));
        }

        if (type == typeof(TimeSpan) || type == typeof(DateTimeOffset) || type == typeof(DateTime)
            || Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal)
        {
            return "number";
        }

        return Converters.TryGetValue(type, out var converter) ? converter.Name : "unknown";
    }

    private static string? DefaultValue(IJsDriverConverter converter, int index) => (converter.Name, index) switch
    {
        ("Color", 3) => "255",
        ("SolidColorBrush", 1) => "1",
        ("Thickness" or "CornerRadius", > 0) => "p0",
        _ => null
    };

    private static bool IsIdentifier(string name) => !string.IsNullOrEmpty(name) &&
        !char.IsAsciiDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '$');
}
