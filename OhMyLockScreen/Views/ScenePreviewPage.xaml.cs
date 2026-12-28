using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Controls;
using OhMyLockScreen.Core;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Display;
using OhMyLockScreen.Services.LockScreenProvider;
using OhMyLockScreen.Services.Sensors;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace OhMyLockScreen.Views;

/// <summary>全屏锁屏场景预览页，复用锁屏手势、键盘兜底与解锁退出动画。</summary>
public sealed partial class ScenePreviewPage : Page
{
    private static readonly TimeSpan InitialBackgroundReadyTimeout = TimeSpan.FromMilliseconds(1500);

    private readonly ISceneService? _scenes;
    private readonly IDisplayTopologyService? _displayTopology;
    private readonly IMonitorSceneBindingService? _monitorBindings;
    private readonly LockScreenDismissalController _dismissal;
    private SecondaryLockScreenIslandManager? _secondaryIslands;
    private SystemNavigationManager? _systemNavigation;
    private CoreDispatcher? _viewDispatcher;
    private Guid _sceneId;
    private bool _isLoaded;
    private bool _enteredFullScreen;
    private bool _exited;
    private int _entranceRevealGeneration;
    private Settings? _settings;
    private AccelerometerService? _simulatedService;

    internal SimulatedAccelerometerSource Simulator { get; } = new(IAppHost.TryGetService<TimeProvider>() ?? TimeProvider.System);

    public ScenePreviewPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Disabled;
        RootScenePresenter.ParallaxInputSurface = this;
        RootScenePresenter.VideoIdleTimeout = VideoIdlePolicy.Observe();
        RootScenePresenter.ShowSystemBackgroundPreview = true;
        _scenes = IAppHost.TryGetService<ISceneService>();
        _displayTopology = IAppHost.TryGetService<IDisplayTopologyService>();
        _monitorBindings = IAppHost.TryGetService<IMonitorSceneBindingService>();
        _dismissal = new LockScreenDismissalController(
            this,
            RootScenePresenter,
            onPreparingDismissal: OnPreparingDismissal,
            onCompleteDismissalAsync: CompletePreviewDismissalAsync);
        RootScenePresenter.DismissalRequested += (_, _) => _dismissal.RequestDismissal();
        if (_scenes != null)
        {
            RootScenePresenter.PrepareEntranceAnimation();
        }
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        if (args.Parameter is Guid id && id != Guid.Empty)
        {
            _sceneId = id;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isLoaded || _dismissal.IsDismissalStarted)
        {
            return;
        }

        _isLoaded = true;
        _exited = false;
        _viewDispatcher = Window.Current.CoreWindow.Dispatcher;
        _settings = IAppHost.TryGetService<SettingsService>()?.Settings;
        if (_settings != null)
        {
            _settings.PropertyChanged += OnSettingsChanged;
        }
        UpdateSimulator();

        var view = ApplicationView.GetForCurrentView();
        _enteredFullScreen = !view.IsFullScreenMode && view.TryEnterFullScreenMode();

