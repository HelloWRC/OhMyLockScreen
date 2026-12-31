int passed = 0;

void Run(string name, Action test)
{
    using var environment = new TestEnvironment();
    test();
    passed++;
    Console.WriteLine($"PASS: {name}");
}

async Task RunAsync(string name, Func<Task> test)
{
    using var environment = new TestEnvironment();
    await test();
    passed++;
    Console.WriteLine($"PASS: {name}");
}

if (args.Length == 0 || args.Contains("--managed-only"))
{
    ManagedPropertyTests.Run(Run);
    JsDriverTests.Run(Run);
    await RunAsync("JS drivers survive actual scene export and import without active overrides", JsDriverTests.PackageAsync);
    if (args.Contains("--managed-only")) return;
}

if (args.Contains("--drivers-only") || args.Contains("--drivers-benchmark"))
{
    JsDriverTests.Run(Run);
    await RunAsync("JS drivers survive actual scene export and import without active overrides", JsDriverTests.PackageAsync);
    if (args.Contains("--drivers-benchmark"))
    {
        Run("JS driver benchmark", JsDriverTests.Measure);
    }
    return;
}

if (args.Length == 0 || args.Contains("--desktop-only"))
{
    await DesktopLifecycleTests.RunAsync(RunAsync);
    if (args.Contains("--desktop-only")) return;
}

if (args.Length == 0 || args.Contains("--rpc-only"))
{
    await RpcConnectionTests.RunAsync(RunAsync);
    if (args.Contains("--rpc-only")) return;
}

if (args.Length == 0 || args.Contains("--file-logging-only"))
{
    await FileLoggingTests.RunAsync(RunAsync);
    if (args.Contains("--file-logging-only")) return;
}

if (args.Length == 0 || args.Contains("--ruleset-only"))
{
    RulesetTests.Run(Run);
    if (args.Contains("--ruleset-only")) return;
}
if (args.Contains("--spectrum-only"))
{
    AudioSpectrumTests.Run(Run);
    await AudioSpectrumTests.RunAsync(RunAsync);
    Console.WriteLine($"All {passed} spectrum checks passed using isolated settings and simulated audio.");
    return;
}

if (args.Contains("--media-only"))
{
    MediaTests.Run(Run);
    await MediaTests.RunAsync(RunAsync);
    Console.WriteLine($"All {passed} media checks passed using isolated settings and simulated sessions.");
    return;
}

if (args.Contains("--system-status-only"))
{
    SystemStatusTests.Run(Run);
    await SystemStatusTests.RunAsync(RunAsync);
    Console.WriteLine($"All {passed} system status checks passed using isolated settings and simulated sources.");
    return;
}

if (args.Contains("--weather-only"))
{
    WeatherTests.Run(Run);
    await WeatherTests.RunAsync(RunAsync);
    Console.WriteLine($"All {passed} weather checks passed using isolated settings and simulated sources.");
    return;
}

if (args.Contains("--brush-only"))
{
    BrushSerializationTests.Run(Run);
    BrushEditorTests.Run(Run);
    Console.WriteLine($"All {passed} brush serialization checks passed using simulated UWP values.");
    return;
}

if (args.Contains("--converter-only"))
{
    EditorConverterTests.Run(Run);
    Console.WriteLine($"All {passed} editor converter checks passed using simulated UWP values.");
    return;
}

if (args.Contains("--toast-only"))
{
    ToastTests.Run(Run);
    await InfrastructureTests.RunLoopbackProxyAsync(RunAsync);
    Console.WriteLine($"All {passed} toast checks passed using simulated UWP views and a manual clock.");
    return;
}

if (args.Contains("--update-only"))
{
    await AppUpdateTests.RunAsync(Run, RunAsync);
    Console.WriteLine($"All {passed} app update checks passed using simulated Store and UWP lifecycles.");
    return;
}

if (args.Contains("--lock-screen-provider-only"))
{
    LockScreenReplacementTests.Run(Run);
    await LockScreenReplacementTests.RunAsync(RunAsync);
    Console.WriteLine($"All {passed} lock-screen replacement checks passed using a fake helper client.");
    return;
}

if (args.Contains("--mcp-only"))
{
    await McpServerTests.RunAsync(Run, RunAsync);
    await McpSceneToolsTests.RunAsync(Run, RunAsync);
    Console.WriteLine($"All {passed} MCP server checks passed using real HTTP.sys Split-Queue and loopback guards.");
    return;
}

if (args.Contains("--startup-telemetry-only"))
{
    await StartupTelemetryTests.RunAsync(RunAsync);
    Console.WriteLine($"All {passed} startup telemetry checks passed.");
    return;
}

if (args.Contains("--frame-rate-only"))
{
    FrameRateMetricsTests.Run(Run);
    Console.WriteLine($"All {passed} frame rate checks passed.");
    return;
}

