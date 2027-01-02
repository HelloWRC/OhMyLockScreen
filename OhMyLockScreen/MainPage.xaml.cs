using Microsoft.Extensions.Logging;
using OhMyLockScreen.Controls;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Display;
using OhMyLockScreen.Services.LockScreenProvider;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using Sentry;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace OhMyLockScreen;

internal sealed record LockScreenNavigationArgs(
    double? InitialLoadingOpacity = null,
    bool SkipInitialReload = false);

/// <summary>Lock screen scene and animated dismissal to the system sign-in screen.</summary>
public sealed partial class MainPage : Page
{
    private static readonly TimeSpan UnlockSignalLeadTime = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan InitialBackgroundReadyTimeout = TimeSpan.FromMilliseconds(1500);

    private readonly ISceneService? _scenes;
    private readonly IDisplayTopologyService? _displayTopology;
    private readonly IMonitorSceneBindingService? _monitorBindings;
    private readonly ILockScreenUnlockService? _lockScreenUnlockService;
    private readonly LockScreenDismissalController _dismissal;
    private SecondaryLockScreenIslandManager? _secondaryIslands;
    private Window? _monitorWindow;
    private Guid _loadedPrimarySceneId;
    private Func<Task<bool>>? requestUnlock;
    private DispatcherTimer? unlockSignalTimer;
    private Task? unlockRequestTask;
    private CoreDispatcher? viewDispatcher;
    private CoreDispatcher? unlockSignalDispatcher;
    private App? dismissalApp;
    private bool _skipInitialReload;
    private bool isPageLoaded;
    private bool isHideLoadingScheduled;
    private bool _hasPlayedEntrance;
    private int _entranceRevealGeneration;
    private bool _isTrackingColdStart;
    private StartupTelemetry.StageScope? _revealDeferStage;

    internal bool IsDismissalStarted => _dismissal.IsDismissalStarted;

    public MainPage() : this(IAppHost.TryGetService<ILockScreenUnlockService>())
    {
    }

    internal MainPage(ILockScreenUnlockService? lockScreenUnlockService)
    {
        InitializeComponent();
        RootScenePresenter.ParallaxInputSurface = this;
        RootScenePresenter.VideoIdleTimeout = VideoIdlePolicy.Observe();
        _scenes = IAppHost.TryGetService<ISceneService>();
        _displayTopology = IAppHost.TryGetService<IDisplayTopologyService>();
        _monitorBindings = IAppHost.TryGetService<IMonitorSceneBindingService>();
        _lockScreenUnlockService = lockScreenUnlockService;
        _dismissal = new LockScreenDismissalController(
            this,
            RootScenePresenter,
            OnPreparingDismissal,
            OnDismissalAnimationStarted,
            CompleteDismissalAsync);
        RootScenePresenter.DismissalRequested += (_, _) => _dismissal.RequestDismissal();
        if (_scenes != null)
        {
            RootScenePresenter.PrepareEntranceAnimation();
        }
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is LockScreenNavigationArgs navigationArgs)
        {
            _skipInitialReload = navigationArgs.SkipInitialReload;
            if (navigationArgs.InitialLoadingOpacity is { } initialOpacity)
            {
                LoadingOverlay.PreserveHandoffOpacity(initialOpacity);
            }
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (isPageLoaded || IsDismissalStarted)
        {
            return;
        }

        isPageLoaded = true;
        _isTrackingColdStart = StartupTelemetry.TryMarkPageLoaded(nameof(MainPage));
        viewDispatcher = Window.Current.CoreWindow.Dispatcher;
        if (_scenes != null)
        {
            if (!_hasPlayedEntrance)
            {
                RootScenePresenter.PrepareEntranceAnimation();
            }

            if (_skipInitialReload)
            {
                _skipInitialReload = false;
                LoadActiveScene(_isTrackingColdStart);
            }
            else
            {
                RefreshActiveScene(_isTrackingColdStart);
            }

            _scenes.SceneSaved += OnSceneSaved;
            _scenes.ActiveSceneChanged += OnSceneSaved;
        }
        else
        {
            RootScenePresenter.CancelEntranceAnimation();
            LoadingOverlay.HideImmediate();
            CompleteColdStartIfTracking(StartupTelemetry.OutcomeOk, SpanStatus.Ok);
        }

        _dismissal.Attach(viewDispatcher);
        if (_monitorBindings != null && LockScreenHosting.IsWindowHostedByLockScreen())
        {
            // 单屏启动时没有副屏窗口可接收 WM_DISPLAYCHANGE，仍需监听随后接入的显示器。
            _monitorWindow = Window.Current;
            _monitorWindow.Closed += OnMonitorWindowClosed;
            _monitorBindings.BindingsChanged += OnMonitorConfigurationChanged;
            if (_displayTopology != null) _displayTopology.TopologyChanged += OnMonitorConfigurationChanged;
            RefreshMonitorScenes(initial: true);
        }
    }

