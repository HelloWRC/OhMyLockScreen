using OhMyLockScreen.Controls;
using OhMyLockScreen.Services.LockScreenProvider;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.Scene;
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
    private readonly ILockScreenUnlockService? _lockScreenUnlockService;
    private readonly LockScreenDismissalController _dismissal;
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
                LoadActiveScene();
            }
            else
            {
                RefreshActiveScene();
            }

            _scenes.SceneSaved += OnSceneSaved;
            _scenes.ActiveSceneChanged += OnSceneSaved;
        }
        else
        {
            RootScenePresenter.CancelEntranceAnimation();
            LoadingOverlay.HideImmediate();
        }

        _dismissal.Attach(viewDispatcher);
    }

    private async void OnUnloaded(object sender, RoutedEventArgs e)
    {
        isPageLoaded = false;
        isHideLoadingScheduled = false;
        _hasPlayedEntrance = false;
        ++_entranceRevealGeneration;
        RootScenePresenter.CancelEntranceAnimation();
        LoadingOverlay.HideImmediate();
        DetachSceneSubscriptions();
        await _dismissal.HandleUnloadedAsync();
    }

    private void DetachSceneSubscriptions()
    {
        if (_scenes != null)
        {
            _scenes.SceneSaved -= OnSceneSaved;
            _scenes.ActiveSceneChanged -= OnSceneSaved;
        }

        viewDispatcher = null;
    }

    internal void RefreshActiveScene()
    {
        try
        {
            _scenes?.Reload();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法重新加载锁屏场景设置：{exception}");
        }

        LoadActiveScene();
    }

    private void LoadActiveScene()
    {
        try
        {
            if (_scenes != null)
            {
                RootScenePresenter.Scene = _scenes.Load(_scenes.ActiveSceneId);
                RootScenePresenter.UpdateLayout();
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
                ScheduleHideLoadingOverlay();
            }
            else
            {
                RootScenePresenter.CancelEntranceAnimation();
                LoadingOverlay.HideImmediate();
            }
        }
    }

    private void ScheduleHideLoadingOverlay()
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
            DispatchLowPriorityReveal(dispatcher, generation);
        }
        else
        {
            _ = WaitForBackgroundAndRevealAsync(dispatcher, generation, backgroundReady);
        }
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
            Debug.WriteLine($"等待锁屏初始背景就绪失败：{exception}");
        }

        try
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (generation != _entranceRevealGeneration || !isPageLoaded || IsDismissalStarted)
                {
                    return;
                }

                DispatchLowPriorityReveal(dispatcher, generation);
            });
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法调度锁屏入场揭示：{exception}");
        }
    }

    private void DispatchLowPriorityReveal(CoreDispatcher dispatcher, int generation)
    {
        // Defer hiding until normal-priority XAML layout/rendering for the assigned scene completes.
        _ = dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
        {
            if (generation != _entranceRevealGeneration)
            {
                return;
            }

            isHideLoadingScheduled = false;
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
    }

    private async void OnSceneSaved(object? sender, SceneChangedEventArgs args)
    {
        var dispatcher = viewDispatcher;
        if (_scenes == null || args.SceneId != _scenes.ActiveSceneId || dispatcher == null)
        {
            return;
        }

        try
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (isPageLoaded && !IsDismissalStarted)
                {
                    LoadActiveScene();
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
