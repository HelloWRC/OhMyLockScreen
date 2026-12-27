using System.Diagnostics;
using System.Reactive.Linq;
using DynamicData.Binding;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Controls;
using OhMyLockScreen.Core;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Plugins;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace OhMyLockScreen.Views;

/// <summary>副屏 CXamlIslandRoot 托管的完整锁屏场景视图。</summary>
public sealed partial class SecondaryLockScreenView : UserControl
{
    private static readonly TimeSpan InitialBackgroundReadyTimeout = TimeSpan.FromMilliseconds(1500);

    private readonly LockScreenDismissalController _dismissal;
    private readonly Action _onSecondaryInitiatedDismissal;
    private readonly Action _onPointerFocusRequested;
    private readonly ILogger? _logger;
    private readonly PointerEventHandler _pointerPressedFocusHandler;

    private CoreDispatcher? _dispatcher;
    private IDisposable? _frameRateSubscription;
    private SceneSettings? _pendingScene;
    private CoreDispatcher? _pendingDispatcher;
    private bool _pendingPrepareEntrance;
    private bool _isViewLoaded;
    private bool _isPresenterLoaded;
    private bool _hasPlayedEntrance;
    private bool _isPrimaryInitiatedDismissal;
    private bool _isTearingDown;
    private int _revealGeneration;

    internal SecondaryLockScreenView(
        Action onSecondaryInitiatedDismissal,
        Action onPointerFocusRequested,
        ILogger? logger = null)
    {
        _onSecondaryInitiatedDismissal = onSecondaryInitiatedDismissal;
        _onPointerFocusRequested = onPointerFocusRequested;
        _logger = logger;

        InitializeComponent();
        PluginXamlResources.AttachToView(this);

        // Windows does not paint the system lock wallpaper behind secondary monitors;
        // render the system wallpaper inside the secondary presenter when BackgroundMode.None is active.
        SecondaryScenePresenter.ShowSystemBackgroundPreview = true;
        SecondaryScenePresenter.ParallaxInputSurface = this;
        SecondaryScenePresenter.VideoIdleTimeout = VideoIdlePolicy.Observe();
        SecondaryScenePresenter.DismissalRequested += OnSceneDismissalRequested;
        SecondaryScenePresenter.Loaded += OnPresenterLoaded;
        SecondaryScenePresenter.PrepareEntranceAnimation();

        _dismissal = new LockScreenDismissalController(
            this,
            SecondaryScenePresenter,
            OnPreparingDismissal);

        _pointerPressedFocusHandler = OnPointerPressedForFocus;
        AddHandler(PointerPressedEvent, _pointerPressedFocusHandler, handledEventsToo: true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    internal bool IsDismissalStarted => _dismissal.IsDismissalStarted;

    internal void LoadScene(SceneSettings scene, CoreDispatcher dispatcher, bool prepareEntrance)
    {
        if (_isTearingDown || IsDismissalStarted)
        {
            return;
        }

        _pendingScene = scene;
        _pendingDispatcher = dispatcher;
        _pendingPrepareEntrance = prepareEntrance;
        _dispatcher ??= dispatcher;

        if (!_isViewLoaded || !_isPresenterLoaded)
        {
            if (_isViewLoaded && _dispatcher != null)
            {
                AttachFrameRateSubscription(_dispatcher);
            }

            return;
        }

        if (_dispatcher != null)
        {
            AttachFrameRateSubscription(_dispatcher);
        }

        ApplyPendingScene();
    }

    internal void BeginDismissalFromPrimary()
    {
        if (_isTearingDown || IsDismissalStarted)
        {
            return;
        }

        _isPrimaryInitiatedDismissal = true;
        _dismissal.RequestDismissal();
    }

    internal void DetachForTeardown()
    {
        if (_isTearingDown)
        {
            return;
        }

        _isTearingDown = true;
        _pendingScene = null;
        ++_revealGeneration;
        DetachFrameRateSubscription();
        RemoveHandler(PointerPressedEvent, _pointerPressedFocusHandler);
        SecondaryScenePresenter.CancelEntranceAnimation();
        LoadingOverlay.HideImmediate();
        _dismissal.Detach();
    }

    private void ApplyPendingScene()
    {
        if (_isTearingDown || IsDismissalStarted || _pendingScene is not { } scene)
        {
            return;
        }

        var dispatcher = _pendingDispatcher ?? _dispatcher ?? Dispatcher;
        var prepareEntrance = _pendingPrepareEntrance;
        _pendingScene = null;
        _pendingDispatcher = null;
        _pendingPrepareEntrance = false;
        _dispatcher = dispatcher;

        var usesSystemUnderlay = scene.Background.Mode == BackgroundMode.None;
        SecondaryScenePresenter.ShowSystemBackgroundPreview = usesSystemUnderlay;
        if (prepareEntrance && !_hasPlayedEntrance)
        {
            SecondaryScenePresenter.PrepareEntranceAnimation();
        }

        SecondaryScenePresenter.Scene = scene;
        SecondaryScenePresenter.UpdateLayout();

        var generation = ++_revealGeneration;
        var backgroundReady = usesSystemUnderlay
            ? Task.WhenAll(SecondaryScenePresenter.WaitForBackgroundReadyAsync(), SecondaryScenePresenter.SystemWallpaperReady)
            : SecondaryScenePresenter.WaitForBackgroundReadyAsync();

        if (backgroundReady.IsCompleted)
        {
            ScheduleReveal(dispatcher, generation);
        }
        else
        {
            _ = WaitForBackgroundAndRevealAsync(dispatcher, generation, backgroundReady);
        }
    }

    private void OnPresenterLoaded(object sender, RoutedEventArgs e)
    {
        if (_isPresenterLoaded || _isTearingDown)
        {
            return;
        }

        _isPresenterLoaded = true;
        if (_isViewLoaded && _pendingScene != null)
        {
            ApplyPendingScene();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isViewLoaded || _isTearingDown)
        {
            return;
        }

        _isViewLoaded = true;
        if (SecondaryScenePresenter.IsLoaded)
        {
            _isPresenterLoaded = true;
        }

        _dispatcher ??= Dispatcher;
        if (_dispatcher != null)
        {
            _dismissal.Attach(_dispatcher);
            AttachFrameRateSubscription(_dispatcher);
        }

        if (_isPresenterLoaded && _pendingScene != null)
        {
            ApplyPendingScene();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            return;
        }

        _isViewLoaded = false;
        _isPresenterLoaded = false;
        _pendingScene = null;
        ++_revealGeneration;
        DetachFrameRateSubscription();
        SecondaryScenePresenter.CancelEntranceAnimation();
        LoadingOverlay.HideImmediate();
        _dismissal.Detach();
    }

    private async Task WaitForBackgroundAndRevealAsync(CoreDispatcher dispatcher, int generation, Task backgroundReady)
    {
        try
        {
            await Task.WhenAny(backgroundReady, Task.Delay(InitialBackgroundReadyTimeout)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger?.LogDebug(exception, "等待副屏锁屏初始背景就绪失败");
        }

        try
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (generation != _revealGeneration || _isTearingDown || IsDismissalStarted)
                {
                    return;
                }

                ScheduleReveal(dispatcher, generation);
            });
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法调度副屏锁屏入场揭示：{exception}");
        }
    }

