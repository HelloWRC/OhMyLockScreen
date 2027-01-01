using OhMyLockScreen.Shared.Controls.Editing;
// GPLv3 第 7 条的独立插件链接例外见仓库根目录 LICENSING.md。
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Core.Abstractions.Services.Plugins;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.Services.Plugins;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Core.Services.Logging;
using OhMyLockScreen.Services.Rules;
using OhMyLockScreen.Controls.Rules;
using OhMyLockScreen.Models.Rules;
using OhMyLockScreen.Shared.Abstractions.Services;
using OhMyLockScreen.Services.Features.Visibility;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.ViewModels;
using OhMyLockScreen.Hosting;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Diagnostics;
using OhMyLockScreen.Services.Display;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;
using Windows.Storage;
using OhMyLockScreen.Services.Features.Animation;
using OhMyLockScreen.Services.Features.Layout;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Extensions.FeatureHost;
using OhMyLockScreen.Services.Media;
using OhMyLockScreen.Shared.Abstractions.Services.Media;
using OhMyLockScreen.Services.SystemStatus;
using OhMyLockScreen.Shared.Abstractions.Services.SystemStatus;
using OhMyLockScreen.Services.Sensors;
using OhMyLockScreen.Shared.Abstractions.Services.Sensors;
using OhMyLockScreen.Services.Audio;
using OhMyLockScreen.Services.LockScreenProvider;
using OhMyLockScreen.Services.Http;
using OhMyLockScreen.Services.Mcp;
using OhMyLockScreen.Services.Mcp.Tools;
using OhMyLockScreen.Shared.Extensions.Mcp;
using OhMyLockScreen.Services.Scripting;
using OhMyLockScreen.Services.Scripting.Drivers;
using OhMyLockScreen.Services.Update;
using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Abstractions.Services.Update;
using OhMyLockScreen.Core.Abstractions.Services.Audio;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;
using OhMyLockScreen.Core.Abstractions.Services.Http;
using OhMyLockScreen.Core.Abstractions.Services.WallpaperEngine;
using OhMyLockScreen.Core.Extensions.Rpc;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using OhMyLockScreen.Shared.Extensions.Registry;
using OhMyLockScreen.Shared.Models.Editor;
using OhMyLockScreen.Shared.Services.Registry;
using OhMyLockScreen.Shared.Abstractions.Services.Weather;
using OhMyLockScreen.Shared.Models.Weather;
using OhMyLockScreen.Views.SettingsPages;
using OhMyLockScreen.Views.Editor;
using Windows.UI.Xaml;

namespace OhMyLockScreen;

public sealed partial class App
{
    private static string GetSettingsPath() =>
        Path.Combine(ApplicationData.Current.LocalFolder.Path, "Settings.json");

    private static IHost CreateHost() => BuildHost(null);

    internal static IHost BuildHost(IDesktopClientRpc? desktop, bool screenSaver = false)
    {
        var hostCreateStart = Stopwatch.GetTimestamp();
        var polyStart = Stopwatch.GetTimestamp();
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(App).Assembly);
        StartupTelemetry.RecordPreHostStage(StartupTelemetry.StageHostCreateJsonPolymorphic, polyStart);

        var settingsPath = GetSettingsPath();
        // 插件在 Build 期间注册，此时宿主的 ILoggerFactory 还不可用。与后续服务共用同一个日志文件。
        var fileLogger = new FileLoggerProvider(
            Path.Combine(ApplicationData.Current.LocalFolder.Path, FileLoggerProvider.DirectoryName),
            TimeProvider.System, LogSource.App);
        var builder = new HostBuilder()
            .ConfigureLogging(logging =>
            {
                logging.AddDebug();
                logging.AddFilter<FileLoggerProvider>(null, FileLoggerProvider.MinimumLevel);
                logging.Services.AddSingleton<ILoggerProvider>(_ => fileLogger);
            })
            .ConfigureServices(services => ConfigureServices(services, desktop, screenSaver))
            .ConfigureServices((context, services) => ConfigurePlugins(context, services, fileLogger, desktop != null));

