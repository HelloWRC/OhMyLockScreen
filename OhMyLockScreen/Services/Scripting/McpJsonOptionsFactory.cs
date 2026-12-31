using System.Text.Json;
using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Shared.Helpers.Serialization;

namespace OhMyLockScreen.Services.Scripting;

internal static class McpJsonOptionsFactory
{
    private static readonly object Sync = new();
    private static int _cachedVersion = -1;
    private static JsonSerializerOptions? _compactOptions;
    private static JsonSerializerOptions? _indentedOptions;

    internal static JsonSerializerOptions GetOptions(bool writeIndented = false)
    {
        var currentVersion = AutoJsonPolymorphicRegistrationHelper.RegistrationVersion;
        lock (Sync)
        {
            if (_compactOptions is null || _indentedOptions is null || _cachedVersion != currentVersion)
            {
                _compactOptions = CreateOptions(writeIndented: false);
                _indentedOptions = CreateOptions(writeIndented: true);
                _cachedVersion = currentVersion;
            }

            return writeIndented ? _indentedOptions : _compactOptions;
        }
    }

    private static JsonSerializerOptions CreateOptions(bool writeIndented) => new()
    {
        WriteIndented = writeIndented,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        TypeInfoResolver = AutoJsonPolymorphicRegistrationHelper.CreateJsonTypeInfoResolver(),
        Converters =
        {
            new PluginSettingsConverter(),
            new BrushJsonConverterFactory(),
            new ColorJsonConverter(),
            new ThicknessJsonConverter(),
            new CornerRadiusJsonConverter(),
            new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: true)
        }
    };
}