if (args.Contains("--activation-only"))
{
    await InfrastructureTests.RunOobeAsync(RunAsync);
    await InfrastructureTests.RunActivationRoutingAsync(RunAsync);
    await InfrastructureTests.RunDesktopMicaBackdropAsync(RunAsync);
    await InfrastructureTests.RunFileActivationRoutingAsync(RunAsync);
    await InfrastructureTests.RunEditorWindowRecoveryAsync(RunAsync);
    await InfrastructureTests.RunEditorRecoveryExitAsync(RunAsync);
    await InfrastructureTests.RunEditorRelaunchAsync(RunAsync);
    await InfrastructureTests.RunShellExperienceRecoveryAsync(RunAsync);
    return;
}

if (args.Contains("--wallpaper-engine-only"))
{
    await WallpaperEngineImportTests.RunAsync(RunAsync);
    return;
}

if (args.Contains("--scene-management-only"))
{
    SceneTests.RunListMotion(Run);
    SceneTests.RunPreviewCardMotion(Run);
    SceneTests.RunPreviewCardInteraction(Run);
    await SceneTests.RunManagementAsync(RunAsync);
    return;
}

if (args.Contains("--multi-monitor-only"))
{
    MultiMonitorBindingTests.Run(Run);
    Console.WriteLine($"All {passed} multi-monitor checks passed using simulated display topologies and isolated settings.");
    return;
}

if (args.Contains("--parallax-only"))
{
    SceneTests.RunBackgroundParallax(Run);
    BackgroundParallaxTests.Run(Run);
    LayerParallaxTests.Run(Run);
    Console.WriteLine($"All {passed} parallax checks passed using isolated scenes and simulated UWP input.");
    return;
}

if (args.Contains("--scene-only"))
{
    EditorPanelTests.Run(Run);
    SceneTests.RunListMotion(Run);
    SceneTests.RunPreviewCardMotion(Run);
    SceneTests.RunPreviewCardInteraction(Run);
    await SceneTests.RunManagementAsync(RunAsync);
    await SceneTests.RunAsync(Run, RunAsync);
    await SceneMediaImportTests.RunAsync(RunAsync);
    await WallpaperEngineImportTests.RunAsync(RunAsync);
    await SceneBlobStorageTests.RunAsync(RunAsync);
    BackgroundParallaxTests.Run(Run);
    LayerParallaxTests.Run(Run);
    Console.WriteLine($"All {passed} scene checks passed using independent temporary scene folders and simulated UWP views.");
    return;
}

if (args.Contains("--webview-security-only"))
{
    WebView2SecurityTests.Run(Run);
    Console.WriteLine($"All {passed} WebView2 security checks passed.");
    return;
}

if (args.Contains("--webview-local-only"))
{
    await WebView2LocalPackageTests.RunAsync(Run, RunAsync);
    Console.WriteLine($"All {passed} WebView2 local package checks passed.");
    return;
}

if (args.Contains("--dismissal-only"))
{
    await DismissalTests.RunAsync(Run, RunAsync);
    Console.WriteLine($"All {passed} dismissal checks passed using simulated UWP views and animations.");
    return;
}

if (args.Contains("--video-only"))
{
    VideoBackgroundTests.Run(Run);
    VideoComponentTests.Run(Run);
    Console.WriteLine($"All {passed} video checks passed using simulated VideoSurface and UWP views.");
    return;
}

if (args.Contains("--system-background-only"))
{
    await SystemBackgroundTests.RunAsync(Run, RunAsync);
    Console.WriteLine($"All {passed} system background checks passed using simulated UWP images and windows.");
    return;
}

if (args.Contains("--transform-only"))
{
    TransformFeatureTests.Run(Run);
    Console.WriteLine($"All {passed} transform checks passed using simulated UWP controls.");
    return;
}

if (args.Contains("--shadow-only"))
{
    ShadowFeatureTests.Run(Run);
    Console.WriteLine($"All {passed} shadow checks passed using simulated UWP controls.");
    return;
}

if (args.Contains("--opacity-only"))
{
    OpacityFeatureTests.Run(Run);
    Console.WriteLine($"All {passed} opacity checks passed using simulated UWP controls.");
    return;
}

if (args.Contains("--stroke-only"))
{
    StrokeFeatureTests.Run(Run);
    Console.WriteLine($"All {passed} stroke checks passed using simulated UWP controls.");
    return;
}

if (args.Contains("--decorator-only"))
{
    ChainedDecoratorTests.Run(Run);
    Console.WriteLine($"All {passed} chained decorator checks passed using simulated UWP controls.");
    return;
}

