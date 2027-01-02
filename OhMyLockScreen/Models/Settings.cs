using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core.Plugins.Market;
using OhMyLockScreen.Models.Display;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Models.Weather;
using System.Text.Json.Serialization;

namespace OhMyLockScreen.Models;

public enum VideoIdlePauseMode
{
    Always,
    OnBattery,
    Never
}

public enum JsDriverFrameRate
{
    FollowRefreshRate,
    Fps60,
    Fps30
}

/// <summary>应用设置。在此添加使用 SetProperty 通知变更的持久化属性。</summary>
public partial class Settings : ObservableObject
{
    [ObservableProperty]
    private bool _isOobeCompleted;
    [ObservableProperty]
    [property: JsonConverter(typeof(SceneIdJsonConverter))]
    private Guid? _activeSceneId;
    [ObservableProperty]
    [property: JsonConverter(typeof(SceneIdJsonConverter))]
    private Guid? _lastEditedSceneId;
    [ObservableProperty]
    private bool _compatibilityUnlockMode;
    [ObservableProperty]
    private bool _enableMicaBackdrop = true;
    [ObservableProperty]
    private JsDriverFrameRate _jsDriverFrameRatePluggedIn = JsDriverFrameRate.FollowRefreshRate;
    [ObservableProperty]
    private JsDriverFrameRate _jsDriverFrameRateOnBattery = JsDriverFrameRate.Fps30;
    [ObservableProperty]
    private VideoIdlePauseMode _videoIdlePauseMode = VideoIdlePauseMode.OnBattery;

    private int _videoIdleTimeoutMinutes = 5;

    public int VideoIdleTimeoutMinutes
    {
        get => _videoIdleTimeoutMinutes;
        set => SetProperty(ref _videoIdleTimeoutMinutes, Math.Max(1, value));
    }

    [ObservableProperty]
    private WeatherLocation _weatherLocation = new();
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private WeatherIconStyle? _weatherIconStyle;
    [ObservableProperty]
    private string? _weatherIconId;
    [ObservableProperty]
    private WeatherReading? _lastWeatherInfo;
    [ObservableProperty]
    private bool _autoRefreshWeatherLocation;
    [ObservableProperty]
    private string _excludedWeatherAlerts = string.Empty;
    [ObservableProperty]
    private string? _editorCanvasResolution;
    [ObservableProperty]
    private Editor.EditorDockLayout _editorDockLayout = new();
    [ObservableProperty]
    private bool _enableMcpServer;
    [ObservableProperty]
    private bool _enableSentryTelemetry = true;
    [ObservableProperty]
    private string _sentryUid = App.TryNormalizeSentryUid(App.CurrentSentryUid, out var existingUid)
        ? existingUid
        : Guid.NewGuid().ToString("D");
    [ObservableProperty]
    private bool _autoCheckUpdates = true;
    [ObservableProperty]
    private bool _autoDownloadUpdates = true;
    [ObservableProperty]
    private bool _acceptedPluginNotice;
    private PluginSource[] _pluginSources = [];

    public PluginSource[] PluginSources
    {
        get => _pluginSources;
        set => SetProperty(ref _pluginSources, value?.Where(s => s != null && !string.IsNullOrWhiteSpace(s.Url)).ToArray() ?? []);
    }

    [ObservableProperty]
    private DateTimeOffset _lastPluginIndexRefresh;
    [ObservableProperty]
    private bool _notifyPluginUpdates = true;
    [ObservableProperty]
    private bool _autoUpdatePlugins;
    [ObservableProperty]
    private bool _isDebugOptionsEnabled;
    [ObservableProperty]
    private bool _showFrameRate;

    [JsonIgnore]
    public bool IsSensorDebugEnabled
    {
        get;
        set => SetProperty(ref field, IsDebugOptionsEnabled && value);
    }

    partial void OnIsDebugOptionsEnabledChanged(bool value)
    {
        if (!value)
        {
            IsSensorDebugEnabled = false;
        }
    }

    private List<MonitorSceneBinding> _monitorSceneBindings = [];

    public List<MonitorSceneBinding> MonitorSceneBindings
    {
        get => _monitorSceneBindings;
        set => SetProperty(ref _monitorSceneBindings, value?.Where(static b => b != null).ToList() ?? []);
    }

    private List<MonitorBindingProfile> _monitorBindingProfiles = [];

    public List<MonitorBindingProfile> MonitorBindingProfiles
    {
        get => _monitorBindingProfiles;
        set => SetProperty(ref _monitorBindingProfiles, value?.Where(static p => p != null).ToList() ?? []);
    }
}
