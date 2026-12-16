using System.Diagnostics;
using OhMyLockScreen.Controls;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace OhMyLockScreen.Views;

/// <summary>全屏锁屏场景预览页，复用锁屏手势、键盘兜底与解锁退出动画。</summary>
public sealed partial class ScenePreviewPage : Page
{
    private static readonly TimeSpan InitialBackgroundReadyTimeout = TimeSpan.FromMilliseconds(1500);

    private readonly ISceneService? _scenes;
    private readonly LockScreenDismissalController _dismissal;
    private SystemNavigationManager? _systemNavigation;
    private CoreDispatcher? _viewDispatcher;
    private Guid _sceneId;
    private bool _isLoaded;
    private bool _enteredFullScreen;
    private bool _exited;
    private int _entranceRevealGeneration;

    public ScenePreviewPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Disabled;
        RootScenePresenter.ParallaxInputSurface = this;
        RootScenePresenter.VideoIdleTimeout = VideoIdlePolicy.Observe();
        RootScenePresenter.ShowSystemBackgroundPreview = true;
        _scenes = IAppHost.TryGetService<ISceneService>();
        _dismissal = new LockScreenDismissalController(
            this,
            RootScenePresenter,
            onPreparingDismissal: () => RootScenePresenter.CancelEntranceAnimation(),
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

        if (Window.Current.Content is WindowToastHost toastHost)
        {
            toastHost.Clear();
        }

        try
        {
            if (_scenes != null)
            {
                var targetId = _sceneId != Guid.Empty ? _sceneId : _scenes.ActiveSceneId;
                if (targetId != Guid.Empty)
                {
                    RootScenePresenter.PrepareEntranceAnimation();
                    RootScenePresenter.Scene = _scenes.Load(targetId);
                    RootScenePresenter.UpdateLayout();
                }
            }
        }
        catch (Exception exception)
        {
            RootScenePresenter.CancelEntranceAnimation();
            Debug.WriteLine($"无法加载预览场景：{exception}");
        }

        var view = ApplicationView.GetForCurrentView();
        _enteredFullScreen = !view.IsFullScreenMode && view.TryEnterFullScreenMode();

        _viewDispatcher = Window.Current.CoreWindow.Dispatcher;
        AttachNavigation();
        _dismissal.Attach(_viewDispatcher);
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
        ++_entranceRevealGeneration;
        DetachNavigation();
        ExitFullScreenIfEntered();
        _dismissal.Detach();
        RootScenePresenter.CancelEntranceAnimation();
        RootScenePresenter.ResetUnlockDrag();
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
