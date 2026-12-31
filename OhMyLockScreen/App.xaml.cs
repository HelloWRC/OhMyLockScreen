using System;
using System.Diagnostics;
using System.Reactive.Linq;
using DynamicData.Binding;
using Windows.ApplicationModel;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Xaml.Media;
using Windows.UI.Core;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Controls.UI;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.UI;
using OhMyLockScreen.Core;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Abstractions.Services.Update;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Diagnostics;
using OhMyLockScreen.Services.Http;
using OhMyLockScreen.Services.Plugins;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Services.Update;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Views;
using Sentry;
using Windows.Storage;
using Windows.UI.Core.Preview;
using Windows.UI.ViewManagement;

namespace OhMyLockScreen;
/// <summary>
/// Provides application-specific behavior to supplement the default <see cref = "Application"/> class.
/// </summary>
public sealed partial class App : Application
{
    public static string AppVersion => IAppHost.AppVersion;
    public static string AppCodeName => IAppHost.AppCodeName;
    public static string AppGitHash => IAppHost.AppGitHash;
    public static string AppGitBranch => IAppHost.AppGitBranch;
    public static string AppVersionLong => IAppHost.AppVersionLong;

    private const string UnhandledExceptionToastTitle = "应用发生未处理异常";
    private readonly ConditionalWeakTable<Window, ViewActivation> _viewActivations = new();
    private readonly ConditionalWeakTable<Window, PendingUnhandledException> _pendingUnhandledExceptions = new();
    private readonly object _desktopWindowSync = new();
    private readonly HashSet<Window> _activeDesktopWindows = [];
    private readonly bool _deferStartupUntilLoadingOverlayRendered;
    private int _lockScreenColdStartInitialLoadPending = 1;
    private volatile bool _desktopActivated;
    private readonly bool _nativeDispatchEnabled;

    private sealed class ViewActivation
    {
        internal ActivationKind? Kind
        {
            get; set;
        }

        internal bool IsClosed { get; set; }
        internal volatile bool IsActive;
        internal bool IsDesktop { get; set; }
        internal MainPage? LockScreenPage { get; set; }
        internal bool WeatherForegroundPending { get; set; }
        internal bool HasCheckedUpdateOnOpen { get; set; }
        internal bool HasShownFutariNoWarning { get; set; }
        internal EventHandler<Exception>? FutariNoFailureHandler { get; set; }
        internal DispatcherTimer? EditorWindowProbe { get; set; }
        internal Queue<IReadOnlyList<IStorageItem>> PendingFileImports { get; } = new();
        internal IDisposable? DesktopMcpWindowRegistration { get; set; }
        internal AppUpdateToastPresenter? DesktopUpdatePresenter { get; set; }
        internal IDisposable? ProxyWarningSubscription { get; set; }
        internal IDisposable? DesktopCloseHooks { get; set; }
        internal IDisposable? DesktopBackdropSubscription { get; set; }
        internal FrameRateIndicator? FrameRateIndicator { get; set; }
        internal IDisposable? FrameRateSubscription { get; set; }
        internal LockScreenLoadingOverlay? StartupLoadingOverlay { get; set; }
    }

    private sealed class PendingUnhandledException
    {
        internal (Exception Exception, string? NativeStack)? Details { get; set; }
    }

    /// <summary>
        /// Initializes the singleton application object. This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
    public App()
    {
        StartupTelemetry.MarkAppConstructorStarted();
        UwpConfiguration.Initialize();
        // Register before CsWinRT installs its shared managed event handler.
        _nativeDispatchEnabled = NativeStackCapture.TryStartDispatch();
        UnhandledException += OnUnhandledException;
        _deferStartupUntilLoadingOverlayRendered = true;
        _initializeHost = new Lazy<Task>(() => StartHostAsync(CreateHost));
        Suspending += OnSuspending;
    }

    internal App(Func<IHost> hostFactory, bool deferStartupUntilLoadingOverlayRendered = false)
    {
        StartupTelemetry.MarkAppConstructorStarted();
        UwpConfiguration.Initialize();
        _nativeDispatchEnabled = NativeStackCapture.TryStartDispatch();
        UnhandledException += OnUnhandledException;
        _deferStartupUntilLoadingOverlayRendered = deferStartupUntilLoadingOverlayRendered;
        _initializeHost = new Lazy<Task>(() => StartHostAsync(hostFactory));
        Suspending += OnSuspending;
    }

    private void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        // Keep the UI process alive so the user can see and dismiss the failure.
        args.Handled = true;

