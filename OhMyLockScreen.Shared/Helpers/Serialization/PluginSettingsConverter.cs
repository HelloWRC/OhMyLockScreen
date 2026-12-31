using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Models.Scene;

namespace OhMyLockScreen.Shared.Helpers.Serialization;

internal interface IMissingPluginSettings
{
    JsonElement Original { get; }
}

// 节点的 Settings 与直接按接口读写的配置共用同一套鉴别器和缺失插件处理。
public sealed class PluginSettingsConverter : JsonConverterFactory
{
    private static readonly ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> PolymorphicOptions = new();

    // 复用系统多态注册表和写入逻辑。回到接口类型时跳过本转换器，避免递归。
    internal static JsonSerializerOptions GetPolymorphicOptions(JsonSerializerOptions options) =>
        PolymorphicOptions.GetValue(options, static source =>
        {
            if (source.Converters.OfType<PluginSettingsConverter>().FirstOrDefault() is not { } converter)
            {
                return source;
            }

            var native = new JsonSerializerOptions(source);
            native.Converters.Remove(converter);
            native.MakeReadOnly();
            return native;
        });

    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert == typeof(IComponentSettings) || typeToConvert == typeof(IFeatureSettings)
        || typeToConvert == typeof(IRuleSettings);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        if (typeToConvert == typeof(IComponentSettings)) return new PluginSettingsConverter<IComponentSettings>();
        if (typeToConvert == typeof(IFeatureSettings)) return new PluginSettingsConverter<IFeatureSettings>();
        if (typeToConvert == typeof(IRuleSettings)) return new PluginSettingsConverter<IRuleSettings>();
        throw new NotSupportedException(typeToConvert.FullName);
    }
}

internal sealed class PluginSettingsConverter<T> : JsonConverter<T> where T : class
{
    private class MissingComponent(JsonElement raw) : IMissingPluginSettings, IComponentSettings
    {
        public JsonElement Original => raw;
    }

    private sealed class MissingContainer(JsonElement raw, ObservableCollection<ComponentSettings> children)
        : MissingComponent(raw), IComponentContainerSettings
    {
        public ObservableCollection<ComponentSettings> Children { get; set; } = children;
    }

    private sealed record MissingFeature(JsonElement Original) : IMissingPluginSettings, IFeatureSettings;
    private sealed record MissingRule(JsonElement Original) : IMissingPluginSettings, IRuleSettings;

    public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var native = PluginSettingsConverter.GetPolymorphicOptions(options);
        var probe = reader;
        if (probe.TokenType == JsonTokenType.StartObject && probe.Read() &&
            probe.TokenType == JsonTokenType.PropertyName && probe.ValueTextEquals("$type") &&
            probe.Read() && probe.TokenType == JsonTokenType.String &&
            native.GetTypeInfo(typeof(T)).PolymorphismOptions is { } polymorphism)
        {
            var id = probe.GetString();
            foreach (var candidate in polymorphism.DerivedTypes)
            {
                if (!Equals(candidate.TypeDiscriminator, id))
                {
                    continue;
                }

                // 多态读取会将 $jsDrivers 当成非法元数据。只用已注册的 $type 选择具体模型。
                if (typeof(IManagedObject).IsAssignableFrom(candidate.DerivedType))
                {
                    var info = options.GetTypeInfo(candidate.DerivedType);
                    if ((info.UnmappedMemberHandling ?? options.UnmappedMemberHandling) == JsonUnmappedMemberHandling.Disallow
                        || info.Properties.Any(p => p.IsExtensionData))
                    {
                        return ReadPayload(JsonNode.Parse(ref reader)!.AsObject(), candidate.DerivedType, options);
                    }
                    return (T?)JsonSerializer.Deserialize(ref reader, info);
                }

                return JsonSerializer.Deserialize<T>(ref reader, native);
            }

            return Preserve(JsonElement.ParseValue(ref reader), options);
        }
        return JsonSerializer.Deserialize<T>(ref reader, native);
    }

    internal static T? ReadPayload(JsonObject payload, Type type, JsonSerializerOptions options)
    {
        // $type 归宿主所有。插件不应将它保存在扩展字段中或将它视为未知成员。
        payload.Remove("$type");
        return (T?)payload.Deserialize(type, options);
    }

    internal static T Preserve(JsonElement raw, JsonSerializerOptions options)
    {
        if (typeof(T) == typeof(IRuleSettings)) return (T)(object)new MissingRule(raw);
        if (typeof(T) == typeof(IFeatureSettings)) return (T)(object)new MissingFeature(raw);

        // 容器中的子节点仍参与独立复制及导入时的 NodeId 重建。
        if (raw.TryGetProperty(nameof(IComponentContainerSettings.Children), out var children)
            && children.ValueKind == JsonValueKind.Array && children.EnumerateArray().All(child =>
                child.ValueKind == JsonValueKind.Object && child.TryGetProperty(nameof(ComponentSettings.NodeId), out _)
                && child.TryGetProperty(nameof(ComponentSettings.Id), out _)))
        {
            return (T)(object)new MissingContainer(raw, children.Deserialize<ObservableCollection<ComponentSettings>>(options)!);
        }
        return (T)(object)new MissingComponent(raw);
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        if (value is MissingContainer container)
        {
            writer.WriteStartObject();
            foreach (var property in container.Original.EnumerateObject())
            {
                if (property.NameEquals(nameof(container.Children)))
                {
                    writer.WritePropertyName(property.Name);
                    JsonSerializer.Serialize(writer, container.Children, options);
                }
                else
                {
                    property.WriteTo(writer);
                }
            }
            writer.WriteEndObject();
        }
        else if (value is IMissingPluginSettings missing)
        {
            missing.Original.WriteTo(writer);
        }
        else
        {
            JsonSerializer.Serialize(writer, value, PluginSettingsConverter.GetPolymorphicOptions(options));
        }
    }
}
