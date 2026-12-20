using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Models.Scene;

namespace OhMyLockScreen.Shared.Helpers.Serialization;

internal interface IMissingPluginSettings
{
    JsonElement Original { get; }
}

// 只在节点的 Settings 属性上处理缺失类型，避免把已知类型的反序列化错误当成插件缺失。
public sealed class PluginSettingsConverter : JsonConverterFactory
{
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
        var probe = reader;
        if (probe.TokenType == JsonTokenType.StartObject && probe.Read() &&
            probe.TokenType == JsonTokenType.PropertyName && probe.ValueTextEquals("$type") &&
            probe.Read() && probe.TokenType == JsonTokenType.String &&
            IsMissing(probe.GetString()!, options))
        {
            return Preserve(JsonElement.ParseValue(ref reader), options);
        }
        return JsonSerializer.Deserialize<T>(ref reader, options);
    }

    internal static bool IsMissing(string id, JsonSerializerOptions options) =>
        options.GetTypeInfo(typeof(T)).PolymorphismOptions is { } polymorphism &&
        !polymorphism.DerivedTypes.Any(type => Equals(type.TypeDiscriminator, id));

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
            JsonSerializer.Serialize(writer, value, options);
        }
    }
}