    private void ScheduleReveal(CoreDispatcher dispatcher, int generation)
    {
        _ = dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
        {
            if (generation != _revealGeneration || _isTearingDown)
            {
                return;
            }

            LoadingOverlay.Hide();
            if (!_hasPlayedEntrance && _isViewLoaded && !IsDismissalStarted)
            {
                _hasPlayedEntrance = true;
                SecondaryScenePresenter.PlayEntranceAnimation();
            }
        });
    }

    private void AttachFrameRateSubscription(CoreDispatcher dispatcher)
    {
        if (_isTearingDown || !_isViewLoaded || _frameRateSubscription != null)
        {
            return;
        }

        var settingsService = IAppHost.TryGetService<SettingsService>();
        if (settingsService == null)
        {
            FrameRateIndicator.IsActive = false;
            return;
        }

        void Apply(bool enabled)
        {
            if (_isTearingDown || !_isViewLoaded)
            {
                FrameRateIndicator.IsActive = false;
                return;
            }

            FrameRateIndicator.IsActive = enabled;
        }

        _frameRateSubscription = settingsService.WhenValueChanged(source => source.Settings.ShowFrameRate)
            .DistinctUntilChanged()
            .Subscribe(enabled =>
            {
                if (dispatcher.HasThreadAccess)
                {
                    Apply(enabled);
                }
                else
                {
                    _ = dispatcher.TryRunAsync(
                        CoreDispatcherPriority.Normal,
                        () => Apply(settingsService.Settings.ShowFrameRate));
                }
            });
    }

    private void DetachFrameRateSubscription()
    {
        _frameRateSubscription?.Dispose();
        _frameRateSubscription = null;
        FrameRateIndicator.IsActive = false;
    }

    private void OnSceneDismissalRequested(object? sender, EventArgs e)
        => _dismissal.RequestDismissal();

    private void OnPreparingDismissal()
    {
        ++_revealGeneration;
        SecondaryScenePresenter.CancelEntranceAnimation();
        LoadingOverlay.HideImmediate();

        if (!_isPrimaryInitiatedDismissal)
        {
            _onSecondaryInitiatedDismissal();
        }
    }

    private void OnPointerPressedForFocus(object sender, PointerRoutedEventArgs e)
    {
        _onPointerFocusRequested();
        EnsureXamlElementFocus();
    }

    private void EnsureXamlElementFocus()
    {
        if (_isTearingDown || !_isViewLoaded)
        {
            return;
        }

        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)
                && XamlRoot is { } root
                && FocusManager.GetFocusedElement(root) == null)
            {
                Focus(FocusState.Programmatic);
            }
        }
        catch
        {
            // Ignore focus fallback errors during teardown.
        }
    }
}
