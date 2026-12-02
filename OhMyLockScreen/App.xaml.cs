using System;
using System.Diagnostics;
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
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Mcp;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Views;
using Sentry;
using Windows.Storage;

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

    private sealed class ViewActivation
    {
        internal ActivationKind? Kind
        {
            get; set;
        }

        internal bool IsClosed { get; set; }
        internal bool IsDesktop { get; set; }
        internal bool WeatherForegroundPending { get; set; }
        internal DispatcherTimer? EditorWindowProbe { get; set; }
        internal Queue<IReadOnlyList<IStorageItem>> PendingFileImports { get; } = new();
        internal IDisposable? DesktopMcpWindowRegistration { get; set; }
    }

    private sealed class PendingUnhandledException
    {
        internal Exception? Exception { get; set; }
    }

    /// <summary>
        /// Initializes the singleton application object. This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App() : this(CreateHost)
    {
    }

    internal App(Func<IHost> hostFactory)
    {
        UnhandledException += OnUnhandledException;
        _initializeHost = new Lazy<Task>(() => StartHostAsync(hostFactory));
        InitializeComponent();
        Suspending += OnSuspending;
    }

    private void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        // Keep the UI process alive so the user can see and dismiss the failure.
        args.Handled = true;

        try
        {
            LogUnhandledException(args.Exception);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"记录未处理异常失败: {exception}");
        }

        try
        {
            ShowUnhandledExceptionToast(Window.Current, args.Exception);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"显示未处理异常提示失败: {exception}");
        }
    }

    private void ShowUnhandledExceptionToast(Window window, Exception exception)
    {
        if (window.Content is not WindowToastHost)
        {
            var pending = _pendingUnhandledExceptions.GetValue(
                window,
                currentWindow =>
                {
                    var state = new PendingUnhandledException();
                    currentWindow.Closed += (_, _) => state.Exception = null;
                    return state;
                });
            pending.Exception = exception;
            return;
        }

        window.ShowErrorToast(UnhandledExceptionToastTitle, exception);
    }

    private void ShowPendingUnhandledException(Window window)
    {
        if (!_pendingUnhandledExceptions.TryGetValue(window, out var pending) ||
            pending.Exception is not { } exception)
        {
            return;
        }

        pending.Exception = null;
        try
        {
            window.ShowErrorToast(UnhandledExceptionToastTitle, exception);
        }
        catch (Exception toastException)
        {
            Debug.WriteLine($"显示启动阶段未处理异常提示失败: {toastException}");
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
            var state = new ViewActivation();
            currentWindow.Closed += (_, _) =>
            {
                state.IsClosed = true;
                state.PendingFileImports.Clear();
                state.DesktopMcpWindowRegistration?.Dispose();
                state.DesktopMcpWindowRegistration = null;
                IAppHost.TryGetService<ScenePackageImportQueue>()?.Clear(currentWindow);
                StopEditorWindowProbe(state);
            };
            return state;
        });
        activation.Kind = activationKind;
        UpdateSentryLifetimeTag(IsLockScreenActivation(activationKind));
        if (pendingImportFiles is { Count: > 0 })
        {
            activation.PendingFileImports.Enqueue(pendingImportFiles);
        }
        try
        {
            await _initializeHost.Value.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogLifecycleError(exception, "应用主机启动失败");
            return;
        }

        if (_isExiting)
        {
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
            if (_isExiting || activation.IsClosed)
            {
                return;
            }

            try
            {
                ShowMainPage(window, activation);
            }
            catch (Exception exception)
            {
                LogLifecycleError(exception, "显示应用页面失败");
            }
        }
    }

    private static bool IsLockScreenActivation(ActivationKind? activationKind) =>
        activationKind is ActivationKind.LockScreen or ActivationKind.LockScreenComponent ||
        LockScreenHosting.IsWindowHostedByLockScreen();

    private void ShowMainPage(Window window, ViewActivation activation)
    {
        var isLockScreen = IsLockScreenActivation(activation.Kind);
        UpdateSentryLifetimeTag(isLockScreen);
        activation.IsDesktop = !isLockScreen;
        if (isLockScreen)
        {
            activation.PendingFileImports.Clear();
            StopEditorWindowProbe(activation);
            WindowTransparency.Enable(window);
        }
        else
        {
            // UWP persists this setting across launches, including builds that used a custom title bar.
            CoreApplication.GetCurrentView().TitleBar.ExtendViewIntoTitleBar = false;
        }

        // Window.Current belongs to the view activated by the system host.
        if (window.Content is not WindowToastHost toastHost)
        {
            var frame = window.Content as Frame ?? new Frame();
            if (ReferenceEquals(window.Content, frame))
            {
                window.Content = null;
            }

            frame.NavigationFailed += OnNavigationFailed;
            toastHost = new WindowToastHost(window, frame);
            window.Content = toastHost;
        }

        var rootFrame = toastHost.Frame;
        rootFrame.Background = new SolidColorBrush(Windows.UI.Colors.Transparent);
        var pageType = isLockScreen ? typeof(MainPage) : typeof(SceneManagerPage);
        // A retained lock view cannot re-enter after its dismissal animation completed.
        var lockScreenRequiresFreshPage = isLockScreen &&
            rootFrame.Content is MainPage { IsDismissalStarted: true };
        var hasPendingFileImports = !isLockScreen && activation.PendingFileImports.Count > 0;
        var fileImportRequiresManager = hasPendingFileImports && rootFrame.Content is not SceneManagerPage;
        var pageChanged = isLockScreen
            ? rootFrame.Content is not MainPage || lockScreenRequiresFreshPage
            : fileImportRequiresManager || rootFrame.Content is not (SceneManagerPage or SceneEditorPage or ScenePreviewPage or ApplicationSettingsPage or EasterPage);
        if (pageChanged)
        {
            if (fileImportRequiresManager && rootFrame.Content is SceneEditorPage)
            {
                IAppHost.TryGetService<ISceneService>()?.FlushPending();
            }

            IAppHost.TryGetService<ILogger<App>>()?.LogInformation(
                "OhMyLockScreen {Version} 启动，生命周期：{Lifetime}",
                AppVersionLong, isLockScreen ? "锁屏" : "场景管理器");
            toastHost.Clear();
            rootFrame.Navigate(pageType);
            rootFrame.BackStack.Clear();
        }

        if (rootFrame.Content is MainPage mainPage)
        {
            // A retained lock-screen view does not run Loaded again. Refresh it
            // on each activation so edits from another app process are visible.
            if (!pageChanged)
            {
                mainPage.RefreshActiveScene();
            }
        }

        ShowPendingUnhandledException(window);
        window.Activate();
        if (hasPendingFileImports && IAppHost.TryGetService<ScenePackageImportQueue>() is { } importQueue)
        {
            while (activation.PendingFileImports.TryDequeue(out var batch))
            {
                importQueue.Enqueue(window, batch);
            }
        }
        if (!isLockScreen && !_isExiting && !activation.IsClosed)
        {
            activation.DesktopMcpWindowRegistration ??=
                IAppHost.TryGetService<ISceneEditorSessionService>()?.RegisterDesktopWindow(window, rootFrame);
            StartEditorWindowProbe(window, activation);
            StartDesktopWeatherLocation(window, activation);
            IAppHost.TryGetService<McpServerService>()?.NotifyDesktopActivated();
        }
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