        var isMultiMonitorLockPreview = false;
        var shouldStartOtherMonitorIslands = false;
        try
        {
            if (_scenes != null)
            {
                if (_sceneId == Guid.Empty && _monitorBindings != null)
                {
                    _displayTopology?.Refresh();
                    var monitors = _monitorBindings.GetMonitors();
                    if (monitors.Count > 1)
                    {
                        isMultiMonitorLockPreview = true;
                        var resolvedScenes = _monitorBindings.ResolveAllMonitorScenes(monitors);
                        var hostMonitor = SecondaryLockScreenIslandManager.TryResolveHostMonitor(Window.Current, monitors);
                        Guid? hostSceneId = null;
                        if (hostMonitor != null)
                        {
                            resolvedScenes.TryGetValue(hostMonitor.DeviceName, out hostSceneId);
                        }
                        else
                        {
                            hostSceneId = _monitorBindings.ResolvePrimarySceneId(monitors);
                        }

                        if (hostSceneId is { } id && id != Guid.Empty)
                        {
                            RootScenePresenter.ShowSystemBackgroundPreview = true;
                            RootScenePresenter.PrepareEntranceAnimation();
                            RootScenePresenter.Scene = _scenes.Load(id);
                            RootScenePresenter.UpdateLayout();
                        }
                        else
                        {
                            // The preview window is hosted on an unbound secondary monitor; keep it blank.
                            RootScenePresenter.ShowSystemBackgroundPreview = false;
                            RootScenePresenter.Scene = null;
                            RootScenePresenter.CancelEntranceAnimation();
                        }

                        foreach (var monitor in monitors)
                        {
                            if (hostMonitor != null
                                && string.Equals(monitor.DeviceName, hostMonitor.DeviceName, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            if (resolvedScenes.TryGetValue(monitor.DeviceName, out var otherSceneId)
                                && otherSceneId is { } validOtherId
                                && validOtherId != Guid.Empty)
                            {
                                shouldStartOtherMonitorIslands = true;
                                break;
                            }
                        }
                    }
                }

                if (!isMultiMonitorLockPreview)
                {
                    var targetId = _sceneId != Guid.Empty ? _sceneId : _scenes.ActiveSceneId;
                    if (targetId != Guid.Empty)
                    {
                        RootScenePresenter.ShowSystemBackgroundPreview = true;
                        RootScenePresenter.PrepareEntranceAnimation();
                        RootScenePresenter.Scene = _scenes.Load(targetId);
                        RootScenePresenter.UpdateLayout();
                    }
                }
            }
        }
        catch (Exception exception)
        {
            RootScenePresenter.CancelEntranceAnimation();
            Debug.WriteLine($"无法加载预览场景：{exception}");
        }

        AttachNavigation();
        _dismissal.Attach(_viewDispatcher);
        if (shouldStartOtherMonitorIslands)
        {
            _secondaryIslands?.Dispose();
            _secondaryIslands = new SecondaryLockScreenIslandManager(
                Window.Current,
                _scenes,
                _displayTopology,
                _monitorBindings,
                () => _dismissal.RequestDismissal(),
                waitForLockBand: false,
                useDesktopPreviewWindowStyle: true);
            _ = _secondaryIslands.StartAsync();
        }
        if (RootScenePresenter.Scene != null)
        {
            var generation = ++_entranceRevealGeneration;
            var backgroundReady = RootScenePresenter.WaitForBackgroundReadyAsync();
            if (backgroundReady.IsCompleted)
            {
                DispatchEntranceReveal(_viewDispatcher, generation);
            }
            else
            {
                _ = WaitForBackgroundAndRevealAsync(_viewDispatcher, generation, backgroundReady);
            }
        }
        else
        {
            RootScenePresenter.CancelEntranceAnimation();
        }

        Focus(FocusState.Programmatic);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        if (_settings != null)
        {
            _settings.PropertyChanged -= OnSettingsChanged;
            _settings = null;
        }
        _simulatedService?.Dispose();
        _simulatedService = null;
        ++_entranceRevealGeneration;
        DisposeSecondaryIslands();
        DetachNavigation();
        ExitFullScreenIfEntered();
        _dismissal.Detach();
        RootScenePresenter.CancelEntranceAnimation();
        RootScenePresenter.ResetUnlockDrag();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(Settings.IsSensorDebugEnabled) || _viewDispatcher is not { } dispatcher)
        {
            return;
        }

        if (dispatcher.HasThreadAccess)
        {
            UpdateSimulator();
        }
        else
        {
            _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, UpdateSimulator);
        }
    }

    private void UpdateSimulator()
    {
        if (!_isLoaded || _dismissal.IsDismissalStarted)
        {
            return;
        }

        var enabled = _settings is { IsDebugOptionsEnabled: true, IsSensorDebugEnabled: true };
        var previous = _simulatedService;
        _simulatedService = enabled
            ? new AccelerometerService(Simulator, IAppHost.GetRequiredService<ILogger<AccelerometerService>>())
            : null;
        // 面板上的鼠标移动不应混入姿态读数产生的位移。
        RootScenePresenter.ParallaxInputSurface = enabled ? null : this;
        RootScenePresenter.AccelerometerServiceOverride = _simulatedService;
        previous?.Dispose();
        Simulator.IsEnabled = enabled;
    }

    private void OnSimulatorPointerPressed(object sender, PointerRoutedEventArgs args) => args.Handled = true;

    private void OnSimulatorKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is not (VirtualKey.Tab or VirtualKey.Escape))
        {
            args.Handled = true;
        }
    }

    private Visibility IdleHintVisibility(bool sampling) => sampling ? Visibility.Collapsed : Visibility.Visible;

    private string HorizontalTiltHeader(double angle) => $"左右倾斜 {angle:0}°";

    private string VerticalTiltHeader(double angle) => $"前后倾斜 {angle:0}°";

    private void OnPreparingDismissal()
    {
        _secondaryIslands?.BeginDismissalFromPrimary();
        RootScenePresenter.CancelEntranceAnimation();
    }

    private void DisposeSecondaryIslands()
    {
        _secondaryIslands?.Dispose();
        _secondaryIslands = null;
    }

    private async Task WaitForBackgroundAndRevealAsync(
        CoreDispatcher dispatcher,
        int generation,
        Task backgroundReady)
    {
        try
        {
            await Task.WhenAny(backgroundReady, Task.Delay(InitialBackgroundReadyTimeout)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"等待预览初始背景就绪失败：{exception}");
        }

        try
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (generation != _entranceRevealGeneration || !_isLoaded || _dismissal.IsDismissalStarted || _exited)
                {
                    return;
                }

                DispatchEntranceReveal(dispatcher, generation);
            });
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法调度预览入场揭示：{exception}");
        }
    }

    private void DispatchEntranceReveal(CoreDispatcher dispatcher, int generation)
    {
        _ = dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
        {
            if (generation == _entranceRevealGeneration && _isLoaded && !_dismissal.IsDismissalStarted && !_exited)
            {
                RootScenePresenter.PlayEntranceAnimation();
            }
        });
    }

    private void AttachNavigation()
    {
        if (_systemNavigation != null)
        {
            return;
        }

        _systemNavigation = SystemNavigationManager.GetForCurrentView();
        _systemNavigation.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;
        _systemNavigation.BackRequested += OnBackRequested;
    }

    private void DetachNavigation()
    {
        if (_systemNavigation == null)
        {
            return;
        }

        _systemNavigation.BackRequested -= OnBackRequested;
        _systemNavigation = null;
    }

    private void OnBackRequested(object? sender, BackRequestedEventArgs args)
    {
        if (!args.Handled)
        {
            args.Handled = true;
            ExitPreview();
        }
    }

    private Task CompletePreviewDismissalAsync()
    {
        if (!_isLoaded || _viewDispatcher is { HasThreadAccess: false })
        {
            return Task.CompletedTask;
        }

        ExitPreview();
        return Task.CompletedTask;
    }

    private void ExitPreview()
    {
        if (_exited)
        {
            return;
        }

        _exited = true;
        DisposeSecondaryIslands();
        DetachNavigation();
        ExitFullScreenIfEntered();

        if (Frame is { } frame && ReferenceEquals(frame.Content, this))
        {
            if (frame.CanGoBack)
            {
                frame.GoBack();
            }
            else
            {
                frame.Navigate(typeof(SceneManagerPage));
            }
        }
    }

    private void ExitFullScreenIfEntered()
    {
        if (_enteredFullScreen)
        {
            _enteredFullScreen = false;
            ApplicationView.GetForCurrentView().ExitFullScreenMode();
        }
    }
}
