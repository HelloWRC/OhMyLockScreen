using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Interop;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Services.Scripting;

internal static class ScriptValueSerializer
{
    private const int MaxDepth = 32;

    internal static JsonNode? ToJsonNode(JsValue? value, JsonSerializerOptions options)
    {
        if (value is null || value.IsUndefined() || value.IsNull())
        {
            return null;
        }

        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        return ConvertJsValue(value, options, visited, 0);
    }

    private static JsonNode? ConvertJsValue(
        JsValue value,
        JsonSerializerOptions options,
        HashSet<object> visited,
        int depth)
    {
        if (depth >= MaxDepth)
        {
            throw new InvalidOperationException($"脚本返回值嵌套深度超过上限（{MaxDepth}）。");
        }

        if (value.IsUndefined() || value.IsNull())
        {
            return null;
        }

        if (value.IsBoolean())
        {
            return JsonValue.Create(value.AsBoolean());
        }

        if (value.IsNumber())
        {
            var number = value.AsNumber();
            if (!double.IsFinite(number))
            {
                return null;
            }

            if (number == Math.Truncate(number) && number >= long.MinValue && number <= long.MaxValue)
            {
                return JsonValue.Create((long)number);
            }

            return JsonValue.Create(number);
        }

        if (value.IsString())
        {
            return JsonValue.Create(value.AsString());
        }

        if (value.IsBigInt())
        {
            var obj = value.ToObject();
            return obj is BigInteger bigInt
                ? JsonValue.Create(bigInt.ToString(CultureInfo.InvariantCulture))
                : JsonValue.Create(value.ToString());
        }

        if (value.IsDate())
        {
            return JsonValue.Create(value.AsDate().ToDateTime().ToString("O", CultureInfo.InvariantCulture));
        }

        if (value is IObjectWrapper wrapper)
        {
            return ConvertClrObject(wrapper.Target, options, visited, depth);
        }

        if (value.IsCallable())
        {
            return null;
        }

        if (value.IsArray())
        {
            var array = value.AsArray();
            if (!visited.Add(array))
            {
                throw new InvalidOperationException("脚本返回值包含循环引用数组，无法序列化为 JSON。");
            }

            try
            {
                var jsonArray = new JsonArray();
                for (uint i = 0; i < array.Length; i++)
                {
                    jsonArray.Add(ConvertJsValue(array[i], options, visited, depth + 1));
                }

                return jsonArray;
            }
            finally
            {
                visited.Remove(array);
            }
        }

        if (value.IsObject())
        {
            var obj = value.AsObject();
            return ConvertJsObject(obj, options, visited, depth);
        }

        return JsonValue.Create(value.ToString());
    }

    private static JsonObject ConvertJsObject(
        ObjectInstance obj,
        JsonSerializerOptions options,
        HashSet<object> visited,
        int depth)
    {
        if (!visited.Add(obj))
        {
            throw new InvalidOperationException("脚本返回值包含循环引用对象，无法序列化为 JSON。");
        }

        try
        {
            var result = new JsonObject();
            foreach (var (key, _) in obj.GetOwnProperties())
            {
                if (!key.IsString())
                {
                    continue;
                }

                var propertyName = key.AsString();
                var propertyValue = obj.Get(key);
                if (propertyValue.IsUndefined() || propertyValue.IsCallable())
                {
                    continue;
                }

                result[propertyName] = ConvertJsValue(propertyValue, options, visited, depth + 1);
            }

            return result;
        }
        finally
        {
            visited.Remove(obj);
        }
    }

    internal static JsonNode? ConvertClrObject(
        object? target,
        JsonSerializerOptions options,
        HashSet<object> visited,
        int depth)
    {
        if (depth >= MaxDepth)
        {
            throw new InvalidOperationException($"脚本返回值嵌套深度超过上限（{MaxDepth}）。");
        }

        if (target is null)
        {
            return null;
        }

        switch (target)
        {
            case JsValue jsValue:
                return ConvertJsValue(jsValue, options, visited, depth + 1);
            case JsonNode jsonNode:
                return jsonNode.DeepClone();
            case JsonDocument jsonDoc:
                return JsonNode.Parse(jsonDoc.RootElement.GetRawText());
            case JsonElement jsonElement:
                return JsonNode.Parse(jsonElement.GetRawText());
            case string str:
                return JsonValue.Create(str);
            case bool b:
                return JsonValue.Create(b);
            case Type type:
                return JsonValue.Create(type.FullName ?? type.Name);
            case Guid or Enum or Color or Thickness or CornerRadius or Brush or DateTime or DateTimeOffset or TimeSpan:
                return JsonSerializer.SerializeToNode(target, target.GetType(), options);
            case double d:
                return double.IsFinite(d)
                    ? JsonValue.Create(d)
                    : JsonSerializer.SerializeToNode(d, typeof(double), options);
            case float f:
                return float.IsFinite(f)
                    ? JsonValue.Create(f)
                    : JsonSerializer.SerializeToNode(f, typeof(float), options);
            case int or long or short or byte or sbyte or uint or ulong or ushort or decimal:
                return JsonSerializer.SerializeToNode(target, target.GetType(), options);
        }

        var tracked = !target.GetType().IsValueType;
        if (tracked && !visited.Add(target))
        {
            throw new InvalidOperationException("脚本返回值包含循环引用的 CLR 对象，无法序列化为 JSON。");
        }

        try
        {
            if (target is IDictionary dictionary)
            {
                var obj = new JsonObject();
                foreach (DictionaryEntry entry in dictionary)
                {
                    var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                    if (string.IsNullOrEmpty(key))
                    {
                        continue;
                    }

                    obj[key] = ConvertClrObject(entry.Value, options, visited, depth + 1);
                }

                return obj;
            }

            if (target is IEnumerable enumerable)
            {
                var array = new JsonArray();
                foreach (var item in enumerable)
                {
                    array.Add(ConvertClrObject(item, options, visited, depth + 1));
                }

                return array;
            }

            return JsonSerializer.SerializeToNode(target, target.GetType(), options);
        }
        finally
        {
            if (tracked)
            {
                visited.Remove(target);
            }
        }
    }
}
