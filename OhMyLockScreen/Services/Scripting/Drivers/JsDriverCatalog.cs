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
    private static readonly (string Name, string Sample, string Description)[] Waves =
    [
        ("useSin", "(1 + Math.sin(2 * Math.PI * t)) / 2", "正弦波，默认从中点上升。"),
        ("useCos", "(1 + Math.cos(2 * Math.PI * t)) / 2", "余弦波，默认从最大值下降。"),
        ("useTriangle", "1 - Math.abs(2 * t - 1)", "三角波，从最小值匀速上升，再匀速回落。"),
        ("useSawtooth", "t", "锯齿波，从最小值匀速上升，周期结束时回到起点。"),
        ("useSquare", "t < 0.5 ? 1 : 0", "方波，前半周期取最大值，后半周期取最小值。")
    ];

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
            "useFrameTime", "useSceneTime", "useLinear",
            "useValue", "undefined", "null", "true", "false", "arguments", "eval", "NaN", "Infinity",
            "Object", "Function", "Array", "Boolean", "String", "Number", "Date", "Math", "JSON",
            "Promise", "Set", "Map", "Symbol", "Error", "TypeError", "RangeError", "globalThis", "__proto__"
        };
        foreach (var wave in Waves)
        {
            names.Add(wave.Name);
        }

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

        AppendAnimationDrivers(library, declarations);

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

    private static void AppendAnimationDrivers(StringBuilder library, StringBuilder declarations)
    {
        declarations.AppendLine("""
            /** 当前 Unix 毫秒时间戳，首次立即读取，随后按帧更新。 */
            declare function useFrameTime(): () => number;
            /** 场景已运行的毫秒数，隐藏时继续计时，不受系统时间调整影响。 */
            declare function useSceneTime(): () => number;
            /** 按场景运行时间匀速变化。speed 是每秒变化量，initial 是起始值，默认为 0。 */
            declare function useLinear(speed: number, initial?: number): () => number;
            """);
        library.AppendLine("""
            function useLinear(speed, initial = 0) {
                if (!Number.isFinite(speed) || !Number.isFinite(initial)) {
                    throw new TypeError("speed 和 initial 必须是有限数值。");
                }
                const elapsed = useSceneTime();
                return () => initial + speed * (elapsed() / 1000);
            }

            (() => {
                function wave(sample) {
                    return (periodMs, options = {}) => {
                        if (!Number.isFinite(periodMs) || periodMs <= 0) {
                            throw new RangeError("periodMs 必须是大于零的有限毫秒数。");
                        }
                        if (options === null || typeof options !== "object" || Array.isArray(options)) {
                            throw new TypeError("波形选项必须是对象。");
                        }
                        const { min = -1, max = 1, phase = 0 } = options;
                        if (!Number.isFinite(min) || !Number.isFinite(max) || !Number.isFinite(phase)) {
                            throw new TypeError("min、max 和 phase 必须是有限数值。");
                        }
                        if (min > max) {
                            throw new RangeError("min 不能大于 max。");
                        }
                        const elapsed = useSceneTime();
                        const offset = phase % 1;
                        return () => {
                            const cycle = (elapsed() % periodMs) / periodMs + offset;
                            const amount = sample(cycle - Math.floor(cycle));
                            return min * (1 - amount) + max * amount;
                        };
                    };
                }
            """);
        foreach (var wave in Waves)
        {
            library.AppendLine($"    globalThis.{wave.Name} = wave(t => {wave.Sample});");
            declarations.AppendLine($$"""
                /** {{wave.Description}}周期以毫秒为单位。min 和 max 默认为 -1 和 1，phase 表示提前的周期比例，默认为 0。 */
                declare function {{wave.Name}}(periodMs: number, options?: { min?: number; max?: number; phase?: number }): () => number;
                """);
        }
        library.AppendLine("})();");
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
