using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Jint;
using Jint.Native;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Services.Scripting.Drivers;

/// <summary>这里仅传递 JS 数据。即使插件返回 CLR 对象，也不把成员访问权限交给脚本。</summary>
internal sealed class JsDriverValues(Engine engine, JsDriverCatalog catalog)
    : IJsDriverObjectWriter, IJsDriverObjectReader, IJsDriverArguments
{
    private JsValue? _current;
    private JsValue[]? _arguments;
    private int _depth;

    public JsValue ToScript(object? value)
    {
        switch (value)
        {
            case null:
                return JsValue.Null;
            case double number:
                return number;
            case float number:
                return number;
            case int number:
                return number;
            case bool flag:
                return flag;
            case string text:
                return text;
            case Enum option:
                return option.ToString();
            case byte or sbyte or short or ushort or uint or long or ulong or decimal:
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            case DateTime date:
                return (double)new DateTimeOffset(date).ToUnixTimeMilliseconds();
            case DateTimeOffset date:
                return (double)date.ToUnixTimeMilliseconds();
            case TimeSpan duration:
                return duration.TotalMilliseconds;
            case double[] samples:
                var array = new JsValue[samples.Length];
                for (var i = 0; i < samples.Length; i++)
                {
                    array[i] = samples[i];
                }

                return new JsArray(engine, array);
        }

        if (!catalog.Converters.TryGetValue(value.GetType(), out var converter))
        {
            // 复杂画刷和壁纸参数沿用已有的值序列化契约，不能将任意 CLR 实例交给 JS。
            if (value is Brush || IsWallpaperDictionary(value.GetType()))
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(value, value is Brush ? typeof(Brush) : value.GetType(),
                    McpJsonOptionsFactory.GetOptions());
                return new Jint.Native.Json.JsonParser(engine, 64).Parse(bytes);
            }
            throw new InvalidOperationException($"未注册 {value.GetType().Name} 的 JS 驱动器转换器。");
        }

        var result = new JsObject(engine);
        var previous = _current;
        Enter(result);
        try
        {
            converter.Write(this, value);
            return result;
        }
        finally
        {
            Leave(previous);
        }
    }

    public object? FromScript(JsValue value, Type type)
    {
        if (type == typeof(double))
        {
            return Number(value);
        }

        if (type == typeof(string) && value.IsString())
        {
            return value.AsString();
        }

        var underlying = Nullable.GetUnderlyingType(type);
        if (value.IsNull() && (underlying != null || !type.IsValueType))
        {
            return null;
        }

        type = underlying ?? type;
        if (type == typeof(bool) && value.IsBoolean())
        {
            return value.AsBoolean();
        }

        if (value is JsDate date && (type == typeof(DateTime) || type == typeof(DateTimeOffset)))
        {
            value = date.DateValue;
        }

        if (type.IsEnum)
        {
            if (value.IsString() && Enum.TryParse(type, value.AsString(), true, out var option) && type.IsEnumDefined(option))
            {
                return option;
            }

            if (value.IsNumber() && double.IsInteger(value.AsNumber()))
            {
                var numeric = Enum.ToObject(type, Convert.ChangeType(Number(value), Enum.GetUnderlyingType(type), CultureInfo.InvariantCulture)!);
                if (type.IsEnumDefined(numeric))
                {
                    return numeric;
                }
            }
        }
        else if (value.IsNumber())
        {
            var number = Number(value);
            if (type == typeof(float))
            {
                return float.IsFinite((float)number) ? (float)number : throw new OverflowException("数值超出单精度范围。");
            }

            if (type == typeof(DateTime))
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(checked((long)number)).LocalDateTime;
            }

            if (type == typeof(DateTimeOffset))
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(checked((long)number));
            }

            if (type == typeof(TimeSpan))
            {
                return TimeSpan.FromMilliseconds(number);
            }

            if (Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal)
            {
                return Convert.ChangeType(number, type, CultureInfo.InvariantCulture);
            }
        }
        else if (type == typeof(double[]) && value is JsArray samples)
        {
            if (samples.Length > 65536)
            {
                throw new InvalidOperationException("驱动器数组过长。");
            }

            var numbers = new double[samples.Length];
            for (var i = 0; i < numbers.Length; i++)
            {
                numbers[i] = Number(samples[i]);
            }

            return numbers;
        }
        else if (value.IsObject())
        {
            if (IsWallpaperDictionary(type) || typeof(Brush).IsAssignableFrom(type) && value.Get("$type").IsString())
            {
                var json = new Jint.Native.Json.JsonSerializer(engine).Serialize(value).AsString();
                return JsonSerializer.Deserialize(json, type, McpJsonOptionsFactory.GetOptions());
            }
            if (type == typeof(Brush))
            {
                type = typeof(SolidColorBrush);
            }

            if (catalog.Converters.TryGetValue(type, out var converter))
            {
                var previous = _current;
                Enter(value);
                try
                {
                    return converter.Read(this);
                }
                finally
                {
                    Leave(previous);
                }
            }
        }

        throw new InvalidOperationException($"请返回 {catalog.TypeName(type)} 类型的值。");
    }

    private static bool IsWallpaperDictionary(Type type) =>
        type == typeof(Dictionary<string, JsonElement>) || type == typeof(Dictionary<string, WallpaperEngineFileAsset>);

    public JsValue Transform(IJsDriverTransform transform, JsValue[] args)
    {
        if (args.Length != transform.Parameters.Count)
        {
            throw new InvalidOperationException($"{transform.Name} 需要 {transform.Parameters.Count} 个参数。");
        }

        var previous = _arguments;
        _arguments = args;
        try
        {
            return ToScript(transform.Invoke(this));
        }
        finally
        {
            _arguments = previous;
        }
    }

    private void Enter(JsValue target)
    {
        if (_depth >= 24)
        {
            throw new InvalidOperationException("驱动器值嵌套过深。");
        }

        _depth++;
        _current = target;
    }

    private void Leave(JsValue? previous)
    {
        _current = previous;
        _depth--;
    }

    void IJsDriverObjectWriter.Write<T>(string name, T value) =>
        ((JsObject)_current!).FastSetDataProperty(name, ToScript(value));

    T IJsDriverObjectReader.Read<T>(string name) => (T)FromScript(_current!.Get(name), typeof(T))!;
    T IJsDriverArguments.Get<T>(int index) => (T)FromScript(_arguments![index], typeof(T))!;

    internal static double Number(JsValue value) =>
        value.IsNumber() && double.IsFinite(value.AsNumber())
            ? value.AsNumber()
            : throw new InvalidOperationException("驱动器需要有限的数值。");

    private sealed class Shape<T>(JsDriverParameter[] members, Action<IJsDriverObjectWriter, T> write,
        Func<IJsDriverObjectReader, T> read) : JsDriverConverter<T> where T : notnull
    {
        public override IReadOnlyList<JsDriverParameter> Members => members;
        public override void Write(IJsDriverObjectWriter writer, T value) => write(writer, value);
        public override T Read(IJsDriverObjectReader reader) => read(reader);
    }

    internal static IEnumerable<IJsDriverConverter> BuiltIns()
    {
        static JsDriverParameter[] Numbers(params string[] names) =>
            names.Select(name => new JsDriverParameter(name, typeof(double))).ToArray();

        yield return new Shape<Color>(Numbers("r", "g", "b", "a"), (w, v) =>
        {
            w.Write("r", v.R);
            w.Write("g", v.G);
            w.Write("b", v.B);
            w.Write("a", v.A);
        }, r => Color.FromArgb(r.Read<byte>("a"), r.Read<byte>("r"), r.Read<byte>("g"), r.Read<byte>("b")));

        yield return new Shape<SolidColorBrush>([new("color", typeof(Color)), new("opacity", typeof(double))], (w, v) =>
        {
            w.Write("color", v.Color);
            w.Write("opacity", v.Opacity);
        }, r => new SolidColorBrush(r.Read<Color>("color")) { Opacity = Math.Clamp(r.Read<double>("opacity"), 0, 1) });

        yield return new Shape<Vector2>(Numbers("x", "y"), (w, v) =>
        {
            w.Write("x", v.X);
            w.Write("y", v.Y);
        }, r => new Vector2(r.Read<float>("x"), r.Read<float>("y")));

        yield return new Shape<Vector3>(Numbers("x", "y", "z"), (w, v) =>
        {
            w.Write("x", v.X);
            w.Write("y", v.Y);
            w.Write("z", v.Z);
        }, r => new Vector3(r.Read<float>("x"), r.Read<float>("y"), r.Read<float>("z")));

        yield return new Shape<Vector4>(Numbers("x", "y", "z", "w"), (w, v) =>
        {
            w.Write("x", v.X);
            w.Write("y", v.Y);
            w.Write("z", v.Z);
            w.Write("w", v.W);
        }, r => new Vector4(r.Read<float>("x"), r.Read<float>("y"), r.Read<float>("z"), r.Read<float>("w")));

        yield return new Shape<Point>(Numbers("x", "y"), (w, v) =>
        {
            w.Write("x", v.X);
            w.Write("y", v.Y);
        }, r => new Point(r.Read<double>("x"), r.Read<double>("y")));

        yield return new Shape<Size>(Numbers("width", "height"), (w, v) =>
        {
            w.Write("width", v.Width);
            w.Write("height", v.Height);
        }, r => new Size(r.Read<double>("width"), r.Read<double>("height")));

        yield return new Shape<Rect>(Numbers("x", "y", "width", "height"), (w, v) =>
        {
            w.Write("x", v.X);
            w.Write("y", v.Y);
            w.Write("width", v.Width);
            w.Write("height", v.Height);
        }, r => new Rect(r.Read<double>("x"), r.Read<double>("y"), r.Read<double>("width"), r.Read<double>("height")));

        yield return new Shape<Thickness>(Numbers("left", "top", "right", "bottom"), (w, v) =>
        {
            w.Write("left", v.Left);
            w.Write("top", v.Top);
            w.Write("right", v.Right);
            w.Write("bottom", v.Bottom);
        }, r => new Thickness(r.Read<double>("left"), r.Read<double>("top"), r.Read<double>("right"), r.Read<double>("bottom")));

        yield return new Shape<CornerRadius>(Numbers("topLeft", "topRight", "bottomRight", "bottomLeft"), (w, v) =>
        {
            w.Write("topLeft", v.TopLeft);
            w.Write("topRight", v.TopRight);
            w.Write("bottomRight", v.BottomRight);
            w.Write("bottomLeft", v.BottomLeft);
        }, r => new CornerRadius(r.Read<double>("topLeft"), r.Read<double>("topRight"), r.Read<double>("bottomRight"), r.Read<double>("bottomLeft")));
    }
}
