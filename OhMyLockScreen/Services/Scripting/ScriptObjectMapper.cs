using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Jint;
using Jint.Native;
using Jint.Runtime.Interop;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Ruleset;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.Scripting;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Services.Scripting;

internal sealed class ScriptObjectMapper(
    ComponentRegistryService components,
    FeatureRegistryService features,
    IRulesetService rules)
{
    internal object Patch(object target, JsValue values, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (values.IsUndefined() || values.IsNull())
        {
            return target;
        }

        var node = ScriptValueSerializer.ToJsonNode(values, options);
        if (node is not JsonObject obj)
        {
            throw new ArgumentException("patch 的 values 参数必须是对象。", nameof(values));
        }

        PatchObject(target, obj, options);
        return target;
    }

    internal void PatchObject(object target, JsonObject values, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(values);

        var targetType = target.GetType();
        var writableProperties = GetPatchableProperties(targetType);

        foreach (var (key, rawValue) in values)
        {
            if (string.Equals(key, "$type", StringComparison.Ordinal))
            {
                continue;
            }

            if (target is ManagedObject owner && string.Equals(key, "$jsDrivers", StringComparison.Ordinal))
            {
                PatchJsDrivers(owner, rawValue, options);
                continue;
            }

            if (string.Equals(key, "Settings", StringComparison.OrdinalIgnoreCase))
            {
                if (TryPatchContainerSettings(target, rawValue, options))
                {
                    continue;
                }
            }

            if (!writableProperties.TryGetValue(key, out var property))
            {
                var available = string.Join(", ", writableProperties.Keys.OrderBy(k => k, StringComparer.Ordinal));
                throw new ArgumentException($"类型 {targetType.Name} 上不存在可写属性 '{key}'。可用属性：{available}");
            }

            ApplyPropertyPatch(target, property, rawValue, options);
        }
    }

    private void PatchJsDrivers(ManagedObject owner, JsonNode? patch, JsonSerializerOptions options)
    {
        if (patch == null)
        {
            owner.ReplaceJsDrivers(null);
            return;
        }

        // 只合并指定的属性和字段，完成后一次发布，避免修改正在使用的定义。
        var drivers = owner.JsDrivers ?? ImmutableDictionary<string, JsDriverDefinition>.Empty;
        foreach (var (name, change) in patch.AsObject())
        {
            if (change == null)
            {
                drivers = drivers.Remove(name);
                continue;
            }

            var definition = drivers.GetValueOrDefault(name) is { } existing
                ? existing with { }
                : new JsDriverDefinition();
            PatchObject(definition, change.AsObject(), options);
            drivers = drivers.SetItem(name, definition);
        }

        owner.ReplaceJsDrivers(drivers);
    }

    internal object? FromJson(
        JsValue input,
        string? typeName,
        IReadOnlyDictionary<string, Type> registeredTypes,
        JsonSerializerOptions options)
    {
        if (input.IsUndefined() || input.IsNull())
        {
            return null;
        }

        JsonNode? node;
        if (input.IsString())
        {
            var rawJson = input.AsString();
            if (string.IsNullOrWhiteSpace(rawJson))
            {
                return null;
            }

            node = JsonNode.Parse(rawJson);
        }
        else if (input is IObjectWrapper wrapper && wrapper.Target is not JsonNode and not JsonElement and not JsonDocument)
        {
            node = ScriptValueSerializer.ConvertClrObject(wrapper.Target, options, new HashSet<object>(ReferenceEqualityComparer.Instance), 0);
        }
        else
        {
            node = ScriptValueSerializer.ToJsonNode(input, options);
        }

        if (node is null)
        {
            return null;
        }

        var targetType = ResolveTargetType(typeName, node, registeredTypes);
        if (targetType == typeof(Brush) || typeof(Brush).IsAssignableFrom(targetType))
        {
            return DeserializeBrushNode(node, targetType, options);
        }

        if (targetType == typeof(Color))
        {
            return DeserializeColorNode(node, options);
        }

        if (targetType == typeof(Thickness))
        {
            return DeserializeThicknessNode(node);
        }

        if (targetType == typeof(CornerRadius))
        {
            return DeserializeCornerRadiusNode(node);
        }

        var normalized = NormalizeNodeForDeserialization(node, targetType);
        return normalized.Deserialize(targetType, options);
    }

    internal Brush? CreateBrush(JsValue spec, JsonSerializerOptions options)
    {
        if (spec.IsUndefined() || spec.IsNull())
        {
            return null;
        }

        if (spec is IObjectWrapper { Target: Brush existingBrush })
        {
            return existingBrush;
        }

        var node = ScriptValueSerializer.ToJsonNode(spec, options);
        return node is null ? null : DeserializeBrushNode(node, typeof(Brush), options);
    }

    internal static Thickness DeserializeThicknessNode(JsonNode node)
    {
        if (TryGetNumber(node, out var uniform))
        {
            return new Thickness(uniform);
        }

        if (node is JsonArray array)
        {
            return array.Count switch
            {
                1 => new Thickness(GetNumber(array[0])),
                2 => new Thickness(GetNumber(array[0]), GetNumber(array[1]), GetNumber(array[0]), GetNumber(array[1])),
                4 => new Thickness(GetNumber(array[0]), GetNumber(array[1]), GetNumber(array[2]), GetNumber(array[3])),
                _ => throw new JsonException("Thickness 数组格式仅支持 1、2 或 4 个数值。")
            };
        }

        if (node is JsonObject obj)
        {
            return new Thickness(
                GetOptionalNumber(obj, "Left"),
                GetOptionalNumber(obj, "Top"),
                GetOptionalNumber(obj, "Right"),
                GetOptionalNumber(obj, "Bottom"));
        }

        throw new JsonException("Thickness 必须为数值、数组或包含 Left/Top/Right/Bottom 的对象。");
    }

    internal static CornerRadius DeserializeCornerRadiusNode(JsonNode node)
    {
        if (TryGetNumber(node, out var uniform))
        {
            return new CornerRadius(uniform);
        }

        if (node is JsonArray array)
        {
            return array.Count switch
            {
                1 => new CornerRadius(GetNumber(array[0])),
                4 => new CornerRadius(GetNumber(array[0]), GetNumber(array[1]), GetNumber(array[2]), GetNumber(array[3])),
                _ => throw new JsonException("CornerRadius 数组格式仅支持 1 或 4 个数值。")
            };
        }

        if (node is JsonObject obj)
        {
            return new CornerRadius(
                GetOptionalNumber(obj, "TopLeft"),
                GetOptionalNumber(obj, "TopRight"),
                GetOptionalNumber(obj, "BottomRight"),
                GetOptionalNumber(obj, "BottomLeft"));
        }

        throw new JsonException("CornerRadius 必须为数值、数组或包含 TopLeft/TopRight/BottomRight/BottomLeft 的对象。");
    }

    internal static Color DeserializeColorNode(JsonNode node, JsonSerializerOptions options)
    {
        if (node is JsonValue val && val.TryGetValue<string>(out var text))
        {
            return JsonSerializer.Deserialize<Color>(JsonSerializer.Serialize(text), options);
        }

        if (node is JsonObject obj)
        {
            byte ReadChannel(string name, byte defaultVal)
            {
                if (TryGetPropertyCaseInsensitive(obj, name, out var prop) && TryGetNumber(prop, out var channel))
                {
                    return (byte)Math.Clamp(Math.Round(channel), 0, 255);
                }

                return defaultVal;
            }

            return Color.FromArgb(
                ReadChannel("A", 255),
                ReadChannel("R", 0),
                ReadChannel("G", 0),
                ReadChannel("B", 0));
        }

        throw new JsonException("颜色必须为 #RRGGBB/#AARRGGBB 字符串或 {a, r, g, b} 对象。");
    }

    private bool TryPatchContainerSettings(object target, JsonNode? rawValue, JsonSerializerOptions options)
    {
        switch (target)
        {
            case ComponentSettings component:
            {
                if (rawValue is null)
                {
                    component.Settings = null;
                    return true;
                }

                if (rawValue is JsonObject settingsObj && !HasTypeDiscriminator(settingsObj))
                {
                    if (component.Settings == null && !string.IsNullOrWhiteSpace(component.Id))
                    {
                        var info = components.Find(component.Id);
                        if (info?.ClientSettingsType != null)
                        {
                            component.GetSettingsOrCreate(info.ClientSettingsType);
                        }
                    }

                    if (component.Settings != null)
                    {
                        PatchObject(component.Settings, settingsObj, options);
                        return true;
                    }
                }

                break;
            }
            case FeatureInfo feature:
            {
                if (rawValue is null)
                {
                    feature.Settings = null;
                    return true;
                }

                if (rawValue is JsonObject settingsObj && !HasTypeDiscriminator(settingsObj))
                {
                    if (feature.Settings == null && !string.IsNullOrWhiteSpace(feature.Id))
                    {
                        var info = features.Find(feature.Id);
                        if (info?.ClientSettingsType != null)
                        {
                            feature.GetSettingsOrCreate(info.ClientSettingsType);
                        }
                    }

                    if (feature.Settings != null)
                    {
                        PatchObject(feature.Settings, settingsObj, options);
                        return true;
                    }
                }

                break;
            }
            case Rule rule:
            {
                if (rawValue is null)
                {
                    rule.Settings = null;
                    return true;
                }

                if (rawValue is JsonObject settingsObj && !HasTypeDiscriminator(settingsObj))
                {
                    if (rule.Settings == null && !string.IsNullOrWhiteSpace(rule.Id))
                    {
                        if (rules.Rules.TryGetValue(rule.Id, out var info) && info.SettingsType != null)
                        {
                            rule.GetSettingsOrCreate(info.SettingsType);
                        }
                    }

                    if (rule.Settings != null)
                    {
                        PatchObject(rule.Settings, settingsObj, options);
                        return true;
                    }
                }

                break;
            }
        }

        return false;
    }

    private void ApplyPropertyPatch(object target, PropertyInfo property, JsonNode? rawValue, JsonSerializerOptions options)
    {
        var propType = property.PropertyType;
        var underlying = Nullable.GetUnderlyingType(propType) ?? propType;

        if (rawValue is null)
        {
            if (Nullable.GetUnderlyingType(propType) != null || !propType.IsValueType)
            {
                property.SetValue(target, null);
                return;
            }

            throw new ArgumentException($"属性 {property.Name}（{propType.Name}）不能设为 null。");
        }

        if (typeof(Brush).IsAssignableFrom(underlying))
        {
            var brush = DeserializeBrushNode(rawValue, underlying, options);
            property.SetValue(target, brush);
            return;
        }

        if (underlying == typeof(Color))
        {
            property.SetValue(target, DeserializeColorNode(rawValue, options));
            return;
        }

        if (underlying == typeof(Thickness))
        {
            property.SetValue(target, DeserializeThicknessNode(rawValue));
            return;
        }

        if (underlying == typeof(CornerRadius))
        {
            property.SetValue(target, DeserializeCornerRadiusNode(rawValue));
            return;
        }

        if (underlying.IsEnum)
        {
            property.SetValue(target, DeserializeEnumNode(rawValue, underlying));
            return;
        }

        // 托管属性整体赋值，不能在临时对象上应用补丁或绕过基础值通知。
        var managed = target is IManagedObject && ManagedProperty.GetRegistered(target.GetType()).ContainsKey(property.Name);
        if (!managed && underlying != typeof(string)
            && !underlying.IsPrimitive
            && rawValue is JsonObject nestedObj
            && !HasTypeDiscriminator(nestedObj)
            && property.GetValue(target) is { } existingNested
            && existingNested is not IList)
        {
            PatchObject(existingNested, nestedObj, options);
            return;
        }

        if (!managed && rawValue is JsonArray incomingArray
            && typeof(IList).IsAssignableFrom(propType)
            && property.GetValue(target) is IList existingList
            && IsObservableCollection(propType))
        {
            var elementType = propType.IsGenericType ? propType.GetGenericArguments()[0] : typeof(object);
            existingList.Clear();
            foreach (var elementNode in incomingArray)
            {
                var item = elementNode is null
                    ? null
                    : NormalizeNodeForDeserialization(elementNode, elementType).Deserialize(elementType, options);
                existingList.Add(item);
            }

            return;
        }

        var normalized = NormalizeNodeForDeserialization(rawValue, propType);
        var converted = normalized.Deserialize(propType, options);
        property.SetValue(target, converted);
    }

    private Brush DeserializeBrushNode(JsonNode node, Type declaredType, JsonSerializerOptions options)
    {
        if (node is JsonValue val && val.TryGetValue<string>(out var colorHex))
        {
            var color = DeserializeColorNode(node, options);
            var solid = new SolidColorBrush(color);
            if (!declaredType.IsInstanceOfType(solid))
            {
                throw new JsonException($"颜色字符串不能转换为 {declaredType.Name}。");
            }

            return solid;
        }

        if (node is JsonObject brushObj)
        {
            var normalized = NormalizeBrushObject(brushObj);
            var serialized = JsonSerializer.SerializeToNode(normalized, options);
            using var doc = JsonDocument.Parse(serialized!.ToJsonString());
            return BrushJsonSerialization.Read(doc.RootElement, declaredType);
        }

        throw new JsonException("画刷值必须为颜色字符串（#RRGGBB/#AARRGGBB）或画刷描述对象。");
    }

    private static JsonObject NormalizeBrushObject(JsonObject source)
    {
        var result = new JsonObject();
        foreach (var (key, value) in source)
        {
            if (value is null)
            {
                result[CanonicalBrushKey(key)] = null;
                continue;
            }

            var canonical = CanonicalBrushKey(key);
            if (canonical is "Transform" or "RelativeTransform" && value is JsonObject matrixObj)
            {
                result[canonical] = NormalizeMatrixObject(matrixObj);
            }
            else if (canonical is "StartPoint" or "EndPoint" or "Center" or "GradientOrigin" && value is JsonObject ptObj)
            {
                result[canonical] = NormalizePointObject(ptObj);
            }
            else if (canonical == "GradientStops" && value is JsonArray stopsArr)
            {
                var normalizedStops = new JsonArray();
                foreach (var stop in stopsArr)
                {
                    normalizedStops.Add(stop is JsonObject stopObj ? NormalizeGradientStopObject(stopObj) : stop?.DeepClone());
                }

                result[canonical] = normalizedStops;
            }
            else
            {
                result[canonical] = value.DeepClone();
            }
        }

        return result;
    }

    private static string CanonicalBrushKey(string key) => key.ToLowerInvariant() switch
    {
        "$type" or "type" => "$type",
        "opacity" => "Opacity",
        "transform" => "Transform",
        "relativetransform" => "RelativeTransform",
        "color" => "Color",
        "startpoint" => "StartPoint",
        "endpoint" => "EndPoint",
        "mappingmode" => "MappingMode",
        "spreadmethod" => "SpreadMethod",
        "colorinterpolationmode" => "ColorInterpolationMode",
        "gradientstops" => "GradientStops",
        "center" => "Center",
        "gradientorigin" => "GradientOrigin",
        "radiusx" => "RadiusX",
        "radiusy" => "RadiusY",
        "interpolationspace" => "InterpolationSpace",
        "fallbackcolor" => "FallbackColor",
        "backgroundsource" => "BackgroundSource",
        "tintcolor" => "TintColor",
        "tintopacity" => "TintOpacity",
        "tintluminosityopacity" => "TintLuminosityOpacity",
        "alwaysusefallback" => "AlwaysUseFallback",
        "tinttransitionduration" => "TintTransitionDuration",
        "blobid" => "BlobId",
        "stretch" => "Stretch",
        "alignmentx" => "AlignmentX",
        "alignmenty" => "AlignmentY",
        _ => key
    };

    private static JsonObject NormalizeMatrixObject(JsonObject source)
    {
        var result = new JsonObject();
        foreach (var (key, value) in source)
        {
            var canonical = key.ToLowerInvariant() switch
            {
                "m11" => "M11",
                "m12" => "M12",
                "m21" => "M21",
                "m22" => "M22",
                "offsetx" => "OffsetX",
                "offsety" => "OffsetY",
                _ => key
            };
            result[canonical] = value?.DeepClone();
        }

        return result;
    }

    private static JsonObject NormalizePointObject(JsonObject source)
    {
        var result = new JsonObject();
        foreach (var (key, value) in source)
        {
            var canonical = key.ToLowerInvariant() switch
            {
                "x" => "X",
                "y" => "Y",
                _ => key
            };
            result[canonical] = value?.DeepClone();
        }

        return result;
    }

    private static JsonObject NormalizeGradientStopObject(JsonObject source)
    {
        var result = new JsonObject();
        foreach (var (key, value) in source)
        {
            var canonical = key.ToLowerInvariant() switch
            {
                "color" => "Color",
                "offset" => "Offset",
                _ => key
            };
            result[canonical] = value?.DeepClone();
        }

        return result;
    }

    private static JsonNode NormalizeNodeForDeserialization(JsonNode node, Type targetType)
    {
        if (node is not JsonObject obj)
        {
            return node;
        }

        // 保证嵌套的 Thickness/CornerRadius/Brush 字段名即便在 JS 中使用 camelCase 也能正确反序列化。
        var normalized = new JsonObject();
        foreach (var (key, value) in obj)
        {
            if (value is null)
            {
                normalized[key] = null;
                continue;
            }

            if (string.Equals(key, "Margin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "BorderThickness", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "Padding", StringComparison.OrdinalIgnoreCase))
            {
                normalized[key] = value is JsonValue || value is JsonArray
                    ? JsonSerializer.SerializeToNode(DeserializeThicknessNode(value))
                    : NormalizeThicknessObject((JsonObject)value);
                continue;
            }

            if (string.Equals(key, "CornerRadius", StringComparison.OrdinalIgnoreCase))
            {
                normalized[key] = value is JsonValue || value is JsonArray
                    ? JsonSerializer.SerializeToNode(DeserializeCornerRadiusNode(value))
                    : NormalizeCornerRadiusObject((JsonObject)value);
                continue;
            }

            if (value is JsonObject childObj && TryGetPropertyCaseInsensitive(childObj, "$type", out var typeProp)
                && typeProp is JsonValue typeVal && typeVal.TryGetValue<string>(out var disc)
                && IsBrushDiscriminator(disc))
            {
                normalized[key] = NormalizeBrushObject(childObj);
                continue;
            }

            normalized[key] = value.DeepClone();
        }

        return normalized;
    }

    private static JsonObject NormalizeThicknessObject(JsonObject source) => new()
    {
        ["Left"] = GetOptionalNumber(source, "Left"),
        ["Top"] = GetOptionalNumber(source, "Top"),
        ["Right"] = GetOptionalNumber(source, "Right"),
        ["Bottom"] = GetOptionalNumber(source, "Bottom")
    };

    private static JsonObject NormalizeCornerRadiusObject(JsonObject source) => new()
    {
        ["TopLeft"] = GetOptionalNumber(source, "TopLeft"),
        ["TopRight"] = GetOptionalNumber(source, "TopRight"),
        ["BottomRight"] = GetOptionalNumber(source, "BottomRight"),
        ["BottomLeft"] = GetOptionalNumber(source, "BottomLeft")
    };

    private Type ResolveTargetType(string? explicitTypeName, JsonNode node, IReadOnlyDictionary<string, Type> registeredTypes)
    {
        if (!string.IsNullOrWhiteSpace(explicitTypeName))
        {
            var name = explicitTypeName.Trim();
            if (registeredTypes.TryGetValue(name, out var mapped))
            {
                return mapped;
            }

            foreach (var (alias, type) in registeredTypes)
            {
                if (string.Equals(alias, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(type.Name, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(type.FullName, name, StringComparison.OrdinalIgnoreCase))
                {
                    return type;
                }
            }

            if (AutoJsonPolymorphicRegistrationHelper.TryResolveAnyPolymorphicType(name, out var polyType) && polyType != null)
            {
                return polyType;
            }

            if (components.Find(name)?.ClientSettingsType is { } compSettings)
            {
                return compSettings;
            }

            if (features.Find(name)?.ClientSettingsType is { } featureSettings)
            {
                return featureSettings;
            }

            if (rules.Rules.TryGetValue(name, out var ruleInfo) && ruleInfo.SettingsType is { } ruleSettings)
            {
                return ruleSettings;
            }

            if (string.Equals(name, "brush", StringComparison.OrdinalIgnoreCase))
            {
                return typeof(Brush);
            }

            throw new KeyNotFoundException($"无法解析目标类型 '{explicitTypeName}'。");
        }

        if (node is JsonObject obj && TryGetTypeDiscriminator(obj, out var discriminator) && discriminator != null)
        {
            if (IsBrushDiscriminator(discriminator))
            {
                return typeof(Brush);
            }

            if (AutoJsonPolymorphicRegistrationHelper.TryResolveAnyPolymorphicType(discriminator, out var polyType) && polyType != null)
            {
                return polyType;
            }

            throw new KeyNotFoundException($"无法根据 $type '{discriminator}' 解析对应的多态 CLR 类型。");
        }

        throw new ArgumentException("必须指定 typeName，或在输入对象中包含可解析的 $type 鉴别器。");
    }

    private static bool IsBrushDiscriminator(string discriminator) => discriminator is
        "solid" or "linearGradient" or "radialGradient" or "acrylic" or "image";

    private static bool HasTypeDiscriminator(JsonObject obj) =>
        TryGetPropertyCaseInsensitive(obj, "$type", out var node) && node != null;

    private static bool TryGetTypeDiscriminator(JsonObject obj, out string? discriminator)
    {
        discriminator = null;
        if (TryGetPropertyCaseInsensitive(obj, "$type", out var node)
            && node is JsonValue val
            && val.TryGetValue<string>(out var str)
            && !string.IsNullOrWhiteSpace(str))
        {
            discriminator = str;
            return true;
        }

        return false;
    }

    private static object DeserializeEnumNode(JsonNode node, Type enumType)
    {
        if (node is JsonValue val)
        {
            if (val.TryGetValue<string>(out var name) && Enum.TryParse(enumType, name, ignoreCase: true, out var parsed))
            {
                return parsed;
            }

            if (val.TryGetValue<long>(out var exactLong))
            {
                return Enum.ToObject(enumType, exactLong);
            }
        }

        if (TryGetNumber(node, out var number)
            && number == Math.Truncate(number)
            && number >= long.MinValue
            && number < 9223372036854775808.0)
        {
            return Enum.ToObject(enumType, (long)number);
        }

        throw new ArgumentException($"枚举 {enumType.Name} 的值无效：{node.ToJsonString()}。");
    }

    private static Dictionary<string, PropertyInfo> GetPatchableProperties(Type type)
    {
        var result = new Dictionary<string, PropertyInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanWrite || prop.GetIndexParameters().Length > 0)
            {
                continue;
            }

            var ignore = prop.GetCustomAttribute<JsonIgnoreAttribute>();
            if (ignore is { Condition: JsonIgnoreCondition.Always })
            {
                continue;
            }

            result[prop.Name] = prop;
        }

        return result;
    }

    private static bool IsObservableCollection(Type type)
    {
        for (var cur = type; cur != null; cur = cur.BaseType)
        {
            if (cur.IsGenericType && cur.GetGenericTypeDefinition() == typeof(System.Collections.ObjectModel.ObservableCollection<>))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonObject obj, string name, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(name, out value))
        {
            return true;
        }

        foreach (var (key, propValue) in obj)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = propValue;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static double GetOptionalNumber(JsonObject obj, string name)
    {
        return TryGetPropertyCaseInsensitive(obj, name, out var node) && node != null
            ? GetNumber(node)
            : 0;
    }

    private static double GetNumber(JsonNode? node)
    {
        if (TryGetNumber(node, out var number))
        {
            return number;
        }

        throw new JsonException($"期望有限数值，实际得到：{node?.ToJsonString() ?? "null"}。");
    }

    private static bool TryGetNumber(JsonNode? node, out double number)
    {
        if (node is JsonValue val && val.GetValueKind() == JsonValueKind.Number)
        {
            if (val.TryGetValue<double>(out var doubleVal) && double.IsFinite(doubleVal))
            {
                number = doubleVal;
                return true;
            }

            if (val.TryGetValue<long>(out var longVal))
            {
                number = longVal;
                return true;
            }

            if (val.TryGetValue<int>(out var intVal))
            {
                number = intVal;
                return true;
            }

            if (val.TryGetValue<decimal>(out var decimalVal))
            {
                var converted = (double)decimalVal;
                if (double.IsFinite(converted))
                {
                    number = converted;
                    return true;
                }
            }

            if (val.TryGetValue<float>(out var floatVal) && float.IsFinite(floatVal))
            {
                number = floatVal;
                return true;
            }

            if (val.TryGetValue<JsonElement>(out var element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetDouble(out var elementDouble)
                && double.IsFinite(elementDouble))
            {
                number = elementDouble;
                return true;
            }

            if (double.TryParse(val.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                && double.IsFinite(parsed))
            {
                number = parsed;
                return true;
            }
        }

        number = 0;
        return false;
    }
}