        Exception? error = null;
        SentryNativeStack? nativeStack = null;
        try
        {
            error = args.Exception;
            nativeStack = NativeStackCapture.Capture(error, _nativeDispatchEnabled ? args : null);
            LogUnhandledException(error, nativeStack);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"记录未处理异常失败: {exception}");
        }

        try
        {
            ShowUnhandledExceptionToast(Window.Current, error ?? args.Exception, nativeStack?.FormatForReport());
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"显示未处理异常提示失败: {exception}");
        }
    }

    private void ShowUnhandledExceptionToast(Window window, Exception exception, string? nativeStack)
    {
        if (window.Content is not WindowToastHost)
        {
            var pending = _pendingUnhandledExceptions.GetValue(
                window,
                currentWindow =>
                {
                    var state = new PendingUnhandledException();
                    currentWindow.Closed += (_, _) => state.Details = null;
                    return state;
                });
            pending.Details = (exception, nativeStack);
            return;
        }

        window.ShowToast(CreateUnhandledExceptionToast(window, exception, nativeStack));
    }

    private void ShowPendingUnhandledException(Window window)
    {
        if (!_pendingUnhandledExceptions.TryGetValue(window, out var pending) ||
            pending.Details is not { } details)
        {
            return;
        }

        pending.Details = null;
        try
        {
            window.ShowToast(CreateUnhandledExceptionToast(window, details.Exception, details.NativeStack));
        }
        catch (Exception toastException)
        {
            Debug.WriteLine($"显示启动阶段未处理异常提示失败: {toastException}");
        }
    }

    internal static string BuildUnhandledExceptionMessage(Exception exception, bool isTelemetryEnabled)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var telemetryNotice = isTelemetryEnabled ? "此异常已自动上报给开发者。" : string.Empty;
        return $"{exception.GetType().Name}: {exception.Message}{Environment.NewLine}{Environment.NewLine}{telemetryNotice}你也可以前往 GitHub 创建 Bug 反馈。";
    }

    private static ToastMessage CreateUnhandledExceptionToast(Window window, Exception exception, string? nativeStack) =>
        new(UnhandledExceptionToastTitle, BuildUnhandledExceptionMessage(exception, SentrySdk.IsEnabled))
        {
            Severity = InfoBarSeverity.Error,
            AutoClose = false,
            Content = new UnhandledExceptionToastContent(window, exception, nativeStack)
        };

    private void AttachFutariNoLaunchWarning(Window window, ViewActivation activation)
    {
        if (_isExiting || activation.IsClosed ||
            IAppHost.TryGetService<FutariNoLaunchMonitor>() is not { } monitor)
        {
            return;
        }

        if (activation.FutariNoFailureHandler is null)
        {
            var dispatcher = window.Dispatcher;
            EventHandler<Exception> handler = (_, exception) =>
            {
                if (_isExiting || activation.IsClosed)
                {
                    return;
                }

                if (dispatcher.HasThreadAccess)
                {
                    TryShowFutariNoWarningToast(window, activation, exception);
                }
                else
                {
                    _ = dispatcher.RunAsync(
                        CoreDispatcherPriority.Normal,
                        () => TryShowFutariNoWarningToast(window, activation, exception));
                }
            };
            activation.FutariNoFailureHandler = handler;
            monitor.LaunchFailed += handler;
        }

        if (monitor.LastFailure is { } failure)
        {
            TryShowFutariNoWarningToast(window, activation, failure);
        }
    }

    private void TryShowFutariNoWarningToast(Window window, ViewActivation activation, Exception exception)
    {
        if (_isExiting || activation.IsClosed || activation.HasShownFutariNoWarning ||
            window.Content is not WindowToastHost)
        {
            return;
        }

        activation.HasShownFutariNoWarning = true;
        try
        {
            window.ShowToast(FutariNoLaunchMonitor.CreateWarningToast(exception));
        }
        catch (Exception toastException)
        {
            activation.HasShownFutariNoWarning = false;
            Debug.WriteLine($"显示本机宿主启动失败提示失败: {toastException}");
        }
    }

    /// <inheritdoc/>
    protected override void OnLaunched(LaunchActivatedEventArgs e)
    {
        // A hosted launch can reach this callback without the launch-specific
        // interfaces (Arguments/PrelaunchActivated). Only the current view is needed.
        ShowMainPage();
    }

    protected override void OnActivated(IActivatedEventArgs args)
    {
        if (args is FileActivatedEventArgs fileArgs)
        {
            base.OnActivated(args);
            HandleFileActivation(fileArgs);
            return;
        }

        var kind = args.Kind;
        if (kind is not ActivationKind.LockScreenComponent and not ActivationKind.LockScreen)
        {
            base.OnActivated(args);
        }

        ShowMainPage(kind);
    }

    protected override void OnFileActivated(FileActivatedEventArgs args)
    {
        base.OnFileActivated(args);
        HandleFileActivation(args);
    }

    private void HandleFileActivation(FileActivatedEventArgs args)
    {
        var files = args.Files is { Count: > 0 } items ? items.ToArray() : null;
        ShowMainPage(args.Kind, files);
    }

    private async void ShowMainPage(ActivationKind? activationKind = null, IReadOnlyList<IStorageItem>? pendingImportFiles = null)
    {
        var window = Window.Current;
        var dispatcher = window.Dispatcher;
        // Keep the latest OnActivated value per view, including during host startup.
        var activation = _viewActivations.GetValue(window, currentWindow =>
        {
            // 类库的资源字典只能在视图激活后绑定到所属 UI 线程。
            var initComponentStart = Stopwatch.GetTimestamp();
            InitializeComponent();
            StartupTelemetry.MarkAppInitializeComponentCompleted(initComponentStart);
            var state = new ViewActivation();
            currentWindow.Closed += (_, _) =>
            {
                if (state.IsClosed)
                {
                    return;
                }

                state.IsClosed = true;
                state.IsActive = false;
                StartupTelemetry.CompleteIfPrimaryWindow(currentWindow, StartupTelemetry.OutcomeWindowClosed);
                if (!_isExiting && !state.IsDesktop && state.LockScreenPage?.IsDismissalStarted != true)
                {
                    ExitIfLastLockScreenWindowLost();
                }

                state.LockScreenPage = null;
                state.StartupLoadingOverlay?.HideImmediate();
                state.StartupLoadingOverlay = null;
                state.PendingFileImports.Clear();
                state.DesktopMcpWindowRegistration?.Dispose();
                state.DesktopMcpWindowRegistration = null;
                state.DesktopUpdatePresenter?.Dispose();
                state.DesktopUpdatePresenter = null;
                state.ProxyWarningSubscription?.Dispose();
                state.ProxyWarningSubscription = null;
                state.DesktopCloseHooks?.Dispose();
                state.DesktopCloseHooks = null;
                state.DesktopBackdropSubscription?.Dispose();
                state.DesktopBackdropSubscription = null;
                state.FrameRateSubscription?.Dispose();
                state.FrameRateSubscription = null;
                if (state.FrameRateIndicator is { } frameRateIndicator)
                {
                    frameRateIndicator.IsActive = false;
                    frameRateIndicator.CaptureTarget = null;
                    state.FrameRateIndicator = null;
                }
                if (state.FutariNoFailureHandler is { } futariNoHandler)
                {
                    if (IAppHost.TryGetService<FutariNoLaunchMonitor>() is { } futariNoMonitor)
                    {
                        futariNoMonitor.LaunchFailed -= futariNoHandler;
                    }

                    state.FutariNoFailureHandler = null;
                }
                IAppHost.TryGetService<ScenePackageImportQueue>()?.Clear(currentWindow);
                StopEditorWindowProbe(state);
                if (state.IsDesktop && !_isExiting)
                {
                    _ = NotifyHttpIfLastDesktopWindowClosed(currentWindow);
                    if (IAppHost.TryGetService<IAppUpdateService>() is { HasPendingDeploy: true } updateService)
                    {
                        _ = updateService.TryRequestDeployOnEditorClosingAsync(TimeSpan.FromSeconds(4));
                    }
                }
            };
            return state;
        });
        lock (_exitSync)
        {
            if (_isExiting || activation.IsClosed)
            {
                return;
            }

            activation.IsActive = true;
        }

        activation.Kind = activationKind;
        var isLockScreenActivation = IsLockScreenActivation(activationKind);
        activation.IsDesktop = !isLockScreenActivation;
        StartupTelemetry.MarkFirstActivation(window, isLockScreenActivation, FormatActivationKind(activationKind));
        if (!isLockScreenActivation)
        {
            Volatile.Write(ref _lockScreenColdStartInitialLoadPending, 0);
        }

        StartupProfileOptimization.SwitchToLifetimeProfile(isLockScreenActivation);
        UpdateSentryLifetimeTag(isLockScreenActivation);
        if (pendingImportFiles is { Count: > 0 })
        {
            activation.PendingFileImports.Enqueue(pendingImportFiles);
        }

        var shownStartupOverlay = false;
        if (!(_initializeHost.IsValueCreated && _initializeHost.Value.IsCompleted) &&
            !_isExiting && !activation.IsClosed)
        {
            var overlayShowStart = Stopwatch.GetTimestamp();
            shownStartupOverlay = UpdateStartupLoadingOverlay(window, activation, isLockScreenActivation);
            if (shownStartupOverlay)
            {
                StartupTelemetry.RecordPreHostStage(StartupTelemetry.StageLoadingOverlayShow, overlayShowStart);
            }
        }

        try
        {
            if (shownStartupOverlay && _deferStartupUntilLoadingOverlayRendered && !_initializeHost.IsValueCreated)
            {
                await StartHostAfterLoadingOverlayRenderAsync(dispatcher, activation).ConfigureAwait(false);
            }
            else
            {
                await _initializeHost.Value.ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            LogLifecycleError(exception, "应用主机启动失败");
            await ClearStartupLoadingOverlayOnViewAsync(window, dispatcher, activation).ConfigureAwait(false);
            return;
        }

        if (_isExiting)
        {
            await ClearStartupLoadingOverlayOnViewAsync(window, dispatcher, activation).ConfigureAwait(false);
            return;
        }

        try
        {
            // Lock-screen activation may have no SynchronizationContext to restore after await.
            // Use the captured window's dispatcher, since another view can share this host.
            if (dispatcher.HasThreadAccess)
            {
                ShowOnView();
            }
            else
            {
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, ShowOnView);
            }
        }
        catch (Exception exception)
        {
            LogLifecycleError(exception, "无法调度应用窗口显示");
        }

        void ShowOnView()
        {
            StartupTelemetry.MarkViewDispatchArrived(window);
            if (_isExiting || activation.IsClosed)
            {
                if (!activation.IsClosed)
                {
                    ClearStartupLoadingOverlay(window, activation);
                }

                StartupTelemetry.CompleteIfPrimaryWindow(
                    window,
                    _isExiting ? StartupTelemetry.OutcomeAppExit : StartupTelemetry.OutcomeWindowClosed);
                return;
            }

            try
            {
                ShowMainPage(window, activation);
            }
            catch (Exception exception)
            {
                LogLifecycleError(exception, "显示应用页面失败");
                if (StartupTelemetry.IsPrimaryWindow(window))
                {
                    StartupTelemetry.Complete(
                        StartupTelemetry.OutcomeError,
                        SpanStatus.InternalError,
                        exception,
                        IAppHost.TryGetService<ILogger<App>>());
                }
            }
        }
    }

    private static string FormatActivationKind(ActivationKind? activationKind) => activationKind switch
    {
        null or ActivationKind.Launch => "launch",
        ActivationKind.LockScreen => "lock_screen",
        ActivationKind.LockScreenComponent => "lock_screen_component",
        ActivationKind.File => "file",
        _ => "other"
    };

    private async Task StartHostAfterLoadingOverlayRenderAsync(CoreDispatcher dispatcher, ViewActivation activation)
    {
        // Let XAML measure, fire Loaded, and present the loading overlay before synchronous host creation runs on the UI thread.
        var deferStart = Stopwatch.GetTimestamp();
        var hostStartup = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        await dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
        {
            StartupTelemetry.RecordPreHostStage(StartupTelemetry.StageLoadingOverlayDefer, deferStart);
            if (_isExiting || activation.IsClosed)
            {
                hostStartup.TrySetResult(Task.CompletedTask);
                return;
            }

            try
            {
                hostStartup.TrySetResult(_initializeHost.Value);
            }
            catch (Exception exception)
            {
                hostStartup.TrySetException(exception);
            }
        });

        var hostTask = await hostStartup.Task.ConfigureAwait(false);
        await hostTask.ConfigureAwait(false);
    }

    private static bool UpdateStartupLoadingOverlay(Window window, ViewActivation activation, bool isLockScreen)
    {
        try
        {
            if (isLockScreen)
            {
                if (activation.StartupLoadingOverlay is not null || window.Content is not null)
                {
                    return false;
                }

                WindowTransparency.Enable(window);
                var overlay = new LockScreenLoadingOverlay();
                activation.StartupLoadingOverlay = overlay;
                window.Content = overlay;
                window.Activate();
                return true;
            }
            else
            {
                ClearStartupLoadingOverlay(window, activation);
                return false;
            }
        }
        catch (Exception exception)
        {
            activation.StartupLoadingOverlay?.HideImmediate();
            activation.StartupLoadingOverlay = null;
            Debug.WriteLine($"更新锁屏启动加载指示失败: {exception}");
            return false;
        }
    }

    private static void ClearStartupLoadingOverlay(Window window, ViewActivation activation)
    {
        if (activation.StartupLoadingOverlay is not { } overlay)
        {
            return;
        }

        activation.StartupLoadingOverlay = null;
        overlay.HideImmediate();
        try
        {
            if (ReferenceEquals(window.Content, overlay))
            {
                window.Content = null;
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"清理锁屏启动加载指示失败: {exception}");
        }
    }

    private static async Task ClearStartupLoadingOverlayOnViewAsync(
        Window window,
        CoreDispatcher dispatcher,
        ViewActivation activation)
    {
        if (activation.StartupLoadingOverlay is null || activation.IsClosed)
        {
            return;
        }

        try
        {
            if (dispatcher.HasThreadAccess)
            {
                ClearStartupLoadingOverlay(window, activation);
            }
            else
            {
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (!activation.IsClosed)
                    {
                        ClearStartupLoadingOverlay(window, activation);
                    }
                });
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法调度清理锁屏启动加载指示: {exception}");
        }
    }

    private static bool IsLockScreenActivation(ActivationKind? activationKind) =>
        activationKind is ActivationKind.LockScreen or ActivationKind.LockScreenComponent ||
        LockScreenHosting.IsWindowHostedByLockScreen();

    private IDisposable ObserveFrameRateSetting(
        CoreDispatcher dispatcher,
        ViewActivation activation,
        FrameRateIndicator indicator,
        SettingsService service)
    {
        void Apply(bool enabled)
        {
            if (_isExiting || activation.IsClosed)
            {
                indicator.IsActive = false;
                return;
            }

            indicator.IsActive = enabled;
        }

        return service.WhenValueChanged(source => source.Settings.ShowFrameRate)
            .DistinctUntilChanged()
            .Subscribe(enabled =>
            {
                if (dispatcher.HasThreadAccess)
                {
                    Apply(enabled);
                }
                else
                {
                    _ = dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () => Apply(service.Settings.ShowFrameRate));
                }
            });
    }

    private void ShowMainPage(Window window, ViewActivation activation)
    {
        var trackColdStart = StartupTelemetry.IsPrimaryWindow(window);
        var isLockScreen = IsLockScreenActivation(activation.Kind);
        UpdateSentryLifetimeTag(isLockScreen);
        activation.IsDesktop = !isLockScreen;

        WindowToastHost toastHost;
        var attachToastHost = false;
        var startupOverlay = activation.StartupLoadingOverlay;
        activation.StartupLoadingOverlay = null;
        Frame rootFrame;
        bool showOobe;
        Type pageType;
        bool hasPendingFileImports;
        bool pageChanged;
        bool fileImportRequiresNavigation;

        using (trackColdStart ? StartupTelemetry.BeginStage(StartupTelemetry.StageViewWindowPrepare, "Prepare window, Frame, and backdrop") : default)
        {
            if (isLockScreen)
            {
                activation.PendingFileImports.Clear();
                activation.DesktopMcpWindowRegistration?.Dispose();
                activation.DesktopMcpWindowRegistration = null;
                _ = NotifyHttpIfLastDesktopWindowClosed(window);
                activation.DesktopUpdatePresenter?.Dispose();
                activation.DesktopUpdatePresenter = null;
                activation.ProxyWarningSubscription?.Dispose();
                activation.ProxyWarningSubscription = null;
                activation.DesktopCloseHooks?.Dispose();
                activation.DesktopCloseHooks = null;
                StopEditorWindowProbe(activation);
                WindowTransparency.Enable(window);
            }
            else
            {
                // UWP persists this setting across launches, including builds that used a custom title bar.
                CoreApplication.GetCurrentView().TitleBar.ExtendViewIntoTitleBar = false;
            }

            // Window.Current belongs to the view activated by the system host.
            if (window.Content is WindowToastHost existingToastHost)
            {
                toastHost = existingToastHost;
            }
            else
            {
                var frame = window.Content as Frame ?? new Frame();
                if (ReferenceEquals(window.Content, frame))
                {
                    window.Content = null;
                }

                frame.NavigationFailed += OnNavigationFailed;
                toastHost = new WindowToastHost(window, frame);
                attachToastHost = true;
            }

            rootFrame = toastHost.Frame;
            PluginXamlResources.AttachToView(rootFrame);
            if (activation.FrameRateIndicator is not { } frameRateIndicator)
            {
                frameRateIndicator = new FrameRateIndicator
                {
                    CaptureTarget = rootFrame
                };
                activation.FrameRateIndicator = frameRateIndicator;
            }
            else if (!ReferenceEquals(frameRateIndicator.CaptureTarget, rootFrame))
            {
                frameRateIndicator.CaptureTarget = rootFrame;
            }

            if (!ReferenceEquals(toastHost.DebugOverlay, frameRateIndicator))
            {
                toastHost.DebugOverlay = frameRateIndicator;
            }

            var settingsService = IAppHost.TryGetService<SettingsService>();
            if (settingsService != null)
            {
                activation.FrameRateSubscription ??= ObserveFrameRateSetting(
                    window.Dispatcher,
                    activation,
                    frameRateIndicator,
                    settingsService);
            }
            else
            {
                frameRateIndicator.IsActive = false;
            }
            if (isLockScreen)
            {
                activation.DesktopBackdropSubscription?.Dispose();
                activation.DesktopBackdropSubscription = null;
                rootFrame.ClearValue(FrameworkElement.StyleProperty);
                rootFrame.ContentTransitions = null;
                DesktopBackdrop.DisableForLockScreen(rootFrame);
            }
            else
            {
                DesktopBackdrop.ApplyRootFrameStyle(rootFrame);
                if (settingsService != null)
                {
                    activation.DesktopBackdropSubscription ??= DesktopBackdrop.Attach(rootFrame, settingsService);
                }
                else
                {
                    DesktopBackdrop.Apply(rootFrame, enableMica: false);
                }
            }
            showOobe = !isLockScreen && (rootFrame.Content is OobePage ||
                !IAppHost.GetRequiredService<SettingsService>().Settings.IsOobeCompleted);
            pageType = isLockScreen ? typeof(MainPage) : showOobe ? typeof(OobePage) : typeof(SceneManagerPage);
            // A retained lock view cannot re-enter after its dismissal animation completed.
            var lockScreenRequiresFreshPage = isLockScreen &&
                rootFrame.Content is MainPage { IsDismissalStarted: true };
            hasPendingFileImports = !isLockScreen && activation.PendingFileImports.Count > 0;
            fileImportRequiresNavigation = hasPendingFileImports && rootFrame.Content?.GetType() != pageType;
            pageChanged = isLockScreen
                ? rootFrame.Content is not MainPage || lockScreenRequiresFreshPage
                : fileImportRequiresNavigation || rootFrame.Content is not (OobePage or SceneManagerPage or SceneEditorPage or ScenePreviewPage or ApplicationSettingsPage or EasterPage);
        }

        if (pageChanged)
        {
            using (trackColdStart ? StartupTelemetry.BeginStage(StartupTelemetry.StageViewNavigate, $"Navigate to {pageType.Name}") : default)
            {
                if (fileImportRequiresNavigation && rootFrame.Content is SceneEditorPage)
                {
                    IAppHost.TryGetService<ISceneService>()?.FlushPending();
                }

                IAppHost.TryGetService<ILogger<App>>()?.LogInformation(
                    "OhMyLockScreen {Version} 启动，生命周期：{Lifetime}",
                    AppVersionLong, isLockScreen ? "锁屏" : showOobe ? "首次使用引导" : "场景管理器");
                if (isLockScreen)
                {
                    toastHost.Clear();
                }
                activation.HasShownFutariNoWarning = false;
                var skipInitialReload = isLockScreen &&
                    Interlocked.Exchange(ref _lockScreenColdStartInitialLoadPending, 0) == 1;
                object? navigationParameter = isLockScreen
                    ? new LockScreenNavigationArgs(
                        startupOverlay is not null ? startupOverlay.CurrentOpacity : null,
                        skipInitialReload)
                    : null;
                if (isLockScreen)
                {
                    rootFrame.Navigate(pageType, navigationParameter, new Windows.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
                }
                else
                {
                    rootFrame.Navigate(pageType, navigationParameter);
                }
                rootFrame.BackStack.Clear();
            }
        }

        using (trackColdStart ? StartupTelemetry.BeginStage(StartupTelemetry.StageViewWindowActivate, "Attach content and activate window") : default)
        {
            if (attachToastHost)
            {
                // Swap Window.Content directly after navigating MainPage so the startup overlay never flashes blank.
                window.Content = toastHost;
            }

            startupOverlay?.HideImmediate();

            // Window.Content may already be unavailable when Closed is raised.
            activation.LockScreenPage = rootFrame.Content as MainPage;
            if (!pageChanged)
            {
                // A retained lock-screen view does not run Loaded again.
                activation.LockScreenPage?.RefreshActiveScene();
            }

            ShowPendingUnhandledException(window);
            window.Activate();
            AttachFutariNoLaunchWarning(window, activation);
            if (hasPendingFileImports && IAppHost.TryGetService<ScenePackageImportQueue>() is { } importQueue)
            {
                while (activation.PendingFileImports.TryDequeue(out var batch))
                {
                    importQueue.Enqueue(window, batch);
                }
            }
            if (!isLockScreen && !_isExiting && !activation.IsClosed)
            {
                _desktopActivated = true;
                MarkDesktopWindowActive(window);
                activation.DesktopMcpWindowRegistration ??=
                    IAppHost.TryGetService<ISceneEditorSessionService>()?.RegisterDesktopWindow(window, rootFrame);
                activation.DesktopCloseHooks ??= AttachDesktopCloseLifecycle(window, activation);
                activation.ProxyWarningSubscription ??= WatchLoopbackProxy(window, activation);
                var updateService = IAppHost.TryGetService<IAppUpdateService>();
                if (updateService is not null)
                {
                    activation.DesktopUpdatePresenter ??= new AppUpdateToastPresenter(window, rootFrame, updateService);
                    if (!activation.HasCheckedUpdateOnOpen)
                    {
                        activation.HasCheckedUpdateOnOpen = true;
                        _ = updateService.NotifyEditorOpenedAsync();
                    }
                }

                StartEditorWindowProbe(window, activation);
                _ = Hosting.DesktopRestart.RestoreAsync(window);
                StartDesktopWeatherLocation(window, activation);
                IAppHost.TryGetService<PluginMarketService>()?.NotifyDesktopActivated(window);
                IAppHost.TryGetService<LocalHttpServer>()?.NotifyDesktopActivated();
            }
        }

        if (trackColdStart)
        {
            StartupTelemetry.MarkShowMainPageCompleted(window, pageType.Name);
        }
    }

    private IDisposable? WatchLoopbackProxy(Window window, ViewActivation activation)
    {
        var dispatcher = window.Dispatcher;
        return IAppHost.TryGetService<LoopbackProxyDetector>()?.Watch(() => _ = ShowWarningAsync());

        async Task ShowWarningAsync()
        {
            try
            {
                await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (!_isExiting && !activation.IsClosed && activation.IsDesktop &&
                        window.Content is WindowToastHost host)
                    {
                        host.TryShow(new ToastMessage("应用无法连接到网络",
                            "检测到系统正在使用回环代理。请检查代理设置，或在代理工具中为 OhMyLockScreen 启用 UWP 回环豁免。")
                        {
                            Severity = InfoBarSeverity.Warning,
                            AutoClose = false
                        });
                    }
                });
            }
            catch (Exception error)
            {
                Debug.WriteLine($"显示回环代理警告失败：{error}");
            }
        }
    }

    private IDisposable AttachDesktopCloseLifecycle(Window window, ViewActivation activation)
    {
        SystemNavigationManagerPreview? previewNavigation = null;
        ApplicationView? applicationView = null;

        async void OnCloseRequested(object? sender, SystemNavigationCloseRequestedPreviewEventArgs args)
        {
            if (!activation.IsDesktop || _isExiting)
            {
                return;
            }

            var httpStopTask = NotifyHttpIfLastDesktopWindowClosed(window);
            var updateService = IAppHost.TryGetService<IAppUpdateService>() is { HasPendingDeploy: true } pendingUpdate
                ? pendingUpdate
                : null;
            var needWaitHttp = httpStopTask is not null && !httpStopTask.IsCompleted;
            if (!needWaitHttp && updateService is null)
            {
                return;
            }

            var deferral = args.GetDeferral();
            try
            {
                if (needWaitHttp)
                {
                    try
                    {
                        await httpStopTask!.WaitAsync(TimeSpan.FromSeconds(2));
                    }
                    catch (Exception exception)
                    {
                        LogLifecycleError(exception, "关闭编辑器时停止 HTTP 服务失败");
                    }
                }

                if (updateService is not null)
                {
                    await updateService.TryRequestDeployOnEditorClosingAsync(TimeSpan.FromSeconds(4));
                }
            }
            catch (Exception exception)
            {
                LogLifecycleError(exception, "关闭编辑器时请求部署更新失败");
            }
            finally
            {
                deferral.Complete();
            }
        }

        void OnConsolidated(ApplicationView sender, ApplicationViewConsolidatedEventArgs args)
        {
            if (!activation.IsDesktop || _isExiting)
            {
                return;
            }

            activation.IsActive = false;
            _ = NotifyHttpIfLastDesktopWindowClosed(window);
            if (IAppHost.TryGetService<IAppUpdateService>() is { HasPendingDeploy: true } updateService)
            {
                _ = updateService.TryRequestDeployOnEditorClosingAsync(TimeSpan.FromSeconds(4));
            }
        }

        try
        {
            previewNavigation = SystemNavigationManagerPreview.GetForCurrentView();
            previewNavigation.CloseRequested += OnCloseRequested;
        }
        catch (Exception exception)
        {
            previewNavigation = null;
            LogLifecycleError(exception, "订阅桌面窗口关闭事件失败");
        }

        try
        {
            applicationView = ApplicationView.GetForCurrentView();
            applicationView.Consolidated += OnConsolidated;
        }
        catch (Exception exception)
        {
            applicationView = null;
            LogLifecycleError(exception, "订阅应用视图合并事件失败");
        }

        return new DesktopLifecycleHook(() =>
        {
            if (previewNavigation is not null)
            {
                previewNavigation.CloseRequested -= OnCloseRequested;
            }

            if (applicationView is not null)
            {
                applicationView.Consolidated -= OnConsolidated;
            }
        });
    }

    private void MarkDesktopWindowActive(Window window)
    {
        lock (_desktopWindowSync)
        {
            _activeDesktopWindows.Add(window);
        }
    }

    private bool TryRemoveActiveDesktopWindow(Window window, out bool hasRemainingDesktopWindows)
    {
        lock (_desktopWindowSync)
        {
            var removed = _activeDesktopWindows.Remove(window);
            hasRemainingDesktopWindows = _activeDesktopWindows.Count > 0;
            return removed;
        }
    }

    private Task? NotifyHttpIfLastDesktopWindowClosed(Window window)
    {
        if (!TryRemoveActiveDesktopWindow(window, out var hasRemainingDesktopWindows) ||
            hasRemainingDesktopWindows)
        {
            return null;
        }

        if (IAppHost.TryGetService<LocalHttpServer>() is not { } httpService)
        {
            return null;
        }

        httpService.NotifyDesktopDeactivated();
        return httpService.WaitForPendingWorkAsync();
    }

    private sealed class DesktopLifecycleHook(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }

    private void StartDesktopWeatherLocation(Window window, ViewActivation activation)
    {
        if (activation.WeatherForegroundPending || IAppHost.TryGetService<WeatherService>() is not { } weather)
        {
            return;
        }

        if (window.CoreWindow.ActivationMode == CoreWindowActivationMode.ActivatedInForeground)
        {
            Start();
            return;
        }

        activation.WeatherForegroundPending = true;
        window.Activated += OnWindowActivated;

        void OnWindowActivated(object sender, WindowActivatedEventArgs args)
        {
            if (activation.IsDesktop && !_isExiting && !activation.IsClosed &&
                window.CoreWindow.ActivationMode == CoreWindowActivationMode.ActivatedInForeground)
            {
                window.Activated -= OnWindowActivated;
                activation.WeatherForegroundPending = false;
                Start();
            }
        }

        void Start() => _ = weather.TryUpdateAutomaticallyAsync(window.Dispatcher,
            () => activation.IsDesktop && !_isExiting && !activation.IsClosed);
    }

    /// <summary>
        /// Invoked when Navigation to a certain page fails.
        /// </summary>
        /// <param name = "sender">The Frame which failed navigation.</param>
        /// <param name = "e">Details about the navigation failure.</param>
        private void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
    {
        throw new Exception($"Failed to load page '{e.SourcePageType.FullName}'.");
    }

    /// <summary>
        /// Invoked when application execution is being suspended. Application state is saved
        /// without knowing whether the application will be terminated or resumed with the contents
        /// of memory still intact.
        /// </summary>
        /// <param name = "sender">The source of the suspend request.</param>
        /// <param name = "e">Details about the suspend request.</param>
        private void OnSuspending(object sender, SuspendingEventArgs e)
    {
        SuspendingDeferral deferral = e.SuspendingOperation.GetDeferral();
        try
        {
            // Suspending has a short system deadline; do not wait for hosted
            // startup work. Settings are loaded before the host is started.
            if (!_isExiting)
            {
                SaveSettingsSafely("应用挂起");
                StartupProfileOptimization.FlushProfile();
                StartupTelemetry.CompleteIfActive(StartupTelemetry.OutcomeSuspended);
                if (SentrySdk.IsEnabled)
                {
                    SentrySdk.Flush(TimeSpan.FromSeconds(1));
                }
            }
        }
        catch (Exception exception)
        {
            LogLifecycleError(exception, "挂起时保存应用状态失败");
        }
        finally
        {
            deferral.Complete();
        }
    }
}
