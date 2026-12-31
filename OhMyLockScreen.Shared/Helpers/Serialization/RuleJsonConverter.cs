using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Models.Ruleset;

namespace OhMyLockScreen.Shared.Helpers.Serialization;

/// <summary>
/// 负责 <see cref="Rule"/> 的 JSON 序列化与反序列化，在保留 <see cref="IRuleSettings"/> 自动多态的同时
/// 兼容缺少类型鉴别器的旧版规则配置。
/// </summary>
public sealed class RuleJsonConverter : JsonConverter<Rule>
{
    public override Rule? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("规则 JSON 必须是对象。");
        }

        using var document = JsonDocument.ParseValue(ref reader);
        var rule = new Rule();
        JsonElement? settingsElement = null;

        // 先完整读取全部字段，避免 Settings 出现在 Id 之前时无法匹配旧格式规则类型。
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (MatchesProperty(property.Name, nameof(Rule.IsReversed), options))
            {
                rule.IsReversed = property.Value.Deserialize<bool>(options);
            }
            else if (MatchesProperty(property.Name, nameof(Rule.Id), options))
            {
                rule.Id = property.Value.ValueKind == JsonValueKind.Null
                    ? string.Empty
                    : property.Value.Deserialize<string>(options) ?? string.Empty;
            }
            else if (MatchesProperty(property.Name, nameof(Rule.Settings), options))
            {
                settingsElement = property.Value;
            }
        }

        if (settingsElement is { ValueKind: not JsonValueKind.Null } rawSettings)
        {
            rule.Settings = DeserializeSettings(rawSettings, rule.Id, options);
        }

        return rule;
    }

    public override void Write(Utf8JsonWriter writer, Rule value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteBoolean(GetPropertyName(nameof(Rule.IsReversed), options), value.IsReversed);
        writer.WriteString(GetPropertyName(nameof(Rule.Id), options), value.Id);

        if (value.Settings != null
            || options.DefaultIgnoreCondition is not (JsonIgnoreCondition.WhenWritingNull or JsonIgnoreCondition.WhenWritingDefault))
        {
            writer.WritePropertyName(GetPropertyName(nameof(Rule.Settings), options));
            if (value.Settings is IMissingPluginSettings missing)
            {
                missing.Original.WriteTo(writer);
            }
            else
            {
                JsonSerializer.Serialize<IRuleSettings?>(writer, value.Settings, options);
            }
        }

        writer.WriteEndObject();
    }

    private static IRuleSettings? DeserializeSettings(JsonElement rawSettings, string ruleId, JsonSerializerOptions options)
    {
        if (rawSettings.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("规则设置 JSON 必须是对象或 null。");
        }

        var polymorphism = PluginSettingsConverter.GetPolymorphicOptions(options).TryGetTypeInfo(typeof(IRuleSettings), out var typeInfo)
            ? typeInfo.PolymorphismOptions
            : null;
        var discriminatorName = polymorphism?.TypeDiscriminatorPropertyName ?? "$type";

        if (rawSettings.TryGetProperty(discriminatorName, out var discriminatorValue)
            && discriminatorValue.ValueKind == JsonValueKind.String && polymorphism != null)
        {
            var id = discriminatorValue.GetString();
            foreach (var candidate in polymorphism.DerivedTypes)
            {
                if (Equals(candidate.TypeDiscriminator, id))
                {
                    return rawSettings.TryGetProperty("$jsDrivers", out _)
                        ? PluginSettingsConverter<IRuleSettings>.ReadPayload(JsonObject.Create(rawSettings)!, candidate.DerivedType, options)
                        : rawSettings.Deserialize<IRuleSettings>(options);
                }
            }
            return PluginSettingsConverter<IRuleSettings>.Preserve(rawSettings.Clone(), options);
        }
        if (rawSettings.TryGetProperty(discriminatorName, out _) || polymorphism == null)
        {
            return rawSettings.Deserialize<IRuleSettings>(options);
        }

        if (!string.IsNullOrEmpty(ruleId))
        {
            foreach (var candidate in polymorphism.DerivedTypes)
            {
                if (candidate.TypeDiscriminator is string discriminator
                    && string.Equals(discriminator, ruleId, StringComparison.Ordinal))
                {
                    return (IRuleSettings?)rawSettings.Deserialize(candidate.DerivedType, options);
                }
            }
        }

        return null;
    }

    private static string GetPropertyName(string clrName, JsonSerializerOptions options)
        => options.PropertyNamingPolicy?.ConvertName(clrName) ?? clrName;

    private static bool MatchesProperty(string actualName, string clrName, JsonSerializerOptions options)
    {
        var comparison = options.PropertyNameCaseInsensitive
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(actualName, GetPropertyName(clrName, options), comparison);
    }
}