if (args.Contains("--binding-only"))
{
    ChainedDecoratorTests.Run(Run);
    DependencyPropertyBindingTests.Run(Run);
    LayoutFeatureTests.Run(Run);
    TransformFeatureTests.Run(Run);
    LayerParallaxTests.Run(Run);
    BackgroundFeatureTests.Run(Run);
    BorderFeatureTests.Run(Run);
    StrokeFeatureTests.Run(Run);
    ShadowFeatureTests.Run(Run);
    OpacityFeatureTests.Run(Run);
    ForegroundFeatureTests.Run(Run);
    ThemeFeatureTests.Run(Run);
    TypographyFeatureTests.Run(Run);
    Console.WriteLine($"All {passed} property binding checks passed using simulated UWP controls.");
    return;
}

if (args.Contains("--component-only"))
{
    ComponentTests.Run(Run);
    Console.WriteLine($"All {passed} component checks passed using simulated UWP controls.");
    return;
}

if (args.Contains("--presenter-feature-only"))
{
    PresenterFeatureTests.Run(Run);
    Console.WriteLine($"All {passed} presenter feature checks passed using simulated UWP controls.");
    return;
}

if (args.Contains("--feature-only"))
{
    FeatureTests.Run(Run);
    Console.WriteLine($"All {passed} feature checks passed using temporary settings and simulated UWP controls.");
    return;
}

if (args.Contains("--layout-only"))
{
    LayoutTests.Run(Run);
    AlignmentSnappingTests.Run(Run);
    Console.WriteLine($"All {passed} layout checks passed using temporary settings and simulated UWP panels.");
    return;
}

await InfrastructureTests.RunOobeAsync(RunAsync);
await InfrastructureTests.RunActivationRoutingAsync(RunAsync);
await InfrastructureTests.RunDesktopMicaBackdropAsync(RunAsync);
await InfrastructureTests.RunFileActivationRoutingAsync(RunAsync);
await InfrastructureTests.RunEditorWindowRecoveryAsync(RunAsync);
await InfrastructureTests.RunEditorRecoveryExitAsync(RunAsync);
await InfrastructureTests.RunEditorRelaunchAsync(RunAsync);
await InfrastructureTests.RunShellExperienceRecoveryAsync(RunAsync);
await InfrastructureTests.RunAsync(Run, RunAsync);
await StartupTelemetryTests.RunAsync(RunAsync);
FrameRateMetricsTests.Run(Run);
LockScreenReplacementTests.Run(Run);
await LockScreenReplacementTests.RunAsync(RunAsync);
AudioSpectrumTests.Run(Run);
await AudioSpectrumTests.RunAsync(RunAsync);
SystemStatusTests.Run(Run);
await SystemStatusTests.RunAsync(RunAsync);
WeatherTests.Run(Run);
await WeatherTests.RunAsync(RunAsync);
MediaTests.Run(Run);
await MediaTests.RunAsync(RunAsync);
BrushSerializationTests.Run(Run);
BrushEditorTests.Run(Run);
ToastTests.Run(Run);
await InfrastructureTests.RunLoopbackProxyAsync(RunAsync);
await AppUpdateTests.RunAsync(Run, RunAsync);
ComponentTests.Run(Run);
ChainedDecoratorTests.Run(Run);
DependencyPropertyBindingTests.Run(Run);
LayoutFeatureTests.Run(Run);
TransformFeatureTests.Run(Run);
BackgroundFeatureTests.Run(Run);
BorderFeatureTests.Run(Run);
ForegroundFeatureTests.Run(Run);
ThemeFeatureTests.Run(Run);
TypographyFeatureTests.Run(Run);
FeatureTests.Run(Run);
StrokeFeatureTests.Run(Run);
ShadowFeatureTests.Run(Run);
OpacityFeatureTests.Run(Run);
LayoutTests.Run(Run);
AlignmentSnappingTests.Run(Run);
EditorConverterTests.Run(Run);
EditorPanelTests.Run(Run);
SceneTests.RunListMotion(Run);
SceneTests.RunPreviewCardMotion(Run);
SceneTests.RunPreviewCardInteraction(Run);
MultiMonitorBindingTests.Run(Run);
await SceneTests.RunManagementAsync(RunAsync);
await SceneTests.RunAsync(Run, RunAsync);
await SceneMediaImportTests.RunAsync(RunAsync);
await WallpaperEngineImportTests.RunAsync(RunAsync);
await SceneBlobStorageTests.RunAsync(RunAsync);
await DismissalTests.RunAsync(Run, RunAsync);
WebView2SecurityTests.Run(Run);
await WebView2LocalPackageTests.RunAsync(Run, RunAsync);
VideoBackgroundTests.Run(Run);
VideoComponentTests.Run(Run);
BackgroundParallaxTests.Run(Run);
LayerParallaxTests.Run(Run);
LayerLockScreenAnimationTests.Run(Run);
await SystemBackgroundTests.RunAsync(Run, RunAsync);
await McpServerTests.RunAsync(Run, RunAsync);
await McpSceneToolsTests.RunAsync(Run, RunAsync);
Console.WriteLine($"All {passed} checks passed using temporary settings and simulated UWP views and animations.");
