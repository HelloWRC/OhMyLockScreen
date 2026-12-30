using System.Text.Json;
using System.Text.Json.Nodes;
using OhMyLockScreen.Models.Scene;

namespace OhMyLockScreen.Services.WebView;

public enum WallpaperEnginePropertyKind
{
    Bool,
    Slider,
    Color,
    Combo,
    TextInput,
    File,
    Directory,
    Group,
    GroupEnd,
    Title,
    Text,
    Divider,
    Image,
    Unknown
}

public sealed record WallpaperEngineComboOptionDefinition(
    string Label,
    string Value,
    JsonElement RawValue);

public sealed record WallpaperEnginePropertyDefinition(
    string Key,
    WallpaperEnginePropertyKind Kind,
    string RawType,
    string? Text,
    string? Condition,
    int? Order,
    int? Index,
    int DeclarationIndex,
    JsonElement? DefaultValue,
    double? Min,
    double? Max,
    bool? Fraction,
    int? Precision,
    double? Step,
    bool? Editable,
    string? FileType,
    string? DirectoryMode,
    string? Style,
    string? ImagePath,
    IReadOnlyList<WallpaperEngineComboOptionDefinition> Options,
    string RawDefinitionJson)
{
    public bool IsValueProperty => Kind is WallpaperEnginePropertyKind.Bool
        or WallpaperEnginePropertyKind.Slider
        or WallpaperEnginePropertyKind.Color
        or WallpaperEnginePropertyKind.Combo
        or WallpaperEnginePropertyKind.TextInput
        or WallpaperEnginePropertyKind.File
        or WallpaperEnginePropertyKind.Directory;
}

public sealed record WallpaperEngineProjectInfo(
    string? Title,
    string ProjectJsonPath,
    string EntryFile,
    string DefaultPropertiesJson,
    bool SupportsAudioProcessing = false,
    IReadOnlyList<WallpaperEnginePropertyDefinition>? Properties = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? Localizations = null)
{
    public IReadOnlyList<WallpaperEnginePropertyDefinition> PropertyDefinitions =>
        Properties ?? [];

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LocalizationTable =>
        Localizations ?? EmptyLocalizations;

    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> EmptyLocalizations =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
}

public static class WallpaperEnginePropertySerializer
{
    public static string BuildEffectivePropertiesJson(
        WallpaperEngineProjectInfo project,
        WebView2ComponentSettings? settings,
        string? onlyPropertyKey = null)
    {
        ArgumentNullException.ThrowIfNull(project);

        var result = new JsonObject();
        var definitions = project.PropertyDefinitions;
        if (definitions.Count == 0)
        {
            if (onlyPropertyKey != null)
            {
                return "{}";
            }

            return string.IsNullOrWhiteSpace(project.DefaultPropertiesJson)
                ? "{}"
                : project.DefaultPropertiesJson;
        }

        foreach (var definition in definitions)
        {
            if (!definition.IsValueProperty)
            {
                continue;
            }

            if (onlyPropertyKey != null
                && !string.Equals(definition.Key, onlyPropertyKey, StringComparison.Ordinal))
            {
                continue;
            }

            var valueNode = ResolveEffectiveValueNode(definition, settings?.WallpaperEngineProperties, settings?.WallpaperEngineFileProperties);
            if (valueNode == null && definition.Kind is not (WallpaperEnginePropertyKind.File or WallpaperEnginePropertyKind.Directory))
            {
                continue;
            }

            var propObject = ParseRawDefinitionObject(definition.RawDefinitionJson);
            propObject["value"] = valueNode ?? JsonValue.Create(string.Empty);
            result[definition.Key] = propObject;
        }

        return result.ToJsonString();
    }

    public static Dictionary<string, JsonElement> BuildEffectiveValueMap(
        WallpaperEngineProjectInfo project,
        WebView2ComponentSettings? settings) =>
        BuildValueMap(project, settings?.WallpaperEngineProperties, settings?.WallpaperEngineFileProperties);

    internal static Dictionary<string, JsonElement> BuildBaseValueMap(
        WallpaperEngineProjectInfo project,
        WebView2ComponentSettings.BaseValueView? settings) =>
        BuildValueMap(project, settings?.WallpaperEngineProperties, settings?.WallpaperEngineFileProperties);

    private static Dictionary<string, JsonElement> BuildValueMap(
        WallpaperEngineProjectInfo project,
        IReadOnlyDictionary<string, JsonElement>? properties,
        IReadOnlyDictionary<string, WallpaperEngineFileAsset>? files)
    {
        ArgumentNullException.ThrowIfNull(project);

        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var definition in project.PropertyDefinitions)
        {
            if (!definition.IsValueProperty)
            {
                continue;
            }

            var node = ResolveEffectiveValueNode(definition, properties, files);
            if (node != null)
            {
                using var doc = JsonDocument.Parse(node.ToJsonString());
                map[definition.Key] = doc.RootElement.Clone();
            }
            else if (definition.Kind is WallpaperEnginePropertyKind.File or WallpaperEnginePropertyKind.Directory)
            {
                using var doc = JsonDocument.Parse("\"\"");
                map[definition.Key] = doc.RootElement.Clone();
            }
        }

        return map;
    }

    private static JsonNode? ResolveEffectiveValueNode(
        WallpaperEnginePropertyDefinition definition,
        IReadOnlyDictionary<string, JsonElement>? properties,
        IReadOnlyDictionary<string, WallpaperEngineFileAsset>? files)
    {
        if (definition.Kind == WallpaperEnginePropertyKind.File)
        {
            if (files != null && files.TryGetValue(definition.Key, out var fileAsset)
                && !string.IsNullOrWhiteSpace(fileAsset.BlobId))
            {
                var virtualValue = WebView2ComponentSettings.BuildVirtualBlobPropertyValue(fileAsset.BlobId, fileAsset.FileName);
                return JsonValue.Create(virtualValue);
            }

            return JsonValue.Create(string.Empty);
        }

        if (definition.Kind == WallpaperEnginePropertyKind.Directory)
        {
            return JsonValue.Create(string.Empty);
        }

        if (properties != null && properties.TryGetValue(definition.Key, out var overrideElement))
        {
            return JsonNode.Parse(overrideElement.GetRawText());
        }

        if (definition.DefaultValue is { } defaultElement)
        {
            return JsonNode.Parse(defaultElement.GetRawText());
        }

        return definition.Kind switch
        {
            WallpaperEnginePropertyKind.Bool => JsonValue.Create(false),
            WallpaperEnginePropertyKind.Slider => JsonValue.Create(definition.Min ?? 0d),
            WallpaperEnginePropertyKind.Color => JsonValue.Create("1 1 1"),
            WallpaperEnginePropertyKind.Combo => definition.Options.Count > 0
                ? JsonNode.Parse(definition.Options[0].RawValue.GetRawText())
                : JsonValue.Create(string.Empty),
            WallpaperEnginePropertyKind.TextInput => JsonValue.Create(string.Empty),
            _ => null
        };
    }

    private static JsonObject ParseRawDefinitionObject(string rawJson)
    {
        if (!string.IsNullOrWhiteSpace(rawJson))
        {
            try
            {
                if (JsonNode.Parse(rawJson) is JsonObject parsed)
                {
                    return parsed;
                }
            }
            catch (JsonException)
            {
            }
        }

        return new JsonObject();
    }
}
