using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Text.Json.Serialization;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Models;

namespace OhMyLockScreen.Shared.Abstractions.Models;

public abstract partial class SettingsWithClientSettingsBase<TSettings> : ManagedObject
{
    [ObservableProperty]
    [property: JsonConverter(typeof(PluginSettingsConverter))]
    private TSettings? _settings;

    [JsonIgnore]
    public bool HasMissingSettings => Settings is IMissingPluginSettings;
    
    public T? TryGetSettings<T>() where T : class, TSettings => Settings as T;

    public T GetSettings<T>() where T : class, TSettings => TryGetSettings<T>() ?? throw new NullReferenceException();

    public T GetSettingsOrCreate<T>() where T : class, TSettings
    {
        var settings = TryGetSettings<T>();
        if (settings != null)
        {
            return settings;
        }

        Settings = settings = Activator.CreateInstance<T>();
        return settings;
    }

    public TSettings GetSettingsOrCreate(Type type)
    {
        if (Settings != null && type.IsInstanceOfType(Settings))
        {
            return Settings;
        }

        Settings = (TSettings)Activator.CreateInstance(type)!;
        return Settings;
    }
}