    private void OnMonitorWindowClosed(object sender, CoreWindowEventArgs args) => DetachSceneSubscriptions();

    private async void OnMonitorConfigurationChanged(object? sender, EventArgs args)
    {
        if (viewDispatcher is not { } dispatcher) return;
        try
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (ReferenceEquals(viewDispatcher, dispatcher)) RefreshMonitorScenes(initial: false);
            });
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法调度锁屏显示器更新：{exception}");
        }
    }

    private void RefreshMonitorScenes(bool initial)
    {
        if (_monitorWindow == null || _monitorBindings == null || !isPageLoaded || IsDismissalStarted) return;
        try
        {
            var monitors = _monitorBindings.GetMonitors();
            if (!initial)
            {
                var primaryId = _monitorBindings.ResolvePrimarySceneId(monitors);
                if (primaryId != _loadedPrimarySceneId)
                {
                    LoadActiveScene(resolvedPrimaryId: primaryId);
                    // 主屏切换已经同步刷新了在运行的副屏。
                    if (_secondaryIslands != null) return;
                }
            }

            if (_secondaryIslands != null)
            {
                _secondaryIslands.RefreshMonitors(monitors);
                return;
            }

            if (!_monitorBindings.HasAnyConfiguredSecondaryBinding(monitors)) return;
            _secondaryIslands = new SecondaryLockScreenIslandManager(
                _monitorWindow, _scenes, _displayTopology, _monitorBindings, () => _dismissal.RequestDismissal());
            _ = _secondaryIslands.StartAsync();
        }
        catch (Exception exception)
        {
            IAppHost.TryGetService<ILogger<MainPage>>()?.LogWarning(exception, "无法更新锁屏显示器配置");
        }
    }

    private async void OnUnloaded(object sender, RoutedEventArgs e)
    {
        isPageLoaded = false;
        isHideLoadingScheduled = false;
        _hasPlayedEntrance = false;
        ++_entranceRevealGeneration;
        CompleteColdStartIfTracking(StartupTelemetry.OutcomeUnloaded, SpanStatus.Cancelled);
        _secondaryIslands?.Dispose();
        _secondaryIslands = null;
        RootScenePresenter.CancelEntranceAnimation();
        LoadingOverlay.HideImmediate();
        DetachSceneSubscriptions();
        await _dismissal.HandleUnloadedAsync();
    }

    private void DetachSceneSubscriptions()
    {
        if (_monitorWindow != null)
        {
            _monitorWindow.Closed -= OnMonitorWindowClosed;
            _monitorWindow = null;
            _monitorBindings!.BindingsChanged -= OnMonitorConfigurationChanged;
            if (_displayTopology != null) _displayTopology.TopologyChanged -= OnMonitorConfigurationChanged;
        }

        if (_scenes != null)
        {
            _scenes.SceneSaved -= OnSceneSaved;
            _scenes.ActiveSceneChanged -= OnSceneSaved;
        }

        viewDispatcher = null;
    }

    internal void RefreshActiveScene() => RefreshActiveScene(trackColdStart: false);

    private void RefreshActiveScene(bool trackColdStart)
    {
        using (trackColdStart ? StartupTelemetry.BeginStage(StartupTelemetry.StageLockScreenSceneReload, "Reload scene settings") : default)
        {
            try
            {
                _scenes?.Reload();
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"无法重新加载锁屏场景设置：{exception}");
            }
        }

        LoadActiveScene(trackColdStart);
    }

    private void LoadActiveScene(bool trackColdStart = false, Guid? resolvedPrimaryId = null)
    {
        try
        {
            if (_scenes != null)
            {
                var primarySceneId = resolvedPrimaryId ?? _monitorBindings?.ResolvePrimarySceneId() ?? _scenes.ActiveSceneId;
                _loadedPrimarySceneId = primarySceneId;
                var scene = LoadPrimaryScene(_scenes, primarySceneId, trackColdStart);
                if (scene == null)
                {
                    return;
                }

                if (trackColdStart)
                {
                    RecordSceneComplexityMetadata(scene);
                }

                using (trackColdStart ? StartupTelemetry.BeginStage(StartupTelemetry.StageLockScreenSceneMountLayout, "Mount scene visual tree and initial layout") : default)
                {
                    RootScenePresenter.Scene = scene;
                    RootScenePresenter.UpdateLayout();
                }

                _secondaryIslands?.ReloadActiveScene();
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法加载当前锁屏场景：{exception}");
        }
        finally
        {
            if (RootScenePresenter.Scene != null && viewDispatcher != null)
            {
                ScheduleHideLoadingOverlay(trackColdStart);
            }
            else
            {
                RootScenePresenter.CancelEntranceAnimation();
                LoadingOverlay.HideImmediate();
                if (trackColdStart)
                {
                    CompleteColdStartIfTracking(StartupTelemetry.OutcomeOk, SpanStatus.Ok);
                }
            }
        }
    }

    private SceneSettings? LoadPrimaryScene(ISceneService scenes, Guid id, bool trackColdStart)
    {
        using var stage = trackColdStart
            ? StartupTelemetry.BeginStage(StartupTelemetry.StageLockScreenSceneLoad, "Deserialize active SceneSettings")
            : default;
        try
        {
            return scenes.Load(id);
        }
        catch (Exception exception)
        {
            stage.Fail(exception);
            IAppHost.TryGetService<ILogger<MainPage>>()?.LogWarning(
                "无法读取主屏锁屏场景：{ErrorType}", exception.GetType().Name);
            if (RootScenePresenter.Scene?.SceneId == id)
            {
                return null;
            }

            if (trackColdStart)
            {
                StartupTelemetry.SetTag("startup.scene_fallback", "true");
            }

            return DefaultSceneFactory.CreateFallback();
        }
    }

    private static void RecordSceneComplexityMetadata(SceneSettings scene)
    {
        var backgroundMode = scene.Background.Mode switch
        {
            BackgroundMode.Video => "video",
            BackgroundMode.Image => string.IsNullOrWhiteSpace(scene.Background.ImageBlobId) ? "system_wallpaper" : "image",
            _ => "none"
        };
        StartupTelemetry.SetBackgroundMode(backgroundMode);
        var layerCount = scene.Layers.Count;
        var componentCount = 0;
        foreach (var layer in scene.Layers)
        {
            componentCount += layer.Children.Count;
        }

        StartupTelemetry.SetData("startup.scene.layer_count", layerCount);
        StartupTelemetry.SetData("startup.scene.component_count", componentCount);
    }

    private void ScheduleHideLoadingOverlay(bool trackColdStart = false)
    {
        if (!LoadingOverlay.IsLoading && _hasPlayedEntrance)
        {
            return;
        }

        var dispatcher = viewDispatcher;
        if (dispatcher == null)
        {
            RevealSceneEntrance();
            return;
        }

        if (isHideLoadingScheduled)
        {
            return;
        }

        isHideLoadingScheduled = true;
        var generation = ++_entranceRevealGeneration;
        var backgroundReady = RootScenePresenter.WaitForBackgroundReadyAsync();
        if (backgroundReady.IsCompleted)
        {
            if (trackColdStart)
            {
                using var bgStage = StartupTelemetry.BeginStage(StartupTelemetry.StageLockScreenBackgroundReady, "Initial background already ready");
                bgStage.SetData("background_already_ready", true);
                bgStage.SetData("background_timeout", false);
                StartupTelemetry.SetTag("startup.background_timeout", "false");
            }

            DispatchLowPriorityReveal(dispatcher, generation, trackColdStart);
        }
        else
        {
            _ = WaitForBackgroundAndRevealAsync(dispatcher, generation, backgroundReady, trackColdStart);
        }
    }

    private async Task WaitForBackgroundAndRevealAsync(
        CoreDispatcher dispatcher,
        int generation,
        Task backgroundReady,
        bool trackColdStart)
    {
        var backgroundStage = trackColdStart
            ? StartupTelemetry.BeginStage(StartupTelemetry.StageLockScreenBackgroundReady, "Wait for initial background media ready")
            : (StartupTelemetry.StageScope?)null;
        try
        {
            var completed = await Task.WhenAny(backgroundReady, Task.Delay(InitialBackgroundReadyTimeout)).ConfigureAwait(false);
            if (backgroundStage is { } stage)
            {
                var timedOut = !ReferenceEquals(completed, backgroundReady);
                stage.SetData("background_already_ready", false);
                stage.SetData("background_timeout", timedOut);
                StartupTelemetry.SetTag("startup.background_timeout", timedOut ? "true" : "false");
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"等待锁屏初始背景就绪失败：{exception}");
            backgroundStage?.Fail(exception);
            backgroundStage = null;
        }
        finally
        {
            backgroundStage?.Dispose();
        }

        try
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (generation != _entranceRevealGeneration || !isPageLoaded || IsDismissalStarted)
                {
                    return;
                }

                DispatchLowPriorityReveal(dispatcher, generation, trackColdStart);
            });
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法调度锁屏入场揭示：{exception}");
        }
    }

    private void DispatchLowPriorityReveal(CoreDispatcher dispatcher, int generation, bool trackColdStart)
    {
        if (trackColdStart && _isTrackingColdStart)
        {
            _revealDeferStage = StartupTelemetry.BeginStage(StartupTelemetry.StageLockScreenRevealDefer, "Defer reveal to low-priority render pass");
        }

        // Defer hiding until normal-priority XAML layout/rendering for the assigned scene completes.
        _ = dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
        {
            if (generation != _entranceRevealGeneration)
            {
                DisposeRevealDeferStage();
                return;
            }

            isHideLoadingScheduled = false;
            DisposeRevealDeferStage();
            RevealSceneEntrance();
        });
    }

    private void RevealSceneEntrance()
    {
        LoadingOverlay.Hide();
        if (!_hasPlayedEntrance && isPageLoaded && !IsDismissalStarted)
        {
            _hasPlayedEntrance = true;
            RootScenePresenter.PlayEntranceAnimation();
        }

        CompleteColdStartIfTracking(StartupTelemetry.OutcomeOk, SpanStatus.Ok);
    }

    private void DisposeRevealDeferStage()
    {
        if (_revealDeferStage is { } stage)
        {
            _revealDeferStage = null;
            stage.Dispose();
        }
    }

    private void CompleteColdStartIfTracking(string outcome, SpanStatus status)
    {
        DisposeRevealDeferStage();
        if (!_isTrackingColdStart)
        {
            return;
        }

        _isTrackingColdStart = false;
        StartupTelemetry.Complete(outcome, status, logger: IAppHost.TryGetService<ILogger<App>>());
    }

    private async void OnSceneSaved(object? sender, SceneChangedEventArgs args)
    {
        var dispatcher = viewDispatcher;
        if (_scenes == null || dispatcher == null)
        {
            return;
        }

        try
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (!isPageLoaded || IsDismissalStarted || !ReferenceEquals(viewDispatcher, dispatcher))
                {
                    return;
                }

                // 定时保存从后台触发。显示器匹配可能回写绑定，必须在当前窗口处理并使用同一份匹配结果。
                var primaryId = _monitorBindings?.ResolvePrimarySceneId() ?? _scenes.ActiveSceneId;
                if (args.IsActivationOnly || args.SceneId == _loadedPrimarySceneId || args.SceneId == primaryId)
                {
                    LoadActiveScene(resolvedPrimaryId: primaryId);
                }
                else
                {
                    _secondaryIslands?.ReloadSceneIfBound(args.SceneId);
                }
            });
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法刷新锁屏场景：{exception}");
        }
    }

    private void OnPreparingDismissal()
    {
        ++_entranceRevealGeneration;
        CompleteColdStartIfTracking(StartupTelemetry.OutcomeDismissed, SpanStatus.Cancelled);
        _secondaryIslands?.BeginDismissalFromPrimary();
        RootScenePresenter.CancelEntranceAnimation();
        LoadingOverlay.HideImmediate();
        dismissalApp = Application.Current as App;
        unlockSignalDispatcher = viewDispatcher;
        requestUnlock = _lockScreenUnlockService?.PrepareUnlock();
        DetachSceneSubscriptions();
    }

    private void OnDismissalAnimationStarted(Task animation)
    {
        if (requestUnlock != null && !animation.IsCompleted)
        {
            unlockSignalTimer = new DispatcherTimer
            {
                Interval = ScenePresenter.UnlockDuration - UnlockSignalLeadTime
            };
            unlockSignalTimer.Tick += OnUnlockSignalTimerTick;
            unlockSignalTimer.Start();
        }
    }

    private void OnUnlockSignalTimerTick(object? sender, object args)
    {
        StopUnlockSignalTimer();
        unlockRequestTask ??= SendUnlockRequestAsync();
    }

    private void StopUnlockSignalTimer()
    {
        if (Interlocked.Exchange(ref unlockSignalTimer, null) is not { } timer)
        {
            return;
        }

        if (unlockSignalDispatcher is { HasThreadAccess: false })
        {
            return;
        }

        try
        {
            timer.Stop();
            timer.Tick -= OnUnlockSignalTimerTick;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法停止锁屏解锁信号计时器：{exception}");
        }
    }

    private async Task SendUnlockRequestAsync()
    {
        if (Interlocked.Exchange(ref requestUnlock, null) is { } send)
        {
            try
            {
                await send();
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"无法请求系统解锁，将回退退出应用：{exception}");
            }
        }
    }

    private async Task CompleteDismissalAsync()
    {
        StopUnlockSignalTimer();
        DetachSceneSubscriptions();
        var app = dismissalApp ?? (unlockSignalDispatcher is { HasThreadAccess: false } ? null : Application.Current as App);
        await (unlockRequestTask ??= SendUnlockRequestAsync());

        // Tear down secondary lock-screen islands cleanly before ending the UWP process.
        _secondaryIslands?.Dispose();
        _secondaryIslands = null;

        // End this UWP process after either unlock path so the next lock creates a fresh view.
        if (app != null)
        {
            await app.ExitAsync();
        }
        else
        {
            CoreApplication.Exit();
        }
    }
}