        try
        {
            var sentryPrecheckStart = Stopwatch.GetTimestamp();
            if (desktop == null) ConfigureSentryHost(builder, settingsPath);
            StartupTelemetry.RecordPreHostStage(StartupTelemetry.StageHostCreateSentryPrecheck, sentryPrecheckStart);

            var hostBuildStart = Stopwatch.GetTimestamp();
            var host = builder.Build();
            _ = host.Services.GetRequiredService<PluginLease>();
            StartupTelemetry.RecordPreHostStage(StartupTelemetry.StageHostCreateBuild, hostBuildStart);
            StartupTelemetry.RecordPreHostStage(StartupTelemetry.StageHostCreate, hostCreateStart);
            return host;
        }
        catch
        {
            fileLogger.Dispose();
            throw;
        }
    }

    private sealed class PluginLease(FileStream lease) : IDisposable
    {
        public void Dispose() => lease.Dispose();
    }

    private static void ConfigurePlugins(HostBuilderContext context, IServiceCollection services, ILoggerProvider logging, bool desktop)
    {
        var catalog = new PluginCatalog(ApplicationData.Current.LocalFolder.Path,
            logging.CreateLogger(typeof(PluginCatalog).FullName!));
        services.AddSingleton(catalog);

        var lease = catalog.JoinRuntime(desktop);
        services.AddSingleton(_ => new PluginLease(lease));
        var configs = desktop ? Path.Combine(ApplicationData.Current.LocalFolder.Path, "DesktopPluginConfigs") : catalog.ConfigsPath;
        var resources = logging.CreateLogger(typeof(PluginXamlResources).FullName!);
        PluginLoader.Initialize(context, services, catalog.Plugins, configs, false,
            (assembly, plugin) => PluginXamlResources.Register(plugin.Manifest.Id, plugin.DirectoryPath, assembly, resources),
            assembly => PluginXamlResources.Unregister(assembly, resources),
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly,
            logging.CreateLogger(typeof(PluginLoader).FullName!));
        if (!desktop) catalog.ReadPendingChanges();
    }

    private static void ConfigureEditorServices(IServiceCollection services)
    {
        services.AddSingleton<PluginMarketService>();
        services.AddRpcService<IFutariNoPluginRpc>();
        services.AddRpcService<IDesktopHostRpc>();
        services.AddSingleton<IStoreUpdateSource, WindowsStoreUpdateSource>();
        services.AddSingleton<AppUpdateService>();
        services.AddSingleton<IAppUpdateService>(provider => provider.GetRequiredService<AppUpdateService>());
        services.AddRpcService<ILockScreenProviderRpc>();
        services.AddRpcService<ILockScreenUnlockRpc>();
        services.AddRpcService<IHttpQueueRpc>();
        services.AddRpcService<IWallpaperEngineLibraryRpc>();
        services.AddSingleton<ILockScreenUnlockService, LockScreenUnlockService>();
        services.AddSingleton<LockScreenReplacementService>();
        services.AddSingleton<DiagnosticService>();
        services.AddSingleton(_ => new LoopbackProxyDetector(new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        })
        {
            Timeout = TimeSpan.FromSeconds(5)
        }));
        services.AddSingleton<IWallpaperEngineLibraryService, WallpaperEngineLibraryService>();
        services.AddSingleton<WallpaperEngineImportService>();
        services.AddSingleton<ScenePackageImportQueue>();
        services.AddSingleton<SceneEditorSessionService>();
        services.AddSingleton<ISceneEditorSessionService>(provider => provider.GetRequiredService<SceneEditorSessionService>());
        services.AddSingleton<McpSchemaExporter>();
        services.AddSingleton<ScriptService>();
        services.AddSingleton<IScriptService>(provider => provider.GetRequiredService<ScriptService>());
        services.AddLocalHttpServer()
            .AddMcpServerFoundation()
            .AddMcpTools<AppInfoMcpTools>()
            .AddMcpTools<SceneRegistryMcpTools>()
            .AddMcpTools<SceneSchemaMcpTools>()
            .AddMcpTools<SceneScriptMcpTools>()
            .AddMcpTools<SceneBlobMcpTools>()
            .AddMcpTools<SceneScreenshotMcpTools>();
        services.AddTransient<SceneManagerViewModel>();
        services.AddTransient<SceneEditorViewModel>();
        InspectorSearchRegistrations.AddInspectorSearch(services);
        services.AddSingleton<PropertySearchIndex>();
        services.AddSingleton(provider => new InspectorSearch(
            provider.GetRequiredService<PropertySearchIndex>(),
            provider.GetRequiredService<FeatureRegistryService>(),
            typeof(LayoutPanelSettingsControl)));
        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<SettingsService>();
            return new EditorPanelRegistry(provider.GetServices<EditorPanelRegistration>())
            {
                IsAvailable = panel => panel.PageType != typeof(ManagedPropertiesPanel) || settings.Settings.IsDebugOptionsEnabled
            };
        });
        services.AddEditorPanel<SceneTreePanel>();
        services.AddEditorPanel<ComponentLibraryPanel>();
        services.AddEditorPanel<InspectorPanel>();
        services.AddEditorPanel<JsDriverPanel>();
        services.AddEditorPanel<ErrorListPanel>();
        services.AddEditorPanel<ManagedPropertiesPanel>();
        services.AddSettingsPage<GeneralSettingsPage>();
        services.AddSettingsPage<WeatherSettingsPage>();
        services.AddSettingsPage<AboutSettingsPage>();
        services.AddSettingsPage<DebugSettingsPage>();
        services.AddSettingsPage<SystemStatusIconsSettingsPage>();
        services.AddSettingsPage<PluginsSettingsPage>();
    }

    internal static void ConfigureServices(IServiceCollection services, IDesktopClientRpc? desktop, bool screenSaver)
    {
        services.AddWeatherIconTemplate(WeatherIconIds.Lucide, "Lucide（默认）", "LucideWeatherIconTemplate");
        services.AddWeatherIconTemplate(WeatherIconIds.FluentDesign, "Fluent Design", "FluentDesignWeatherIconTemplate");
        services.AddWeatherIconTemplate(WeatherIconIds.SimpleText, "纯文本", "SimpleTextWeatherIconTemplate");
        services.AddSingleton<IHostLifetime, UwpHostLifetime>();
        services.AddFutariNo(screenSaver);
        if (desktop != null) services.AddSingleton(desktop);
        else ConfigureEditorServices(services);
        services.AddRpcService<IAudioSpectrumRpc>();
        services.AddSingleton(provider => new SettingsService(provider.GetRequiredService<ILogger<SettingsService>>(), GetSettingsPath())
        {
            ReadOnly = desktop != null
        });
        services.AddSingleton(provider => new SceneService(provider.GetRequiredService<SettingsService>(), provider.GetRequiredService<ILogger<SceneService>>(), ApplicationData.Current.LocalFolder.Path));
        services.AddSingleton<ISceneService>(provider => provider.GetRequiredService<SceneService>());
        services.AddSingleton<ISceneBlobStorageService, SceneBlobStorageService>();
        services.AddSingleton(_ => new WebPackageCacheService(Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "wvc")));
        services.AddSingleton(TimeProvider.System);
        services.AddJsDrivers();
        var uiDispatcher = Window.Current?.Dispatcher;
        services.AddSingleton(provider => new WeatherService(provider.GetRequiredService<SettingsService>(),
            new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }),
            provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<WeatherService>>(),
            uiDispatcher));
        services.AddSingleton<IWeatherService>(provider => provider.GetRequiredService<WeatherService>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<WeatherService>());
        services.AddSingleton<IAudioSpectrumSource, WindowsAudioSpectrumSource>();
        services.AddSingleton<AudioSpectrumService>();
        services.AddSingleton<IAudioSpectrumService>(provider => provider.GetRequiredService<AudioSpectrumService>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<AudioSpectrumService>());
        services.AddSingleton<ISystemStatusSource, WindowsSystemStatusSource>();
        services.AddSingleton<SystemStatusService>();
        services.AddSingleton<ISystemStatusService>(provider => provider.GetRequiredService<SystemStatusService>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<SystemStatusService>());
        services.AddSingleton<IAccelerometerSource, WindowsAccelerometerSource>();
        services.AddSingleton<AccelerometerService>();
        services.AddSingleton<IAccelerometerService>(provider => provider.GetRequiredService<AccelerometerService>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<AccelerometerService>());
        services.AddSingleton<IMediaSessionSource, WindowsMediaSessionSource>();
        services.AddSingleton<MediaStateService>();
        services.AddSingleton<IMediaStateService>(provider => provider.GetRequiredService<MediaStateService>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<MediaStateService>());
        services.AddSingleton<FontCatalogService>();
        services.AddSingleton<IEditorFontCatalog>(provider => provider.GetRequiredService<FontCatalogService>());
        services.AddSingleton<IPrimaryDisplayService, WindowsPrimaryDisplayService>();
        services.AddSingleton<IDisplayTopologyService, WindowsDisplayTopologyService>();
        services.AddSingleton<MonitorSceneBindingService>();
        services.AddSingleton<IMonitorSceneBindingService>(provider => provider.GetRequiredService<MonitorSceneBindingService>());
        services.AddSingleton<ComponentRegistryService>();
        services.AddSingleton<FeatureRegistryService>();
        services.AddSingleton<IFeatureService, FeatureService>();
        services.AddSingleton<IComponentsService, ComponentsService>();
        // Components
        services.AddComponent<TextComponent, GeneratedComponentSettingsControl>();
        services.AddComponent<ClockComponent, ClockSettingsControl>();
        services.AddComponent<DateComponent, DateSettingsControl>();
        services.AddComponent<CountdownComponent, CountdownSettingsControl>();
        services.AddComponent<WeatherComponent, GeneratedComponentSettingsControl>();
        services.AddComponent<SystemStatusComponent, GeneratedComponentSettingsControl>();
        services.AddComponent<AudioSpectrumComponent, GeneratedComponentSettingsControl>();
        services.AddComponent<VideoComponent, VideoSettingsControl>();
        services.AddComponent<WebView2Component, WebView2SettingsControl>();
        services.AddComponent<ContainerComponent, ContainerSettingsControl>();
        services.AddComponent<ViewboxComponent, ViewboxSettingsControl>();
        services.AddComponent<MediaComponent, GeneratedComponentSettingsControl>();
        services.AddComponent<MediaTextComponent, GeneratedComponentSettingsControl>();
        services.AddComponent<MediaControllerComponent, GeneratedComponentSettingsControl>();
        services.AddComponent<MediaCoverComponent, GeneratedComponentSettingsControl>();
        services.AddComponent<MediaProgressComponent, GeneratedComponentSettingsControl>();
        services.AddSingleton<IRulesetService, RulesetService>();
        services.AddRule<CurrentWeatherRuleSettings, CurrentWeatherRuleControl>(BuiltinRules.WeatherId, "当前天气是", "\uE706");
        services.AddRule<RainTimeRuleSettings, RainTimeRuleControl>(BuiltinRules.RainId, "距离降水开始/结束还剩", BuiltinRules.RainIcon);
        services.AddRule(BuiltinRules.HasSessionId, "有媒体会话时", "\uE93C");
        services.AddRule(BuiltinRules.PlayingId, "有媒体正在播放", "\uE768");
        services.AddRule<MediaFieldRuleSettings, MediaFieldRuleControl>(BuiltinRules.FieldId, "媒体字段是", "\uE8D6");
        services.AddHostedService<BuiltinRules>();
        services.AddFeature<HideByRulesFeature, HideByRulesSettingsControl>();
        // Features
        services.AddFeature<LayoutFeature, LayoutSettingsControl>();
        services.AddFeature<GridLayoutFeature>();
        services.AddFeature<TransformFeature, TransformSettingsControl>();
        services.AddFeature<Transform3DFeature, TransformSettingsControl>();
        services.AddFeature<CameraFeature>();
        services.AddFeature<ParallaxFeature, ParallaxSettingsControl>();
        services.AddFeature<Parallax3DFeature, ParallaxSettingsControl>();
        services.AddFeature<LockScreenAnimationFeature>();
        services.AddFeature<BackgroundFeature>();
        services.AddFeature<BorderFeature>();
        services.AddFeature<StrokeFeature, StrokeSettingsControl>();
        services.AddFeature<ShadowFeature, ShadowSettingsControl>();
        services.AddFeature<OpacityFeature, OpacitySettingsControl>();
        services.AddFeature<ForegroundFeature>();
        services.AddFeature<ThemeFeature>();
        services.AddFeature<TextFeature>();
        services.AddFeature<FontFeature>();
    }
}
