using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Core.Models.EditorWindow;
using OhMyLockScreen.FutariNo.Abstractions.Services;
using OhMyLockScreen.FutariNo.Services.EditorWindow;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Controls.UI;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Hosting;
using OhMyLockScreen.Models;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Diagnostics;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Extensions.Registry;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.Registry;
using OhMyLockScreen.Views;
using OhMyLockScreen.Views.SettingsPages;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Core;
using Windows.Networking.Connectivity;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.Devices.Input;

internal static class InfrastructureTests
{
    private static string SettingsPath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "Settings.json");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    internal static async Task RunActivationRoutingAsync(Func<string, Func<Task>, Task> runAsync)
    {
        await runAsync("Frame rate indicator follows the debug setting across views and settings reloads", async () =>
        {
            var app = new App(() => BuildHost(new HostedProbe()));
            var editor = Window.Current;
            var lockWindow = new Window();
            LockScreenHosting.IsHosted = () => ReferenceEquals(Window.Current, lockWindow);

            app.Launch(new LaunchActivatedEventArgs());
            var service = IAppHost.GetRequiredService<SettingsService>();
            var editorHost = (WindowToastHost)editor.Content!;
            Check(editorHost.DebugOverlay is FrameRateIndicator,
                "The editor view did not attach a FrameRateIndicator.");
            var editorIndicator = (FrameRateIndicator)editorHost.DebugOverlay!;
            Check(ReferenceEquals(editorIndicator.CaptureTarget, editorHost.Frame),
                "The editor FrameRateIndicator did not target its Frame.");
            Check(!service.Settings.ShowFrameRate && !editorIndicator.IsActive && !app.DebugSettings.EnableFrameRateCounter,
                "The frame rate indicator should be off by default and DebugSettings.EnableFrameRateCounter must remain off.");
            var page = new DebugSettingsPage();
            page.Settings.ShowFrameRate = true;
            Check(editorIndicator.IsActive && !app.DebugSettings.EnableFrameRateCounter,
                "The editor frame rate indicator did not activate immediately without enabling DebugSettings.EnableFrameRateCounter.");

            service.ReloadSettings();
            Window.Current = lockWindow;
            app.Launch(new LaunchActivatedEventArgs());
            var lockHost = (WindowToastHost)lockWindow.Content!;
            Check(lockHost.DebugOverlay is FrameRateIndicator,
                "The lock view did not attach a FrameRateIndicator.");
            var lockIndicator = (FrameRateIndicator)lockHost.DebugOverlay!;
            Check(ReferenceEquals(lockIndicator.CaptureTarget, lockHost.Frame),
                "The lock FrameRateIndicator did not target its Frame.");
            Check(lockIndicator.IsActive && !app.DebugSettings.EnableFrameRateCounter,
                "The lock view did not use the saved frame rate setting.");

            Window.Current = editor;
            page.Settings.ShowFrameRate = false;
            Check(!editorIndicator.IsActive && !app.DebugSettings.EnableFrameRateCounter,
                "The editor frame rate indicator stayed on after settings reload.");
            Window.Current = lockWindow;
            lockWindow.Dispatcher.Drain();
            Check(!lockIndicator.IsActive && !app.DebugSettings.EnableFrameRateCounter,
                "The lock view frame rate indicator stayed on.");

            lockWindow.Close();
            Check(!lockIndicator.IsActive && lockIndicator.CaptureTarget is null && lockHost.DebugOverlay is null,
                "Closing a view did not detach and disable its FrameRateIndicator.");
            await app.ExitAsync();
        });

        await runAsync("The shared entry routes desktop and lock-screen activations to their own windows", async () =>
        {
            TestEnvironment.SeedCompletedOobe();
            var app = new App(() => BuildHost(new HostedProbe()));
            var editorWindow = Window.Current;
            var lockWindow = new Window();
            LockScreenHosting.IsHosted = () => ReferenceEquals(Window.Current, lockWindow);

            app.Launch(new LaunchActivatedEventArgs());
            Check(App.CurrentSentryLifetime == App.SentryEditorLifetime, "Ordinary launch did not set editor lifetime tag.");
            var editorFrame = ((WindowToastHost)editorWindow.Content!).Frame;
            Check(editorFrame.Content is SceneManagerPage, "Ordinary launch did not open the scene manager.");
            Check(editorFrame.Navigate(typeof(ApplicationSettingsPage)), "Could not navigate to settings.");
            var settingsPage = editorFrame.Content;

            Window.Current = lockWindow;
            app.Launch(new LaunchActivatedEventArgs());
            Check(App.CurrentSentryLifetime == App.SentryLockScreenLifetime, "Hosted launch did not set lockscreen lifetime tag.");
            var lockFrame = ((WindowToastHost)lockWindow.Content!).Frame;
            Check(lockFrame.Content is MainPage, "Hosted launch did not open the lock-screen page.");
            var firstLockPage = (MainPage)lockFrame.Content!;

            LockScreenHosting.IsHosted = () => false;
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreenComponent));
            Check(App.CurrentSentryLifetime == App.SentryLockScreenLifetime, "Lock-screen activation did not keep lockscreen lifetime tag.");
            Check(ReferenceEquals(lockFrame.Content, firstLockPage), "Explicit lock-screen activation did not retain the active page.");

            firstLockPage.RootScenePresenter.ActualHeight = 720;
            firstLockPage.Load();
            firstLockPage.ReleasePointer(firstLockPage.PressPointer(PointerDeviceType.Mouse).Pointer);
            Check(firstLockPage.IsDismissalStarted, "The lock-screen page did not start dismissing.");
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            Check(lockFrame.Content is MainPage && !ReferenceEquals(lockFrame.Content, firstLockPage),
                "Reactivation reused a dismissing lock-screen page.");

            Window.Current = editorWindow;
            app.Launch(new LaunchActivatedEventArgs());
            Check(App.CurrentSentryLifetime == App.SentryEditorLifetime, "Desktop relaunch did not restore editor lifetime tag.");
            Check(ReferenceEquals(editorFrame.Content, settingsPage), "Desktop relaunch lost the current settings page.");
            Storyboard.LastCreated!.Advance(TimeSpan.FromMilliseconds(300));
            await app.ExitAsync();
        });

        await runAsync("Losing the hosted lock window before host creation exits immediately", async () =>
        {
            var probe = new HostedProbe();
            var app = new App(() => BuildHost(probe), deferStartupUntilLoadingOverlayRendered: true);
            var view = new ViewContext(useSynchronizationContext: false);
            view.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            Check(view.Window.Content is OhMyLockScreen.Controls.UI.LockScreenLoadingOverlay,
                "The lock window was not waiting for the first layout.");

            LockScreenHosting.IsHosted = () => false;
            view.Invoke(view.Window.Close);
            Check(CoreApplication.ExitCalls == 1, "Losing the loading window did not immediately exit.");
            view.Drain();
            await app.ExitAsync();
            Check(probe.Starts == 0 && CoreApplication.ExitCalls == 1,
                "The queued activation started the host or exited twice.");
        });

        await runAsync("Only an active desktop view keeps the app alive after the lock window closes", async () =>
        {
            TestEnvironment.SeedCompletedOobe();
            LockScreenHosting.IsHosted = () => false;
            var app = new App(() => BuildHost(new HostedProbe()));
            app.Launch(new LaunchActivatedEventArgs());

            var first = new ViewContext();
            first.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen)));
            first.Invoke(first.Window.Close);
            Check(CoreApplication.ExitCalls == 0, "Losing a lock window also closed the editor.");

            Windows.UI.ViewManagement.ApplicationView.GetForCurrentView().RaiseConsolidated();
            var second = new ViewContext();
            second.Invoke(() =>
            {
                app.Activate(new ActivatedEventArgs(ActivationKind.LockScreenComponent));
                var page = (MainPage)((WindowToastHost)second.Window.Content!).Frame.Content!;
                page.Load();
                page.Unload();
                Check(CoreApplication.ExitCalls == 0, "Unloading the page was mistaken for closing the window.");
                second.Window.Close();
            });
            Check(CoreApplication.ExitCalls == 1, "A consolidated editor blocked exit after the lock window closed.");
            await app.ExitAsync();
        });

        await runAsync("Closing a desktop window during startup does not trigger emergency exit", async () =>
        {
            LockScreenHosting.IsHosted = () => false;
            var probe = new HostedProbe { StartGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            var app = new App(() => BuildHost(probe));
            app.Launch(new LaunchActivatedEventArgs());
            Window.Current.Close();
            Check(CoreApplication.ExitCalls == 0, "The pending desktop launch was mistaken for a lost lock window.");
            probe.StartGate.SetResult();
            await app.ExitAsync();
        });
    }

    internal static async Task RunLoopbackProxyAsync(Func<string, Func<Task>, Task> runAsync)
    {
        await runAsync("Only a loopback proxy and failed connections to both sites trigger a warning", async () =>
        {
            var http = new ProbeHandler();
            using var detector = new LoopbackProxyDetector(new HttpClient(http));
            Task<bool> CheckAsync() => detector.CheckAsync(CancellationToken.None);

            Check(!await CheckAsync(), "A direct connection triggered a warning.");
            NetworkInformation.GetProxyConfigurationAsync = _ => new([new("http://192.168.1.1:8080")]);
            Check(!await CheckAsync(), "A remote proxy triggered a warning.");
            NetworkInformation.GetProxyConfigurationAsync = _ => throw new InvalidOperationException();
            Check(!await CheckAsync() && http.Requests.Count == 0, "A missing proxy configuration initiated a probe.");

            foreach (var host in new[] { "localhost", "127.0.0.1", "127.0.0.2", "[::1]", "[::ffff:127.0.0.1]" })
            {
                NetworkInformation.GetProxyConfigurationAsync = _ => new([new($"http://{host}:7890")]);
                Check(await CheckAsync(), $"Missed loopback proxy {host}.");
            }

            http.Requests.Clear();
            NetworkInformation.GetProxyConfigurationAsync = target => target.Host == "www.microsoft.com"
                ? new([]) : new([new("http://localhost:7890")]);
            http.Respond = () => new HttpResponseMessage(System.Net.HttpStatusCode.MethodNotAllowed);
            Check(!await CheckAsync() && http.Requests.Count == 1, "An HTTP response was mistaken for a network failure.");
            http.Requests.Clear();
            http.Respond = () => http.Requests.Count == 1 ? throw new TaskCanceledException() : new HttpResponseMessage();
            Check(!await CheckAsync() && http.Requests.Distinct().Count() == 2, "A single timeout triggered a warning.");
            http.Respond = () => throw new TaskCanceledException();
            Check(await CheckAsync(), "Repeated timeouts behind a site-specific loopback proxy were ignored.");
        });

        await runAsync("A desktop network change shows one persistent, dismissible proxy warning", async () =>
        {
            var http = new ProbeHandler();
            var app = new App(() => BuildHost(new HostedProbe(), configureServices: services =>
                services.AddSingleton(_ => new LoopbackProxyDetector(new HttpClient(http)))));
            var desktop = new ViewContext(useSynchronizationContext: false);
            desktop.Window.EnforceThreadAccess = true;
            LockScreenHosting.IsHosted = () => !ReferenceEquals(Window.Current, desktop.Window);
            app.Launch(new LaunchActivatedEventArgs());
            Check(NetworkInformation.Subscribers == 0, "The lock screen started a network check.");
            var initialLookup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            NetworkInformation.GetProxyConfigurationAsync = target =>
            {
                if (target.Host == "weatherapi.market.xiaomi.com")
                {
                    initialLookup.TrySetResult();
                }
                return new([]);
            };
            desktop.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            desktop.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            Check(NetworkInformation.Subscribers == 1, "Desktop activation duplicated the network subscription.");
            await initialLookup.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(http.Requests.Count == 0, "Direct desktop startup initiated an HTTP request.");
            desktop.Drain();
            NetworkInformation.GetProxyConfigurationAsync = _ => new([new("http://localhost:7890")]);
            NetworkInformation.Notify();
            NetworkInformation.Notify();
            await WaitForDispatchAsync(desktop.Window.Dispatcher);
            desktop.Drain();
            desktop.Invoke(() =>
            {
                var host = (WindowToastHost)desktop.Window.Content!;
                var message = host.Toasts.Messages.Single();
                Check(message.Severity == Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning &&
                      !message.AutoClose && message.CanUserClose && message.Message.Contains("回环代理"),
                    "The proxy warning cannot be dismissed manually or closes automatically.");
                message.Close();
                app.Launch(new LaunchActivatedEventArgs());
                Check(NetworkInformation.Subscribers == 0, "A dismissed warning was rearmed.");
                desktop.Window.Close();
            });
            Check(http.Requests.Count == 2 && desktop.Window.WrongThreadContentAccesses == 0,
                "Network changes duplicated checks or delivered the warning outside the desktop UI thread.");
            await app.ExitAsync();
        });

        await runAsync("Closing a window drops its queued proxy warning and cancels pending checks", async () =>
        {
            NetworkInformation.GetProxyConfigurationAsync = _ => new([new("http://[::1]:7890")]);
            LockScreenHosting.IsHosted = () => false;
            var app = new App(() => BuildHost(new HostedProbe(), configureServices: services =>
                services.AddSingleton(_ => new LoopbackProxyDetector(new HttpClient(new ProbeHandler())))));
            var view = new ViewContext(useSynchronizationContext: false);
            view.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            view.Drain();
            await WaitForDispatchAsync(view.Window.Dispatcher);
            view.Invoke(view.Window.Close);
            view.Drain();
            view.Invoke(() => Check(((WindowToastHost)view.Window.Content!).Toasts.Messages.Count == 0,
                "A queued warning reached the closed window."));

            var pending = new ViewContext(useSynchronizationContext: false);
            pending.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            Check(NetworkInformation.Subscribers == 1, "A new window did not start a check.");
            pending.Invoke(pending.Window.Close);
            Check(NetworkInformation.Subscribers == 0, "Closing a window leaked its network listener.");
            await app.ExitAsync();
        });
    }

    private sealed class ProbeHandler : HttpMessageHandler
    {
        internal List<Uri> Requests { get; } = [];
        internal Func<HttpResponseMessage> Respond { get; set; } = () => throw new HttpRequestException();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Method == HttpMethod.Head, "Connectivity check requested a response body.");
            Requests.Add(request.RequestUri!);
            return Task.FromResult(Respond());
        }
    }

    internal static async Task RunOobeAsync(Func<string, Func<Task>, Task> runAsync)
    {
        await runAsync("First desktop launch retains OOBE across activations and isolates the lock screen", async () =>
        {
            var app = new App(() => BuildHost(new HostedProbe()));
            var desktop = Window.Current;
            LockScreenHosting.IsHosted = () => !ReferenceEquals(Window.Current, desktop);
            app.Launch(new LaunchActivatedEventArgs());
            var frame = ((WindowToastHost)desktop.Content!).Frame;
            var page = frame.Content;
            Check(page is OobePage && !frame.CanGoBack, "A new installation did not start directly in OOBE.");
            Window.Current = new Window();
            app.Launch(new LaunchActivatedEventArgs());
            Check(Window.Current.Content is WindowToastHost { Frame.Content: MainPage }, "OOBE replaced the lock screen.");
            Window.Current = desktop;
            app.Launch(new LaunchActivatedEventArgs());
            Check(ReferenceEquals(page, frame.Content), "Reactivation reset the current OOBE step.");
            await app.ExitAsync();
            Check(!ConfigureFileHelper.LoadConfig<Settings>(SettingsPath).IsOobeCompleted, "Closing completed OOBE.");
        });

        await runAsync("OOBE actions, restart, telemetry and root editor back navigation persist correctly", async () =>
        {
            File.WriteAllText(SettingsPath, """{"EnableSentryTelemetry":false}""");
            var app = CreateOobeApp();
            app.Launch(new LaunchActivatedEventArgs());
            var frame = ((WindowToastHost)Window.Current.Content!).Frame;
            var settings = IAppHost.GetRequiredService<SettingsService>().Settings;
            var scenes = IAppHost.GetRequiredService<ISceneService>();
            var active = scenes.ActiveSceneId;
            Check(frame.Content is OobePage && !settings.EnableSentryTelemetry, "Old settings skipped OOBE or reset telemetry.");
            object? parameter = null;
            frame.Navigated += (_, args) => parameter = args.Parameter;
            foreach (var action in new[] { OobeAction.Explore, OobeAction.ImportWallpaper, OobeAction.OpenShowcase })
            {
                DesktopNavigation.CompleteOobe(frame, settings, scenes, action, false);
                Check(frame.Content is SceneManagerPage && !frame.CanGoBack && Equals(parameter, action),
                    $"Incorrect manager destination for {action}.");
                var manager = (SceneManagerPage)frame.Content!;
                manager.FinishImportQueue();
                manager.FinishImportQueue();
                Check(manager.WallpaperRequests == (action == OobeAction.ImportWallpaper ? 1 : 0)
                    && manager.ShowcaseRequests == (action == OobeAction.OpenShowcase ? 1 : 0),
                    $"Manager did not execute {action} exactly once.");
                Check(ConfigureFileHelper.LoadConfig<Settings>(SettingsPath).IsOobeCompleted, "Completion was not saved.");
                frame.Navigate(typeof(ApplicationSettingsPage));
                new GeneralSettingsPage().ClickRestartOobe();
                Check(frame.Content is OobePage && !frame.CanGoBack && !settings.EnableSentryTelemetry
                    && !ConfigureFileHelper.LoadConfig<Settings>(SettingsPath).IsOobeCompleted, "Restart did not reset only OOBE.");
            }

            settings.EnableSentryTelemetry = true;
            DesktopNavigation.CompleteOobe(frame, settings, scenes, OobeAction.CreateScene, false);
            DesktopNavigation.CompleteOobe(frame, settings, scenes, OobeAction.CreateScene, false);
            var created = scenes.GetScenes().Single(scene => scene.Id != active);
            Check(frame.Content is SceneEditorPage && !frame.CanGoBack && Equals(parameter, created.Id)
                && scenes.ActiveSceneId == active && created.Name == "新场景", "Create did not open exactly one independent scene.");
            var edited = scenes.Load(created.Id);
            edited.Name = "已编辑";
            scenes.QueueSave(edited);
            DesktopNavigation.LeaveEditor(frame, scenes);
            Check(frame.Content is SceneManagerPage && !frame.CanGoBack && !scenes.HasPendingChanges(created.Id)
                && scenes.Load(created.Id).Name == edited.Name, "Root editor back did not save and open the manager.");
            await app.ExitAsync();
            var saved = ConfigureFileHelper.LoadConfig<Settings>(SettingsPath);
            Check(saved.IsOobeCompleted && saved.EnableSentryTelemetry, "Completion or telemetry was lost.");
        });

        await runAsync("File activation during OOBE keeps ordered imports before the chosen action", async () =>
        {
            var app = CreateOobeApp();
            var first = new StorageFile { Path = @"C:\Scenes\first.omls" };
            var second = new StorageFile { Path = @"C:\Scenes\second.omls" };
            app.ActivateFile(new FileActivatedEventArgs([first]));
            var window = Window.Current;
            var frame = ((WindowToastHost)window.Content!).Frame;
            var page = frame.Content;
            app.ActivateFile(new FileActivatedEventArgs([second]));
            Check(page is OobePage && ReferenceEquals(page, frame.Content), "File activation bypassed or restarted OOBE.");
            var scenes = IAppHost.GetRequiredService<ISceneService>();
            var queue = IAppHost.GetRequiredService<ScenePackageImportQueue>();
            object? parameter = null;
            frame.Navigated += (_, args) => parameter = args.Parameter;
            DesktopNavigation.CompleteOobe(frame, IAppHost.GetRequiredService<SettingsService>().Settings, scenes,
                OobeAction.CreateScene, queue.HasPending(window));
            Check(frame.Content is SceneManagerPage && !frame.CanGoBack && parameter is OobeAction.CreateScene
                && scenes.GetScenes().Count == 1, "Scene creation did not defer to package imports.");
            Check(queue.TryDequeue(window, out var one) && one.Single() == first &&
                queue.TryDequeue(window, out var two) && two.Single() == second && !queue.HasPending(window),
                "File activations were lost, duplicated or reordered.");
            var manager = (SceneManagerPage)frame.Content!;
            manager.FinishImportQueue();
            manager.FinishImportQueue();
            Check(frame.Content is SceneEditorPage && !frame.CanGoBack && scenes.GetScenes().Count == 2,
                "Cancelled imports did not resume the deferred action exactly once.");
            await app.ExitAsync();
        });
    }

    private static App CreateOobeApp()
    {
        LockScreenHosting.IsHosted = () => false;
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(LayoutFeatureSettings).Assembly);
        return new App(() => BuildHost(new HostedProbe(), configureServices: services =>
        {
            services.AddSingleton<ISceneService>(provider => new SceneService(
                provider.GetRequiredService<SettingsService>(),
                provider.GetRequiredService<ILogger<SceneService>>(),
                ApplicationData.Current.LocalFolder.Path));
            services.AddSingleton<ScenePackageImportQueue>();
        }));
    }

    internal static Task RunDesktopMicaBackdropAsync(Func<string, Func<Task>, Task> runAsync) =>
        runAsync("Desktop windows follow EnableMicaBackdrop while lock-screen windows remain transparent", async () =>
        {
            var app = new App(() => BuildHost(new HostedProbe()));
            var desktopStyle = new Style { TargetType = typeof(Frame) };
            app.Resources[DesktopBackdrop.DesktopRootFrameStyleKey] = desktopStyle;

            var editorWindow = Window.Current;
            var lockWindow = new Window();
            LockScreenHosting.IsHosted = () => ReferenceEquals(Window.Current, lockWindow);

            app.Launch(new LaunchActivatedEventArgs());
            var settingsService = IAppHost.GetRequiredService<SettingsService>();
            Check(settingsService.Settings.EnableMicaBackdrop, "EnableMicaBackdrop should default to true.");

            var editorFrame = ((WindowToastHost)editorWindow.Content!).Frame;
            Check(ReferenceEquals(editorFrame.Style, desktopStyle), "Desktop frame did not receive DesktopRootFrameStyle.");
            Check(Microsoft.UI.Xaml.Controls.BackdropMaterial.GetApplyToRootOrPageBackground(editorFrame),
                "Desktop launch did not enable Mica backdrop by default.");

            Window.Current = lockWindow;
            app.Launch(new LaunchActivatedEventArgs());
            var lockFrame = ((WindowToastHost)lockWindow.Content!).Frame;
            Check(!Microsoft.UI.Xaml.Controls.BackdropMaterial.GetApplyToRootOrPageBackground(lockFrame),
                "Lock-screen window must not enable Mica backdrop.");
            Check(lockFrame.Style is null, "Lock-screen frame must not use DesktopRootFrameStyle.");
            Check(lockFrame.Background is SolidColorBrush lockBg && lockBg.Color == Colors.Transparent,
                "Lock-screen frame must keep a transparent background.");

            Window.Current = editorWindow;
            settingsService.Settings.EnableMicaBackdrop = false;
            Check(!Microsoft.UI.Xaml.Controls.BackdropMaterial.GetApplyToRootOrPageBackground(editorFrame),
                "Disabling EnableMicaBackdrop did not turn off Mica on the desktop frame.");
            Check(editorFrame.Background is null,
                "Disabling EnableMicaBackdrop did not clear local Background so style fallback can apply.");
            Check(!Microsoft.UI.Xaml.Controls.BackdropMaterial.GetApplyToRootOrPageBackground(lockFrame),
                "Lock-screen window changed Mica state when setting toggled off.");

            // Reload from disk to verify persistence and Settings instance replacement handling.
            settingsService.ReloadSettings();
            Check(!settingsService.Settings.EnableMicaBackdrop,
                "EnableMicaBackdrop = false was not persisted and reloaded.");
            Check(!Microsoft.UI.Xaml.Controls.BackdropMaterial.GetApplyToRootOrPageBackground(editorFrame),
                "Reloading disabled Mica setting did not keep desktop frame Mica off.");

            settingsService.Settings.EnableMicaBackdrop = true;
            Check(Microsoft.UI.Xaml.Controls.BackdropMaterial.GetApplyToRootOrPageBackground(editorFrame),
                "Re-enabling EnableMicaBackdrop after reload did not re-enable Mica on the desktop frame.");
            Check(!Microsoft.UI.Xaml.Controls.BackdropMaterial.GetApplyToRootOrPageBackground(lockFrame),
                "Re-enabling EnableMicaBackdrop must never enable Mica on the lock-screen frame.");

            editorWindow.Close();
            Window.Current = editorWindow;
            settingsService.Settings.EnableMicaBackdrop = false;
            Check(Microsoft.UI.Xaml.Controls.BackdropMaterial.GetApplyToRootOrPageBackground(editorFrame),
                "Closed desktop window should no longer react to EnableMicaBackdrop changes.");

            await app.ExitAsync();
        });

    internal static async Task RunFileActivationRoutingAsync(Func<string, Func<Task>, Task> runAsync)
    {
        await runAsync("File activation routes desktop views to SceneManagerPage, flushes pending edits, and isolates lock views", async () =>
        {
            TestEnvironment.SeedCompletedOobe();
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(LayoutFeatureSettings).Assembly);

            var app = new App(() => BuildHost(new HostedProbe(), configureServices: services =>
            {
                services.AddSingleton(provider => new SceneService(
                    provider.GetRequiredService<SettingsService>(),
                    provider.GetRequiredService<ILogger<SceneService>>(),
                    ApplicationData.Current.LocalFolder.Path));
                services.AddSingleton<ISceneService>(provider => provider.GetRequiredService<SceneService>());
                services.AddSingleton<ScenePackageImportQueue>();
            }));
            LockScreenHosting.IsHosted = () => false;

            var editorWindow = Window.Current;
            var coldFile = new StorageFile { Path = @"C:\Scenes\cold.omls" };
            app.ActivateFile(new FileActivatedEventArgs([coldFile]));

            var editorFrame = ((WindowToastHost)editorWindow.Content!).Frame;
            Check(editorFrame.Content is SceneManagerPage && editorFrame.BackStack.Count == 0,
                "Cold-start file activation did not open SceneManagerPage with a clean back stack.");
            var queue = IAppHost.GetRequiredService<ScenePackageImportQueue>();
            Check(queue.TryDequeue(editorWindow, out var coldBatch) && coldBatch.SequenceEqual([coldFile]),
                "Cold-start file activation did not enqueue the activated file.");

            // Warm-start on SceneManagerPage retains the current page instance.
            var managerPage = editorFrame.Content;
            var warmFile = new StorageFile { Path = @"C:\Scenes\warm.omls" };
            app.Activate(new FileActivatedEventArgs([warmFile]));
            Check(ReferenceEquals(editorFrame.Content, managerPage),
                "File activation on SceneManagerPage replaced the active page instance.");
            Check(queue.TryDequeue(editorWindow, out var warmBatch) && warmBatch.SequenceEqual([warmFile]),
                "Warm-start file activation on SceneManagerPage did not enqueue the activated file.");

            // Warm-start from SceneEditorPage flushes pending scene changes before returning to SceneManagerPage.
            var scenes = IAppHost.GetRequiredService<ISceneService>();
            var activeScene = scenes.Load(scenes.ActiveSceneId);
            activeScene.Name = "激活前未落盘命名";
            scenes.QueueSave(activeScene);
            Check(scenes.HasPendingChanges(activeScene.SceneId), "SceneService did not mark queued scene changes as pending.");
            Check(editorFrame.Navigate(typeof(SceneEditorPage)), "Could not navigate to SceneEditorPage.");
            Check(editorFrame.BackStack.Count == 1, "Navigating to SceneEditorPage did not push a back stack entry.");

            var editorFile = new StorageFile { Path = @"C:\Scenes\from-editor.omls" };
            app.ActivateFile(new FileActivatedEventArgs([editorFile]));
            Check(editorFrame.Content is SceneManagerPage && editorFrame.BackStack.Count == 0,
                "File activation from SceneEditorPage did not reset back to SceneManagerPage.");
            Check(!scenes.HasPendingChanges(activeScene.SceneId) && scenes.Load(activeScene.SceneId).Name == "激活前未落盘命名",
                "File activation left pending edits unflushed when leaving SceneEditorPage.");
            Check(queue.TryDequeue(editorWindow, out var editorBatch) && editorBatch.SequenceEqual([editorFile]),
                "File activation from SceneEditorPage did not deliver files.");

            // Warm-start from ScenePreviewPage and ApplicationSettingsPage also returns to SceneManagerPage.
            Check(editorFrame.Navigate(typeof(ScenePreviewPage)), "Could not navigate to ScenePreviewPage.");
            var previewFile = new StorageFile { Path = @"C:\Scenes\from-preview.omls" };
            app.ActivateFile(new FileActivatedEventArgs([previewFile]));
            Check(editorFrame.Content is SceneManagerPage && editorFrame.BackStack.Count == 0,
                "File activation from ScenePreviewPage did not return to SceneManagerPage.");
            Check(queue.TryDequeue(editorWindow, out var previewBatch) && previewBatch.SequenceEqual([previewFile]),
                "File activation from ScenePreviewPage did not deliver files.");

            Check(editorFrame.Navigate(typeof(ApplicationSettingsPage)), "Could not navigate to ApplicationSettingsPage.");
            var settingsFile = new StorageFile { Path = @"C:\Scenes\from-settings.omls" };
            app.ActivateFile(new FileActivatedEventArgs([settingsFile]));
            Check(editorFrame.Content is SceneManagerPage && editorFrame.BackStack.Count == 0,
                "File activation from ApplicationSettingsPage did not return to SceneManagerPage.");
            Check(queue.TryDequeue(editorWindow, out var settingsBatch) && settingsBatch.SequenceEqual([settingsFile]),
                "File activation from ApplicationSettingsPage did not deliver files.");

            // Lock-screen windows discard file activation imports and stay on MainPage.
            var lockWindow = new Window();
            Window.Current = lockWindow;
            LockScreenHosting.IsHosted = () => ReferenceEquals(Window.Current, lockWindow);
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            var lockFrame = ((WindowToastHost)lockWindow.Content!).Frame;
            var lockPage = lockFrame.Content;
            Check(lockPage is MainPage, "Lock-screen activation did not show MainPage.");

            var ignoredLockFile = new StorageFile { Path = @"C:\Scenes\ignored-on-lock.omls" };
            app.ActivateFile(new FileActivatedEventArgs([ignoredLockFile]));
            Check(ReferenceEquals(lockFrame.Content, lockPage) && !queue.HasPending(lockWindow),
                "File activation modified or queued imports on a lock-screen window.");

            // Closing a desktop window clears its queued imports.
            Window.Current = editorWindow;
            LockScreenHosting.IsHosted = () => false;
            queue.Enqueue(editorWindow, [new StorageFile { Path = @"C:\Scenes\before-close.omls" }]);
            Check(queue.HasPending(editorWindow), "Queue did not hold pending file before window close.");
            editorWindow.Close();
            Check(!queue.HasPending(editorWindow), "Closing the desktop window did not clear pending file imports.");

            await app.ExitAsync();
        });

        await runAsync("Queued file activations during delayed startup preserve every batch in FIFO order", async () =>
        {
            TestEnvironment.SeedCompletedOobe();
            var probe = new HostedProbe { StartGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            var app = new App(() => BuildHost(probe, configureServices: services => services.AddSingleton<ScenePackageImportQueue>()));
            LockScreenHosting.IsHosted = () => false;

            var view = new ViewContext();
            var first = new StorageFile { Path = @"C:\Scenes\first.omls" };
            var second = new StorageFile { Path = @"C:\Scenes\second.omls" };
            view.Invoke(() => app.ActivateFile(new FileActivatedEventArgs([first])));
            view.Invoke(() => app.ActivateFile(new FileActivatedEventArgs([second])));
            Check(view.Window.Content == null, "File activation rendered before host startup completed.");

            probe.StartGate.SetResult();
            var stopwatch = Stopwatch.StartNew();
            while (view.Window.Content is not WindowToastHost { Frame.Content: SceneManagerPage })
            {
                Check(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "Queued file activations did not reach SceneManagerPage.");
                view.Drain();
                await Task.Delay(10);
            }
            view.Drain();

            var queue = IAppHost.GetRequiredService<ScenePackageImportQueue>();
            Check(queue.TryDequeue(view.Window, out var batch1) && batch1.SequenceEqual([first]),
                "Delayed startup lost or reordered the first file activation batch.");
            Check(queue.TryDequeue(view.Window, out var batch2) && batch2.SequenceEqual([second]),
                "Delayed startup lost or reordered the second file activation batch.");
            Check(!queue.HasPending(view.Window), "Unexpected extra batches remained in the queue.");

            await app.ExitAsync();
        });
    }

    internal static Task RunEditorWindowRecoveryAsync(Func<string, Func<Task>, Task> runAsync) =>
        runAsync("Only an unframed desktop editor starts recovery after the probe times out", async () =>
        {
            var app = new App(() => BuildHost(new HostedProbe()));
            var launches = new List<string>();
            Windows.ApplicationModel.FullTrustProcessLauncher.Launch = parameterGroup =>
            {
                launches.Add(parameterGroup);
                return Task.CompletedTask;
            };

            app.Launch(new LaunchActivatedEventArgs());
            Check(DispatcherTimer.Created.Count == 0, "Lock-screen launch started an editor probe.");

            LockScreenHosting.IsHosted = () => false;
            var editorWindow = Window.Current = new Window();
            (string RootClass, int Cloaked) shape = ("Windows.UI.Core.CoreWindow", 1);
            WindowShapeProbe.GetShape = window =>
            {
                Check(ReferenceEquals(window, editorWindow.CoreWindow), "Probe sampled the wrong window.");
                return shape;
            };
            app.Launch(new LaunchActivatedEventArgs());
            var probe = DispatcherTimer.LastCreated!;
            app.Launch(new LaunchActivatedEventArgs());
            Check(ReferenceEquals(probe, DispatcherTimer.LastCreated), "Repeated activation started a second probe.");
            probe.Advance();
            Check(probe.IsEnabled && launches.Count == 0, "Recovery started before the frame could attach.");

            shape = (WindowShapeProbe.ApplicationFrameClass, 0);
            probe.Advance();
            Check(!probe.IsEnabled && launches.Count == 0, "A normal frame started recovery.");

            shape = (WindowShapeProbe.HostBridgeClass, 1);
            app.Launch(new LaunchActivatedEventArgs());
            probe = DispatcherTimer.LastCreated!;
            probe.Advance();
            Check(!probe.IsEnabled && launches.Count == 0, "A host bridge started recovery.");

            shape = ("Windows.UI.Core.CoreWindow", 1);
            app.Launch(new LaunchActivatedEventArgs());
            probe = DispatcherTimer.LastCreated!;
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            Check(!probe.IsEnabled && launches.Count == 0, "Switching to a lock-screen activation left the editor probe running.");
            await app.ExitAsync();
        });

    internal static Task RunEditorRecoveryExitAsync(Func<string, Func<Task>, Task> runAsync) =>
        runAsync("A timed-out editor exits once the recovery helper is launched", async () =>
        {
            LockScreenHosting.IsHosted = () => false;
            WindowShapeProbe.GetShape = _ => ("Windows.UI.Core.CoreWindow", 1);
            var launched = new TaskCompletionSource();
            var stopping = new TaskCompletionSource();
            var host = new HostedProbe { StopGate = stopping };
            var app = new App(() => BuildHost(host));
            var launches = new List<string>();
            Windows.ApplicationModel.FullTrustProcessLauncher.Launch = parameterGroup =>
            {
                launches.Add(parameterGroup);
                return launched.Task;
            };

            var editorWindow = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            var probe = DispatcherTimer.LastCreated!;
            await Task.Delay(TimeSpan.FromMilliseconds(2100));
            Window.Current = editorWindow;
            probe.Advance();
            app.Launch(new LaunchActivatedEventArgs());

            var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, EditorWindowRecoveryProtocol.DirectoryName);
            var request = Directory.GetFiles(directory, "*" + EditorWindowRecoveryProtocol.RequestExtension).Single();
            Check(!probe.IsEnabled && ReferenceEquals(probe, DispatcherTimer.LastCreated) && launches.SequenceEqual(["EditorWindowRecovery"]),
                "The timed-out editor did not hand off recovery exactly once.");
            Check(CoreApplication.ExitCalls == 0 && host.Stops == 0, "The app began shutting down before launching the helper.");

            launched.SetResult();
            Check(host.Stops == 1, "The app did not start shutting down after launching the helper.");
            stopping.SetResult();
            await app.ExitAsync();
            Check(CoreApplication.ExitCalls == 1 && IAppHost.Host is null, "Recovery did not stop the app host and exit.");
            Check(File.Exists(request), "The app removed the request before the helper could read it.");
        });

    internal static Task RunEditorRelaunchAsync(Func<string, Func<Task>, Task> runAsync) =>
        runAsync("Editor relaunch reports readiness only after the desktop window is visible", async () =>
        {
            LockScreenHosting.IsHosted = () => false;
            var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, EditorWindowRecoveryProtocol.DirectoryName);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, EditorWindowRecoveryProtocol.LaunchRequestName), string.Empty);
            var ready = Path.Combine(directory, EditorWindowRecoveryProtocol.LaunchReadyName);
            var helperLaunches = 0;
            Windows.ApplicationModel.FullTrustProcessLauncher.Launch = _ =>
            {
                helperLaunches++;
                return Task.CompletedTask;
            };

            var app = new App(() => BuildHost(new HostedProbe()));
            var window = Window.Current;
            (string RootClass, int Cloaked) shape = ("Windows.UI.Core.CoreWindow", 1);
            WindowShapeProbe.GetShape = _ => shape;
            app.Launch(new LaunchActivatedEventArgs());
            var probe = DispatcherTimer.LastCreated!;
            await Task.Delay(TimeSpan.FromMilliseconds(2100));
            Window.Current = window;
            probe.Advance();
            Check(helperLaunches == 0 && !File.Exists(ready), "Relaunch started a second recovery or reported an unframed window.");

            shape = (WindowShapeProbe.ApplicationFrameClass, 1);
            window.SetVisible(true);
            probe.Advance();
            Check(!File.Exists(ready), "A cloaked window was reported as ready.");

            shape = (WindowShapeProbe.ApplicationFrameClass, 0);
            window.SetVisible(false);
            probe.Advance();
            Check(!File.Exists(ready), "A hidden window was reported as ready.");

            window.SetVisible(true);
            probe.Advance();
            Check(File.Exists(ready) && !probe.IsEnabled, "A visible desktop window did not acknowledge relaunch.");
            await app.ExitAsync();
        });

    internal static Task RunShellExperienceRecoveryAsync(Func<string, Func<Task>, Task> runAsync) =>
        runAsync("ShellExperienceDispatcher recovery unregisters only target tokens and falls back to Explorer restart on failure", async () =>
        {
            const string targetAumid = "HelloWRC.Dev.OhMyLockScreen_qf24fex5mxnvp!App";
            const string otherMultiAumid = "Microsoft.Windows.ShellExperienceHost_cw5n1h2txyewy!App";
            const string otherSingleAumid = "Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy!App";

            // 1. Poisoned target alongside unrelated single- and multi-experience AUMIDs.
            using var session = new FakeShellExperienceDispatcherSession();
            var otherSingleToken = session.Seed(otherSingleAumid, isDefault: false);
            var otherMultiDefaultToken = session.Seed(otherMultiAumid, isDefault: true);
            var targetToken = session.Seed(targetAumid, isDefault: false);
            var otherMultiNonDefaultToken = session.Seed(otherMultiAumid, isDefault: false);

            var recovered = ShellExperienceDispatcherRecovery.Recover(
                session,
                targetAumid,
                "UnlockRecoveryProbe_test");
            Check(recovered.Succeeded && recovered.WasRegistered && !recovered.IsRegisteredAfter,
                "Poisoned target AUMID was not recovered cleanly.");
            Check(recovered.UnregisteredTokens.SequenceEqual([targetToken]),
                "Recovery did not unregister the exact target token.");
            Check(session.HasToken(otherSingleToken) && session.HasToken(otherMultiDefaultToken) && session.HasToken(otherMultiNonDefaultToken),
                "Recovery modified unrelated ShellExperience tokens.");
            Check(session.ProbeTokenCount == 0, "Recovery left a probe token registered.");

            // 2. Clean target AUMID reports not recovered (nothing to unregister).
            var cleanResult = ShellExperienceDispatcherRecovery.Recover(
                session,
                targetAumid,
                "UnlockRecoveryProbe_test");
            Check(!cleanResult.Succeeded && !cleanResult.WasRegistered && cleanResult.UnregisteredTokens.Count == 0,
                "Unregistered AUMID should not report automatic recovery success.");

            // 3. Target already has isDefault==1 -> aborts safely and removes probe.
            var existingDefaultToken = session.Seed(targetAumid, isDefault: true);
            var conflictResult = ShellExperienceDispatcherRecovery.Recover(
                session,
                targetAumid,
                "UnlockRecoveryProbe_test");
            Check(!conflictResult.Succeeded &&
                  conflictResult.HResult == ShellExperienceDispatcherRecovery.ErrorInvalidState &&
                  session.HasToken(existingDefaultToken) &&
                  session.ProbeTokenCount == 0,
                "Existing isDefault==1 target should abort safely without removing tokens or leaking probe.");

            // 4. Workflow: automatic recovery + automatic relaunch succeeds without Explorer restart.
            var steps = new List<string>();
            var exitCode = await ShellExperienceDispatcherRecovery.ExecuteRecoveryWorkflowAsync(
                tryRecoverActivation: () => { steps.Add("auto-recover"); return true; },
                terminateRequestProcess: () => steps.Add("terminate"),
                relaunchAsync: () => { steps.Add("relaunch"); return Task.CompletedTask; },
                confirmRestartAsync: () => { steps.Add("confirm"); return Task.FromResult(true); },
                restartExplorer: () => { steps.Add("restart-explorer"); return true; });
            Check(exitCode == 0 && steps.SequenceEqual(["auto-recover", "terminate", "relaunch"]),
                "Successful automatic recovery should relaunch without prompting or restarting Explorer.");

            // 5. Workflow: automatic recovery fails -> prompts and restarts Explorer on confirmation.
            steps.Clear();
            exitCode = await ShellExperienceDispatcherRecovery.ExecuteRecoveryWorkflowAsync(
                tryRecoverActivation: () => { steps.Add("auto-recover"); return false; },
                terminateRequestProcess: () => steps.Add("terminate"),
                relaunchAsync: () => { steps.Add("relaunch"); return Task.CompletedTask; },
                confirmRestartAsync: () => { steps.Add("confirm"); return Task.FromResult(true); },
                restartExplorer: () => { steps.Add("restart-explorer"); return true; });
            Check(exitCode == 0 && steps.SequenceEqual(["auto-recover", "confirm", "terminate", "restart-explorer", "relaunch"]),
                "Failed automatic recovery should fall back to confirming and restarting Explorer.");

            // 6. Workflow: automatic recovery fails and user declines -> stops without restarting Explorer.
            steps.Clear();
            exitCode = await ShellExperienceDispatcherRecovery.ExecuteRecoveryWorkflowAsync(
                tryRecoverActivation: () => { steps.Add("auto-recover"); return false; },
                terminateRequestProcess: () => steps.Add("terminate"),
                relaunchAsync: () => { steps.Add("relaunch"); return Task.CompletedTask; },
                confirmRestartAsync: () => { steps.Add("confirm"); return Task.FromResult(false); },
                restartExplorer: () => { steps.Add("restart-explorer"); return true; });
            Check(exitCode == 0 && steps.SequenceEqual(["auto-recover", "confirm"]),
                "Declining Explorer restart should exit cleanly without restarting or relaunching.");

            // 7. Workflow: automatic recovery succeeds, but relaunch fails -> falls back to Explorer restart.
            steps.Clear();
            var relaunchAttempt = 0;
            exitCode = await ShellExperienceDispatcherRecovery.ExecuteRecoveryWorkflowAsync(
                tryRecoverActivation: () => { steps.Add("auto-recover"); return true; },
                terminateRequestProcess: () => steps.Add("terminate"),
                relaunchAsync: () =>
                {
                    relaunchAttempt++;
                    steps.Add($"relaunch-{relaunchAttempt}");
                    return relaunchAttempt == 1
                        ? Task.FromException(new TimeoutException("Window not ready"))
                        : Task.CompletedTask;
                },
                confirmRestartAsync: () => { steps.Add("confirm"); return Task.FromResult(true); },
                restartExplorer: () => { steps.Add("restart-explorer"); return true; });
            Check(exitCode == 0 && steps.SequenceEqual(["auto-recover", "terminate", "relaunch-1", "confirm", "terminate", "restart-explorer", "relaunch-2"]),
                "Failed automatic relaunch should fall back to confirming and restarting Explorer.");
        });

    private sealed class FakeShellExperienceDispatcherSession : IShellExperienceDispatcherSession
    {
        private sealed class Registration(string aumid, bool isDefault, bool isProbe)
        {
            public string Aumid { get; } = aumid;
            public bool IsDefault { get; set; } = isDefault;
            public bool IsProbe { get; } = isProbe;
        }

        private readonly Dictionary<long, Registration> _registrations = [];
        private long _nextToken = 1;

        public int ProbeTokenCount => _registrations.Values.Count(entry => entry.IsProbe);

        public long Seed(string aumid, bool isDefault)
        {
            var token = _nextToken++;
            _registrations[token] = new Registration(aumid, isDefault, isProbe: false);
            return token;
        }

        public bool HasToken(long token) => _registrations.ContainsKey(token);

        public int IsRegisteredApp(string appUserModelId, out bool isRegistered)
        {
            isRegistered = _registrations.Values.Any(entry =>
                string.Equals(entry.Aumid, appUserModelId, StringComparison.OrdinalIgnoreCase));
            return 0;
        }

        public int RegisterForShellExperienceViewEvents(string appUserModelId, string experienceId, out long token)
        {
            token = _nextToken++;
            _registrations[token] = new Registration(appUserModelId, isDefault: false, isProbe: true);
            return 0;
        }

        public int UnregisterForShellExperienceViewEvents(long token) =>
            _registrations.Remove(token)
                ? 0
                : ShellExperienceDispatcherRecovery.TypeEElementNotFound;

        public int SetDefaultHandlerForAppUserModelId(long token)
        {
            if (!_registrations.TryGetValue(token, out var entry))
            {
                return ShellExperienceDispatcherRecovery.TypeEElementNotFound;
            }

            if (_registrations.Any(pair =>
                pair.Key != token &&
                string.Equals(pair.Value.Aumid, entry.Aumid, StringComparison.OrdinalIgnoreCase) &&
                pair.Value.IsDefault))
            {
                return ShellExperienceDispatcherRecovery.ErrorInvalidState;
            }

            entry.IsDefault = true;
            return 0;
        }

        public void Dispose()
        {
        }
    }

    internal static async Task RunAsync(Action<string, Action> run, Func<string, Func<Task>, Task> runAsync)
    {
        run("Missing configuration creates defaults and supports JSON round trips", () =>
        {
            var config = ConfigureFileHelper.LoadConfigUnWrapped<SampleConfig>(SettingsPath);
            Check(config.Value == 7 && File.Exists(SettingsPath), "Default config was not created.");
            Check(!File.Exists(SettingsPath + ".bak"), "Saving unexpectedly created a backup.");
            config.Value = 42;
            config.Items.Add("one");
            ConfigureFileHelper.SaveConfig(SettingsPath, config, true);
            Check(File.ReadAllText(SettingsPath).Contains('\n'), "Indented output was not formatted.");
            var loaded = ConfigureFileHelper.LoadConfig<SampleConfig>(SettingsPath);
            Check(loaded.Value == 42 && loaded.Items.SequenceEqual(["one"]), "Config did not round trip.");
            var backup = File.ReadAllText(SettingsPath + ".bak");
            ConfigureFileHelper.SaveConfig(SettingsPath, new SampleConfig { Value = 99 });
            Check(File.ReadAllText(SettingsPath + ".bak") == backup, "Saving changed the last loaded backup.");
        });

        run("Valid backup is checked and restored before reporting recovery", () =>
        {
            ConfigureFileHelper.SaveConfig(SettingsPath, new SampleConfig { Value = 31 });
            ConfigureFileHelper.LoadConfig<SampleConfig>(SettingsPath);
            var backup = File.ReadAllText(SettingsPath + ".bak");
            File.WriteAllText(SettingsPath, "invalid main");
            var loaded = ConfigureFileHelper.LoadConfigUnWrapped<SampleConfig>(SettingsPath);
            Check(loaded.Value == 31 && File.ReadAllText(SettingsPath) == backup, "Backup was not restored.");
            Check(ConfigureFileHelper.Errors is [{ Level: 0, Critical: false }], "Recovery error was not recorded.");
        });

        run("Two corrupt configs return defaults without restoring corrupt backup bytes", () =>
        {
            File.WriteAllText(SettingsPath, "invalid main");
            File.WriteAllText(SettingsPath + ".bak", "invalid backup");
            var loaded = ConfigureFileHelper.LoadConfig<SampleConfig>(SettingsPath);
            Check(loaded.Value == 7, "Wrapped load did not return defaults.");
            Check(File.ReadAllText(SettingsPath) == "invalid main" && File.ReadAllText(SettingsPath + ".bak") == "invalid backup",
                "Failed recovery overwrote evidence.");
            Check(ConfigureFileHelper.Errors is [{ Level: 1, Critical: true }], "Fatal error was not recorded.");
            Throws<JsonException>(() => ConfigureFileHelper.LoadConfigUnWrapped<SampleConfig>(SettingsPath));
        });

        run("Backup policy supports global defaults and per-call overrides", () =>
        {
            ConfigureFileHelper.SaveConfig(SettingsPath, new SampleConfig());
            ConfigureFileHelper.IsBackupEnabled = false;
            ConfigureFileHelper.LoadConfigUnWrapped<SampleConfig>(SettingsPath);
            Check(!File.Exists(SettingsPath + ".bak"), "Global backup disable was ignored.");
            ConfigureFileHelper.LoadConfigUnWrapped<SampleConfig>(SettingsPath, true);
            Check(File.Exists(SettingsPath + ".bak"), "Per-call backup enable was ignored.");
            File.WriteAllText(SettingsPath, "invalid");
            Throws<JsonException>(() => ConfigureFileHelper.LoadConfigUnWrapped<SampleConfig>(SettingsPath, false));
            Check(ConfigureFileHelper.LoadConfig<SampleConfig>(SettingsPath, true).Value == 7, "Per-call recovery failed.");
            Throws<FileNotFoundException>(() => ConfigureFileHelper.LoadConfigUnWrapped<SampleConfig>(SettingsPath + ".missing", false, true));
        });

        run("A failed backup write never restores stale data over a valid main file", () =>
        {
            ConfigureFileHelper.SaveConfig(SettingsPath, new SampleConfig { Value = 51 });
            Directory.CreateDirectory(SettingsPath + ".bak");
            Throws<IOException>(() => ConfigureFileHelper.LoadConfigUnWrapped<SampleConfig>(SettingsPath));
            Check(ConfigureFileHelper.LoadConfigUnWrapped<SampleConfig>(SettingsPath, false).Value == 51,
                "Backup write failure replaced the valid main config.");
        });

        run("Stream overloads preserve caller ownership on success and failure", () =>
        {
            using var stream = new MemoryStream();
            ConfigureFileHelper.SaveConfig(stream, new SampleConfig { Value = 81 }, true);
            Check(stream.CanWrite && Encoding.UTF8.GetString(stream.ToArray()).Contains('\n'), "Stream save closed or ignored formatting.");
            stream.Position = 0;
            Check(ConfigureFileHelper.LoadConfigUnWrapped<SampleConfig>(stream).Value == 81 && stream.CanRead, "Stream load closed the stream.");
            using var invalid = new MemoryStream(Encoding.UTF8.GetBytes("invalid"));
            Throws<JsonException>(() => ConfigureFileHelper.LoadConfigUnWrapped<SampleConfig>(invalid));
            Check(invalid.CanRead, "Failed unwrapped load closed the stream.");
            invalid.Position = 0;
            Check(ConfigureFileHelper.LoadConfig<SampleConfig>(invalid).Value == 7 && invalid.CanRead, "Wrapped stream fallback failed.");
            Check(ConfigureFileHelper.Errors is [{ Path: "<stream>", Level: 1 }], "Stream error was not recorded.");
            using var readOnly = new MemoryStream([], writable: false);
            Throws<ArgumentException>(() => ConfigureFileHelper.SaveConfig(readOnly, new SampleConfig()));
            Check(readOnly.CanRead, "Failed stream save closed the caller's stream.");
        });

        run("JSON deep copy isolates nested collections and leaves global defaults alone", () =>
        {
            var defaults = JsonSerializerOptions.Default;
            var config = new SampleConfig { Items = ["original"] };
            var copy = ConfigureFileHelper.CopyObject(config);
            copy.Items.Add("copy");
            Check(!ReferenceEquals(config, copy) && config.Items.Count == 1, "Copy shares nested state.");
            Check(ReferenceEquals(defaults, JsonSerializerOptions.Default), "Configuration API replaced global JSON defaults.");
        });

        run("File write failures are observable to callers", () =>
        {
            var blockedPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "directory");
            Directory.CreateDirectory(blockedPath);
            Throws<UnauthorizedAccessException>(() => ConfigureFileHelper.SaveConfig(blockedPath, new SampleConfig()));
            Check(ConfigureFileHelper.LoadConfig<SampleConfig>(blockedPath).Value == 7 && ConfigureFileHelper.Errors.Count == 1,
                "Wrapped file creation failure did not record its fallback.");
        });

        run("Settings auto-save once after load and detach replaced or reloaded models", () =>
        {
            ConfigureFileHelper.SaveConfig(SettingsPath, new Settings { TestValue = 11 });
            var logger = new RecordingLogger<SettingsService>();
            using var service = new SettingsService(logger, SettingsPath);
            service.LoadSettingsAsync().GetAwaiter().GetResult();
            Check(service.Settings.TestValue == 11 && logger.Saves == 0, "Loading triggered an auto-save.");
            service.Settings.TestValue = 12;
            Check(logger.Saves == 1 && ReadTestValue() == 12, "Property change was not saved exactly once.");
            var old = service.Settings;
            service.LoadSettingsAsync().GetAwaiter().GetResult();
            service.LoadSettingsAsync().GetAwaiter().GetResult();
            old.TestValue = 99;
            Check(logger.Saves == 1, "Reload left the old model subscribed.");
            service.Settings.TestValue = 13;
            Check(logger.Saves == 2, "Repeated loading duplicated subscriptions.");
            old = service.Settings;
            service.Settings = new Settings();
            old.TestValue = 100;
            service.Settings.TestValue = 14;
            Check(logger.Saves == 3 && ReadTestValue() == 14, "Replacement did not transfer the subscription.");
            service.SaveSettings("explicit");
            Check(logger.Saves == 4, "Explicit save did not write settings.");
            service.Dispose();
            service.Settings.TestValue = 15;
            Check(logger.Saves == 4 && ReadTestValue() == 14, "Disposal left auto-save active.");
            Throws<ObjectDisposedException>(() => service.SaveSettings());
        });

        run("Settings auto-save logs failures while explicit save throws", () =>
        {
            var logger = new RecordingLogger<SettingsService>();
            using var service = new SettingsService(logger, ApplicationData.Current.LocalFolder.Path);
            service.LoadSettingsAsync().GetAwaiter().GetResult();
            service.Settings.TestValue = 2;
            Check(logger.Errors == 1 && service.Settings.TestValue == 2, "Auto-save failure escaped or discarded memory state.");
            Throws<UnauthorizedAccessException>(() => service.SaveSettings());
        });

        await runAsync("Production host registers settings at the UWP local folder", async () =>
        {
            Throws<InvalidOperationException>(() => IAppHost.GetRequiredService<SettingsService>());
            Check(IAppHost.TryGetService<SettingsService>() == null, "Optional access before startup must return null.");
            var app = new App();
            var view = new ViewContext();
            view.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            var stopwatch = Stopwatch.StartNew();
            while (view.Window.Content is not WindowToastHost)
            {
                Check(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "Production startup did not return to its view.");
                view.Drain();
                await Task.Delay(5);
            }

            Check(view.Window.Content is WindowToastHost && File.Exists(SettingsPath), "Production startup did not load local settings.");
            Check(IAppHost.GetRequiredService<IHostLifetime>() is UwpHostLifetime, "Host used a console lifetime.");
            var service = IAppHost.GetRequiredService<SettingsService>();
            service.Settings.TestValue = 21;
            Check(ReadTestValue() == 21, "Registered settings were not persisted.");
            await app.ExitAsync();
            Check(IAppHost.Host == null && CoreApplication.ExitCalls == 1, "Exit did not clear the host.");
        });

        await runAsync("Repeated activation and suspension reuse one started host", async () =>
        {
            var probe = new HostedProbe();
            int builds = 0;
            var app = new App(() => { builds++; return BuildHost(probe); });
            app.Launch(new LaunchActivatedEventArgs());
            var firstHost = IAppHost.Host;
            var firstWindow = Window.Current;
            Window.Current = new Window();
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            Check(Window.Current.Content is WindowToastHost && firstWindow.Content is WindowToastHost, "Activation lost one of the views.");
            File.Delete(SettingsPath);
            var suspend = app.Suspend();
            Check(suspend.SuspendingOperation.Deferral.IsComplete && File.Exists(SettingsPath), "Suspend did not save and complete its deferral.");
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreenComponent));
            Check(builds == 1 && probe.Starts == 1 && probe.Stops == 0 && ReferenceEquals(firstHost, IAppHost.Host),
                "Suspend or reactivation restarted the host.");
            await app.ExitAsync();
            Check(probe.Stops == 1 && probe.Disposed && IAppHost.Host == null, "Exit did not stop and dispose the host.");
        });

        await runAsync("Unhandled exceptions stay handled and appear in the window Toast host", async () =>
        {
            var app = new App(() => BuildHost(new HostedProbe(), configureServices: services => services.AddSingleton<DiagnosticService>()));
            var view = new ViewContext();
            Exception exception;
            try
            {
                throw new InvalidOperationException("模拟未处理异常");
            }
            catch (Exception caught)
            {
                exception = caught;
            }
            Windows.UI.Xaml.UnhandledExceptionEventArgs? startupNotice = null;

            view.Invoke(() =>
            {
                app.Launch(new LaunchActivatedEventArgs());
                startupNotice = app.RaiseUnhandledException(exception);
            });

            var stopwatch = Stopwatch.StartNew();
            WindowToastHost? host = null;
            while (host == null || host.Toasts.Messages.Count == 0)
            {
                Check(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "Unhandled exception Toast was not shown after startup.");
                view.Drain();
                host = view.Window.Content as WindowToastHost;
                if (host == null || host.Toasts.Messages.Count == 0)
                {
                    await Task.Delay(5);
                }
            }

            var startupToast = host.Toasts.Messages[0];
            var expectedNoTelemetry = $"InvalidOperationException: 模拟未处理异常{Environment.NewLine}{Environment.NewLine}你也可以前往 GitHub 创建 Bug 反馈。";
            var expectedWithTelemetry = $"InvalidOperationException: 模拟未处理异常{Environment.NewLine}{Environment.NewLine}此异常已自动上报给开发者。你也可以前往 GitHub 创建 Bug 反馈。";
            Check(startupNotice!.Handled, "The unhandled exception was not marked as handled.");
            Check(startupToast.Title == "应用发生未处理异常" &&
                startupToast.Message == expectedNoTelemetry &&
                App.BuildUnhandledExceptionMessage(exception, isTelemetryEnabled: true) == expectedWithTelemetry &&
                startupToast.Severity == Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error &&
                !startupToast.AutoClose &&
                startupToast.Content is OhMyLockScreen.Controls.UI.UnhandledExceptionToastContent,
                "The startup exception did not use the persistent error Toast contract.");
            Check(CoreApplication.ExitCalls == 0, "An unhandled exception exited the application.");

            var toastContent = (OhMyLockScreen.Controls.UI.UnhandledExceptionToastContent)startupToast.Content!;
            var previousLauncher = Windows.System.Launcher.LaunchHandler;
            try
            {
                Uri? launchedUri = null;
                Windows.System.Launcher.LaunchHandler = uri =>
                {
                    launchedUri = uri;
                    return Task.FromResult(true);
                };

                await toastContent.CreateIssueAsync();
                Check(launchedUri is not null &&
                    launchedUri.AbsoluteUri.StartsWith(DiagnosticService.BugReportTemplateBaseUrl + "&diagnostics=", StringComparison.Ordinal),
                    $"Create Issue did not launch the GitHub BugReport template URI: {launchedUri}");
                var queryParts = launchedUri!.Query.TrimStart('?').Split('&')
                    .Select(part => part.Split('=', 2))
                    .ToDictionary(pair => pair[0], pair => pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : string.Empty);
                Check(queryParts.TryGetValue("diagnostics", out var decodedDiag) &&
                    decodedDiag.Contains($"AppVersion: {App.AppVersionLong}", StringComparison.Ordinal) &&
                    queryParts.TryGetValue("stacktrace", out var decodedStack) &&
                    decodedStack == exception.ToString(),
                    "Create Issue URI did not prefill both diagnostics and stacktrace fields.");

                var truncatedUri = DiagnosticService.BuildBugReportUri(new string('x', 20000), "AppVersion: 1.0");
                Check(truncatedUri.AbsoluteUri.Length <= 7500 &&
                    Uri.UnescapeDataString(truncatedUri.Query).Contains("AppVersion: 1.0", StringComparison.Ordinal) &&
                    Uri.UnescapeDataString(truncatedUri.Query).Contains("...(truncated)", StringComparison.Ordinal),
                    "Oversized stacktrace was not safely truncated within URI length budget.");
            }
            finally
            {
                Windows.System.Launcher.LaunchHandler = previousLauncher;
            }

            Windows.ApplicationModel.DataTransfer.Clipboard.Reset();
            Task copyTask = Task.CompletedTask;
            view.Invoke(() => copyTask = toastContent.CopyDetailsAsync());
            await copyTask;
            view.Drain();
            var expectedPrefix = $"{exception}{Environment.NewLine}{Environment.NewLine}";
            Check(Windows.ApplicationModel.DataTransfer.Clipboard.LastText is { } copiedText &&
                copiedText.StartsWith(expectedPrefix, StringComparison.Ordinal) &&
                copiedText[expectedPrefix.Length..].Contains($"AppVersion: {App.AppVersionLong}", StringComparison.Ordinal) &&
                copiedText[expectedPrefix.Length..].Contains("AppCurrentMemoryUsage: ", StringComparison.Ordinal) &&
                Windows.ApplicationModel.DataTransfer.Clipboard.FlushCalls == 1,
                "Copy Details did not copy stacktrace followed by diagnostic info.");
            Check(host.Toasts.Messages.Any(toast => toast.Message == "已复制详细信息"),
                "Copy Details did not show a success toast.");

            var toastCountBeforeSecond = host.Toasts.Messages.Count;
            Windows.UI.Xaml.UnhandledExceptionEventArgs? activeNotice = null;
            view.Invoke(() => activeNotice = app.RaiseUnhandledException(new InvalidOperationException("第二个异常")));
            Check(activeNotice!.Handled && host.Toasts.Messages.Count == toastCountBeforeSecond + 1,
                "An active-window exception was not added to the Toast host.");
            await app.ExitAsync();
        });

        await runAsync("Exception Toast preserves the matching native stack for clipboard and Issue feedback without telemetry", async () =>
        {
            var app = new App(() => BuildHost(new HostedProbe(), configureServices: services => services.AddSingleton<DiagnosticService>()));
            var frames = new Sentry.SentryStackTrace
            {
                Frames =
                [
                    new Sentry.SentryStackFrame { Package = "combase.dll", ImageAddress = 0x10000000, InstructionAddress = 0x100000AB },
                    new Sentry.SentryStackFrame { Package = "Windows.UI.Xaml.dll", ImageAddress = 0x20000000, InstructionAddress = 0x20001234 }
                ]
            };
            var startupError = new InvalidOperationException("启动异常 & 测试");
            app.RaiseUnhandledException(startupError, new SentryNativeStack("winrt_origin", frames, []));
            app.Launch(new LaunchActivatedEventArgs());
            var host = (WindowToastHost)Window.Current.Content!;
            var activeError = new InvalidOperationException("布局异常");
            app.RaiseUnhandledException(activeError, new SentryNativeStack("xaml_dispatch", frames, []));
            var contents = host.Toasts.Messages.Select(message => message.Content)
                .OfType<OhMyLockScreen.Controls.UI.UnhandledExceptionToastContent>().ToList();
            Check(contents.Count == 2 && !Sentry.SentrySdk.IsEnabled, "Expected two independent local exception Toasts.");

            var launcher = Windows.System.Launcher.LaunchHandler;
            try
            {
                Uri? uri = null;
                Windows.System.Launcher.LaunchHandler = value =>
                {
                    uri = value;
                    return Task.FromResult(true);
                };
                foreach (var content in contents)
                {
                    uri = null;
                    Windows.ApplicationModel.DataTransfer.Clipboard.Reset();
                    await content.CopyDetailsAsync();
                    await content.CreateIssueAsync();
                    var copied = Windows.ApplicationModel.DataTransfer.Clipboard.LastText!;
                    var stack = Uri.UnescapeDataString(uri!.Query.Split("&stacktrace=", 2)[1]);
                    Check(copied.StartsWith($"{stack}{Environment.NewLine}{Environment.NewLine}AppVersion:", StringComparison.Ordinal) &&
                          stack.EndsWith($"Windows.UI.Xaml.dll+0x1234{Environment.NewLine}combase.dll+0xAB", StringComparison.Ordinal) &&
                          !stack.Contains("20001234") && !stack.Contains("100000AB"),
                        "Native frames must match in both outputs, newest first and without process addresses.");
                    Check((stack.StartsWith(startupError.ToString()) && stack.Contains("winrt_origin")) ||
                          (stack.StartsWith(activeError.ToString()) && stack.Contains("xaml_dispatch")),
                        "A Toast lost its stack source or reused another exception's stack.");
                }

                var nativeStack = new SentryNativeStack("xaml_dispatch", frames, []).FormatForReport();
                var longError = new Exception(new string('长', 10000));
                var limited = DiagnosticService.BuildBugReportUri(longError.ToString(), "AppVersion: 1", nativeStack);
                Check(limited.AbsoluteUri.Length <= 7500 && Uri.UnescapeDataString(limited.Query).EndsWith(nativeStack!) &&
                      DiagnosticService.FormatExceptionDetails(longError, null, nativeStack).Contains(longError.Message),
                    "Long messages must not displace native frames in the URL or truncate clipboard details.");
            }
            finally
            {
                Windows.System.Launcher.LaunchHandler = launcher;
                await app.ExitAsync();
            }
        });

        await runAsync("Desktop activation restores the system title bar and retains settings on reactivation", async () =>
        {
            TestEnvironment.SeedCompletedOobe();
            LockScreenHosting.IsHosted = () => false;
            var app = new App(() => BuildHost(new HostedProbe()));
            var titleBar = CoreApplication.GetCurrentView().TitleBar;
            titleBar.ExtendViewIntoTitleBar = true;
            app.Launch(new LaunchActivatedEventArgs());
            var root = ((WindowToastHost)Window.Current.Content!).Frame;
            Check(root.Content is SceneManagerPage, "Desktop launch did not open the scene manager.");
            Check(!titleBar.ExtendViewIntoTitleBar, "Desktop launch kept the persisted custom title bar layout.");
            var manager = root.Content;
            app.Launch(new LaunchActivatedEventArgs());
            app.Activate(new ActivatedEventArgs(ActivationKind.Other));
            Check(ReferenceEquals(root.Content, manager), "Desktop activation replaced the scene manager page.");

            Check(root.Navigate(typeof(SceneEditorPage)), "Could not navigate to the scene editor.");
            var editor = root.Content;
            app.Launch(new LaunchActivatedEventArgs());
            app.Activate(new ActivatedEventArgs(ActivationKind.Other));
            Check(ReferenceEquals(root.Content, editor), "Desktop activation replaced the current editor page.");

            Check(root.Navigate(typeof(ScenePreviewPage)), "Could not navigate to the scene preview page.");
            var preview = root.Content;
            app.Launch(new LaunchActivatedEventArgs());
            app.Activate(new ActivatedEventArgs(ActivationKind.Other));
            Check(ReferenceEquals(root.Content, preview), "Desktop activation replaced the current preview page.");

            Check(root.Navigate(typeof(ApplicationSettingsPage)), "Could not navigate to settings.");
            var settings = root.Content;

            app.Launch(new LaunchActivatedEventArgs());
            app.Activate(new ActivatedEventArgs(ActivationKind.Other));
            Check(ReferenceEquals(root.Content, settings), "Desktop activation replaced the current settings page.");

            var about = new AboutSettingsPage();
            var card = new Windows.UI.Xaml.Controls.Primitives.ButtonBase();
            var label = new TextBlock { VisualParent = card };
            var link = new Windows.UI.Xaml.Controls.Primitives.ButtonBase { VisualParent = card };
            about.TapCopyright(card, new TextBlock { VisualParent = link });
            for (var tap = 1; tap < 10; tap++)
            {
                about.TapCopyright(card, label);
                Check(ReferenceEquals(root.Content, settings), $"The Easter page opened early on tap {tap}.");
            }

            about.TapCopyright(card, card);
            Check(root.Content is EasterPage, "The tenth copyright tap did not open the Easter page.");
            var easterPage = root.Content;
            app.Launch(new LaunchActivatedEventArgs());
            Check(ReferenceEquals(root.Content, easterPage), "Desktop reactivation replaced the Easter page.");
            root.GoBack();
            Check(ReferenceEquals(root.Content, settings), "Back from the Easter page did not return to settings.");

            titleBar.ExtendViewIntoTitleBar = true;
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            Check(root.Content is MainPage, "Lock-screen activation kept the desktop settings page.");
            Check(titleBar.ExtendViewIntoTitleBar, "Lock-screen activation changed the host's title bar layout.");
            await app.ExitAsync();
        });

        run("Settings registration sorts by category and rejects duplicate IDs per host", () =>
        {
            var services = new ServiceCollection();
            services.AddSettingsPage<DebugSettingsPage>();
            services.AddSettingsPage<AboutSettingsPage>();
            services.AddSettingsPage<GeneralSettingsPage>();
            Throws<ArgumentException>(() => services.AddSettingsPage<GeneralSettingsPage>());
            using var host = services.BuildServiceProvider();
            var registry = host.GetRequiredService<SettingsPageRegistry>();
            Check(registry.Pages.Select(page => page.Info.Id).SequenceEqual(["general", "about", "debug"]),
                "Settings registration did not sort by category.");
            Check(registry.Find("general")?.PageType == typeof(GeneralSettingsPage),
                "General settings did not resolve to its Frame page type.");
            Check(registry.Find("debug")?.PageType == typeof(DebugSettingsPage),
                "Debug settings did not resolve to its Frame page type.");

            using var secondHost = new ServiceCollection().AddSettingsPage<AboutSettingsPage>().BuildServiceProvider();
            Check(secondHost.GetRequiredService<SettingsPageRegistry>().Pages.Count == 1,
                "Page metadata leaked between hosts.");
        });

        await runAsync("DebugSettingsPage crash helpers and AboutSettingsPage debug unlock flow behave as expected", async () =>
        {
            var settingsPath = Path.Combine(Path.GetTempPath(), $"omls-debug-settings-{Guid.NewGuid():N}.json");
            using var host = new HostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddLogging();
                    services.AddSingleton(provider =>
                        new SettingsService(provider.GetRequiredService<ILogger<SettingsService>>(), settingsPath));
                })
                .Build();
            IAppHost.Host = host;
            try
            {
                var settings = host.Services.GetRequiredService<SettingsService>().Settings;
                Check(!settings.IsDebugOptionsEnabled, "IsDebugOptionsEnabled should default to false.");

                var window = new Window();
                Window.Current = window;
                var toastHost = new WindowToastHost(window, new Frame());
                window.Content = toastHost;

                var about = new AboutSettingsPage();
                toastHost.Children.Add(about);
                about.Load();

                // Release confirmation rejects wrong phrase.
                about.EnableDebugDialog.ShowHandler = () =>
                {
                    about.DebugConfirmTextBox.Text = "wrong";
                    return Task.FromResult(ContentDialogResult.Primary);
                };
                for (var i = 0; i < 10; i++)
                {
                    await about.TapDebugEntryAsync(requireConfirmation: true);
                }

                Check(!settings.IsDebugOptionsEnabled, "Wrong confirmation text should not enable debug options.");
                Check(about.EnableDebugDialog.ShowCalls == 1, "Release confirmation dialog should open on the 10th tap.");

                // Release confirmation accepts exact phrase.
                about.EnableDebugDialog.ShowHandler = () =>
                {
                    about.DebugConfirmTextBox.Text =
                        "我已知晓并同意，开发者不对以非开发用途使用此页面功能造成的任何后果负责，也不接受以非开发用途使用此页面功能产生的 Bug 的反馈";
                    return Task.FromResult(ContentDialogResult.Primary);
                };
                for (var i = 0; i < 10; i++)
                {
                    await about.TapDebugEntryAsync(requireConfirmation: true);
                }

                Check(settings.IsDebugOptionsEnabled, "Exact confirmation phrase should enable debug options.");

                // Turning off and unlocking via 3 warning-text taps shortcut.
                settings.IsDebugOptionsEnabled = false;
                about.EnableDebugDialog.ShowHandler = () =>
                {
                    about.TapDebugWarningText();
                    about.TapDebugWarningText();
                    about.TapDebugWarningText();
                    return Task.FromResult(ContentDialogResult.Primary);
                };
                for (var i = 0; i < 10; i++)
                {
                    await about.TapDebugEntryAsync(requireConfirmation: true);
                }

                Check(settings.IsDebugOptionsEnabled, "Three warning-text taps should allow enabling debug options.");

                // Debug build skips confirmation dialog.
                settings.IsDebugOptionsEnabled = false;
                var callsBeforeDebugUnlock = about.EnableDebugDialog.ShowCalls;
                for (var i = 0; i < 10; i++)
                {
                    await about.TapDebugEntryAsync(requireConfirmation: false);
                }

                Check(settings.IsDebugOptionsEnabled, "Debug unlock without confirmation should enable debug options.");
                Check(about.EnableDebugDialog.ShowCalls == callsBeforeDebugUnlock,
                    "Debug unlock without confirmation should not show confirmation dialog.");

                var debugPage = new DebugSettingsPage();
                Check(ReferenceEquals(debugPage.Settings, settings), "DebugSettingsPage should bind to host Settings.");
                var application = new Application();
                var target = debugPage.LayoutCycleTarget;
                debugPage.ClickLayoutCycle();
                Check(target.Width == 20, "Layout probe did not start.");
                target.Resize(20, 1);
                Check(target.Width == 10, "Layout probe did not invalidate its own width.");
                var error = application.RaiseUnhandledException(new Exception("Simulated layout cycle"));
                target.Resize(10, 1);
                Check(!error.Handled && target.Width == 10, "Layout probe swallowed the error or kept resizing.");
                debugPage.ClickLayoutCycle();
                target.Unload();
                target.Resize(20, 1);
                Check(target.Width == 20, "Layout probe kept resizing after navigation.");
                Throws<Exception>(DebugSettingsPage.TriggerCrash);
                var faultedTask = DebugSettingsPage.TriggerTaskCrash();
                var caughtTaskCrash = false;
                try
                {
                    await faultedTask;
                }
                catch (Exception ex) when (ex.Message == "Crash test.")
                {
                    caughtTaskCrash = true;
                }

                Check(caughtTaskCrash, "TriggerTaskCrash did not throw expected crash test exception.");
            }
            finally
            {
                IAppHost.Host = null;
                if (File.Exists(settingsPath))
                {
                    File.Delete(settingsPath);
                }

                var backupPath = settingsPath + ".bak";
                if (File.Exists(backupPath))
                {
                    File.Delete(backupPath);
                }
            }
        });

        run("Settings registration reads independent title width and visibility markers", () =>
        {
            using var host = new ServiceCollection()
                .AddSettingsPage<GeneralSettingsPage>()
                .AddSettingsPage<WideTitleSettingsPage>()
                .AddSettingsPage<HiddenTitleSettingsPage>()
                .BuildServiceProvider();
            var registry = host.GetRequiredService<SettingsPageRegistry>();
            Check(registry.Find(typeof(GeneralSettingsPage))?.Info is { UseFullWidth: false, HidePageTitle: false },
                "Unmarked pages did not keep the default title layout.");
            Check(registry.Find(typeof(WideTitleSettingsPage))?.Info is { UseFullWidth: true, HidePageTitle: false },
                "FullWidthPage did not apply independently.");
            Check(registry.Find(typeof(HiddenTitleSettingsPage))?.Info is { UseFullWidth: false, HidePageTitle: true },
                "HidePageTitle did not apply independently.");
        });

        await runAsync("Delayed startup shares one task and returns to each owning view", async () =>
        {
            TestEnvironment.SeedCompletedOobe();
            var probe = new HostedProbe { StartGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            var app = new App(() => BuildHost(probe));
            LockScreenHosting.IsHosted = () => false;
            var firstView = new ViewContext();
            var secondView = new ViewContext();
            firstView.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            firstView.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen)));
            secondView.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreenComponent)));
            firstView.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.Other)));
            Check(firstView.Window.Content == null &&
                secondView.Window.Content is OhMyLockScreen.Controls.UI.LockScreenLoadingOverlay { IsLoading: true } &&
                probe.Starts == 1,
                "Views did not keep desktop blank and lock screen on the startup loading overlay before shared startup completed.");
            Check(app.Suspend().SuspendingOperation.Deferral.IsComplete, "Suspension waited for hosted startup.");
            probe.StartGate.SetResult();
            // Each completed stage of Host.StartAsync may post another UI continuation.
            // Pump both views as real UI event loops do, until activation is complete.
            var stopwatch = Stopwatch.StartNew();
            while (firstView.Window.Content is not WindowToastHost || secondView.Window.Content is not WindowToastHost)
            {
                Check(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "Activation did not return to its UI context.");
                firstView.Drain();
                secondView.Drain();
                await Task.Delay(10);
            }
            Check(firstView.Window.Content is WindowToastHost && secondView.Window.Content is WindowToastHost, "An asynchronous activation lost its view.");
            Check(firstView.Window.Content is WindowToastHost { Frame.Content: SceneManagerPage } &&
                secondView.Window.Content is WindowToastHost { Frame.Content: MainPage },
                "Delayed startup lost the latest activation kind or shared it across views.");
            await app.ExitAsync();
        });

        await runAsync("Lock-screen lifecycle shows white bottom-right ProgressRing until the scene loads", async () =>
        {
            var probe = new HostedProbe { StartGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            var app = new App(() => BuildHost(probe, configureServices: services =>
            {
                services.AddSingleton(provider => new SceneService(
                    provider.GetRequiredService<SettingsService>(),
                    provider.GetRequiredService<ILogger<SceneService>>(),
                    ApplicationData.Current.LocalFolder.Path));
                services.AddSingleton<ISceneService>(provider => provider.GetRequiredService<SceneService>());
            }));

            LockScreenHosting.IsHosted = () => false;
            var desktopView = new ViewContext();
            desktopView.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            Check(desktopView.Window.Content == null, "Desktop startup unexpectedly showed a lock-screen loading overlay.");

            var lockView = new ViewContext();
            lockView.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen)));
            Check(lockView.Window.Content is OhMyLockScreen.Controls.UI.LockScreenLoadingOverlay startupOverlay &&
                startupOverlay.IsLoading &&
                startupOverlay.LoadingProgressRing.HorizontalAlignment == HorizontalAlignment.Right &&
                startupOverlay.LoadingProgressRing.VerticalAlignment == VerticalAlignment.Bottom &&
                startupOverlay.LoadingProgressRing.Foreground is Windows.UI.Xaml.Media.SolidColorBrush { Color: var color } &&
                color == Windows.UI.Colors.White &&
                double.IsNaN(startupOverlay.LoadingProgressRing.Width) &&
                double.IsNaN(startupOverlay.LoadingProgressRing.Height),
                "Lock-screen startup did not show a default-sized white ProgressRing in the bottom-right corner.");
            var initialOverlay = (OhMyLockScreen.Controls.UI.LockScreenLoadingOverlay)lockView.Window.Content!;
            Check(initialOverlay.OverlayRoot.Opacity == 0 &&
                initialOverlay.OverlayRoot.Children.Count == 2 &&
                ReferenceEquals(initialOverlay.OverlayRoot.Children[0], initialOverlay.ShadowScrim) &&
                ReferenceEquals(initialOverlay.OverlayRoot.Children[1], initialOverlay.LoadingProgressRing),
                "LockScreenLoadingOverlay did not place the shadow scrim behind the ProgressRing inside OverlayRoot starting at opacity 0.");

            lockView.Invoke(initialOverlay.Load);
            var enterStoryboard = Storyboard.LastCreated!;
            var enterAnimation = (DoubleAnimationUsingKeyFrames)enterStoryboard.Children.Single();
            var enterSpline = (SplineDoubleKeyFrame)enterAnimation.KeyFrames[1];
            Check(enterStoryboard.IsRunning &&
                enterAnimation.Duration.TimeSpan == TimeSpan.FromMilliseconds(167) &&
                enterSpline.KeySpline.ControlPoint1 == new Windows.Foundation.Point(0, 0) &&
                enterSpline.KeySpline.ControlPoint2 == new Windows.Foundation.Point(0, 1),
                "LockScreenLoadingOverlay entrance did not use a 167ms Fluent decelerate animation.");
            enterStoryboard.Advance(TimeSpan.FromMilliseconds(167));
            Check(initialOverlay.OverlayRoot.Opacity == 1 && !enterStoryboard.IsRunning && enterStoryboard.CompletedSubscribers == 0,
                "LockScreenLoadingOverlay entrance did not settle at opacity 1 and release its handler.");

            probe.StartGate.SetResult();
            var stopwatch = Stopwatch.StartNew();
            while (lockView.Window.Content is not WindowToastHost || desktopView.Window.Content is not WindowToastHost)
            {
                Check(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "Lock-screen startup did not finish.");
                lockView.Drain();
                desktopView.Drain();
                await Task.Delay(10);
            }

            Check(!initialOverlay.IsLoading, "Startup loading overlay was not stopped after host initialization completed.");
            var lockHost = (WindowToastHost)lockView.Window.Content!;
            Check(lockHost.Frame.ContentTransitions == null &&
                lockHost.Frame.LastNavigationTransitionInfo is SuppressNavigationTransitionInfo &&
                lockHost.Background == null,
                "Lock-screen Frame did not suppress NavigationThemeTransition or keep WindowToastHost transparent.");
            var lockPage = (MainPage)lockHost.Frame.Content!;
            Check(lockPage.RootScenePresenter.Scene == null &&
                lockPage.RootScenePresenter.SceneRootElement.Opacity == 0 &&
                lockPage.LoadingOverlay.IsLoading &&
                lockPage.LoadingOverlay.OverlayRoot.Opacity == 1,
                "MainPage did not keep SceneRoot transparent or preserve handoff opacity before the scene loaded.");

            Storyboard.LastCreated = null;
            lockView.Invoke(lockPage.LoadingOverlay.Load);
            Check(Storyboard.LastCreated == null && lockPage.LoadingOverlay.OverlayRoot.Opacity == 1,
                "MainPage replayed the entrance fade after receiving an already-visible handoff overlay.");

            lockView.Invoke(lockPage.Load);
            Check(lockPage.RootScenePresenter.Scene != null && lockPage.LoadingOverlay.IsLoading,
                "MainPage hid the loading ProgressRing before the scene layout pass completed.");

            lockView.Drain();
            Check(lockPage.RootScenePresenter.SceneRootElement.Opacity == 1,
                "MainPage did not start fading in SceneRoot after layout and background readiness.");
            var exitStoryboard = Storyboard.LastCreated!;
            var exitAnimation = (DoubleAnimationUsingKeyFrames)exitStoryboard.Children.Single();
            var exitSpline = (SplineDoubleKeyFrame)exitAnimation.KeyFrames[1];
            Check(exitStoryboard.IsRunning &&
                lockPage.LoadingOverlay.IsHiding &&
                lockPage.LoadingOverlay.Visibility == Visibility.Visible &&
                exitAnimation.Duration.TimeSpan == TimeSpan.FromMilliseconds(167) &&
                exitSpline.KeySpline.ControlPoint1 == new Windows.Foundation.Point(1, 0) &&
                exitSpline.KeySpline.ControlPoint2 == new Windows.Foundation.Point(1, 1),
                "MainPage exit did not use a 167ms Fluent accelerate animation.");

            exitStoryboard.Advance(TimeSpan.FromMilliseconds(166));
            Check(lockPage.LoadingOverlay.Visibility == Visibility.Visible && lockPage.LoadingOverlay.LoadingProgressRing.IsActive,
                "MainPage collapsed the loading overlay before the 167ms exit animation completed.");

            exitStoryboard.Advance(TimeSpan.FromMilliseconds(1));
            Check(!lockPage.LoadingOverlay.IsLoading &&
                !lockPage.LoadingOverlay.IsHiding &&
                lockPage.LoadingOverlay.OverlayRoot.Opacity == 0 &&
                lockPage.LoadingOverlay.Visibility == Visibility.Collapsed &&
                !lockPage.LoadingOverlay.LoadingProgressRing.IsActive &&
                exitStoryboard.CompletedSubscribers == 0,
                "MainPage did not hide the loading ProgressRing and scrim cleanly after the 167ms exit animation.");

            await app.ExitAsync();
        });

        await runAsync("Cold-start lock screen shows loading before host creation and runs host and scene initialization on the UI thread", async () =>
        {
            var probe = new HostedProbe();
            var hostFactoryCalls = 0;
            var hostFactoryRanOnUiThread = false;
            var lockView = new ViewContext(useSynchronizationContext: false);
            lockView.Window.EnforceThreadAccess = true;
            UiThreadEnforcedSceneService? guardedScenes = null;

            var app = new App(() =>
            {
                hostFactoryCalls++;
                hostFactoryRanOnUiThread = lockView.Window.Dispatcher.HasThreadAccess;
                return BuildHost(probe, configureServices: services =>
                {
                    services.AddSingleton(provider => new SceneService(
                        provider.GetRequiredService<SettingsService>(),
                        provider.GetRequiredService<ILogger<SceneService>>(),
                        ApplicationData.Current.LocalFolder.Path));
                    services.AddSingleton<ISceneService>(provider =>
                        guardedScenes = new UiThreadEnforcedSceneService(
                            provider.GetRequiredService<SceneService>(),
                            lockView.Window.Dispatcher));
                });
            }, deferStartupUntilLoadingOverlayRendered: true);

            LockScreenHosting.IsHosted = () => true;
            lockView.Invoke(() =>
            {
                app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
                Check(hostFactoryCalls == 0,
                    "Cold-start lock screen started synchronous host creation before yielding to display the loading overlay.");
                Check(lockView.Window.Content is OhMyLockScreen.Controls.UI.LockScreenLoadingOverlay { IsLoading: true },
                    "Cold-start lock screen did not immediately show the startup loading overlay before host construction.");
                var startupOverlay = (OhMyLockScreen.Controls.UI.LockScreenLoadingOverlay)lockView.Window.Content!;
                startupOverlay.Load();
                Storyboard.LastCreated!.Advance(TimeSpan.FromMilliseconds(167));
            });

            var stopwatch = Stopwatch.StartNew();
            while (true)
            {
                var ready = false;
                lockView.Invoke(() => ready = lockView.Window.Content is WindowToastHost);
                if (ready)
                {
                    break;
                }

                Check(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "Lock-screen cold start timed out.");
                lockView.Drain();
                await Task.Delay(5);
            }

            MainPage lockPage = null!;
            lockView.Invoke(() =>
            {
                var toastHost = (WindowToastHost)lockView.Window.Content!;
                lockPage = (MainPage)toastHost.Frame.Content!;
            });
            Check(hostFactoryCalls == 1 && hostFactoryRanOnUiThread,
                "Cold-start host factory did not run on the UI thread after presenting the loading overlay.");
            Check(guardedScenes is { InitializeCalls: 1, WrongThreadCalls: 0 },
                "ISceneService.Initialize did not run exactly once on the UI thread during lock-screen startup.");

            var activeSceneId = guardedScenes!.ActiveSceneId;
            lockView.Invoke(lockPage.Load);
            Check(guardedScenes.ReloadCalls == 0 &&
                guardedScenes.LoadCalls == 1 &&
                guardedScenes.WrongThreadCalls == 0 &&
                lockPage.RootScenePresenter.Scene?.SceneId == activeSceneId,
                "Cold-start MainPage did not load the active scene on the UI thread without calling redundant Reload.");
            Check(lockPage.LoadingOverlay.IsLoading,
                "MainPage hid the loading ProgressRing before scene layout completed.");

            lockView.Drain();
            Check(lockPage.LoadingOverlay.IsHiding, "MainPage did not start the exit animation after scene layout.");
            Storyboard.LastCreated!.Advance(TimeSpan.FromMilliseconds(167));
            Check(!lockPage.LoadingOverlay.IsLoading && lockView.Window.WrongThreadContentAccesses == 0,
                "MainPage did not hide the loading ProgressRing cleanly on its UI dispatcher.");

            await app.ExitAsync();
        });

        await runAsync("Cold-start desktop launch runs host and scene initialization directly on the UI thread", async () =>
        {
            TestEnvironment.SeedCompletedOobe();
            var probe = new HostedProbe();
            var desktopView = new ViewContext(useSynchronizationContext: false);
            desktopView.Window.EnforceThreadAccess = true;
            var hostFactoryRanOnUiThread = false;
            UiThreadEnforcedSceneService? guardedScenes = null;

            var app = new App(() =>
            {
                hostFactoryRanOnUiThread = desktopView.Window.Dispatcher.HasThreadAccess;
                return BuildHost(probe, configureServices: services =>
                {
                    services.AddSingleton(provider => new SceneService(
                        provider.GetRequiredService<SettingsService>(),
                        provider.GetRequiredService<ILogger<SceneService>>(),
                        ApplicationData.Current.LocalFolder.Path));
                    services.AddSingleton<ISceneService>(provider =>
                        guardedScenes = new UiThreadEnforcedSceneService(
                            provider.GetRequiredService<SceneService>(),
                            desktopView.Window.Dispatcher));
                });
            }, deferStartupUntilLoadingOverlayRendered: true);

            LockScreenHosting.IsHosted = () => false;
            desktopView.Invoke(() =>
            {
                app.Launch(new LaunchActivatedEventArgs());
                Check(desktopView.Window.Content is WindowToastHost { Frame.Content: SceneManagerPage },
                    "Desktop cold start did not initialize the host directly on the UI thread and open SceneManagerPage.");
            });

            Check(hostFactoryRanOnUiThread, "Desktop host factory did not run on the UI thread.");
            Check(guardedScenes is { InitializeCalls: 1, WrongThreadCalls: 0 } &&
                guardedScenes.ActiveSceneId != Guid.Empty &&
                desktopView.Window.WrongThreadContentAccesses == 0,
                "Desktop cold start failed to initialize scenes safely on the UI thread.");

            await app.ExitAsync();
        });

        await runAsync("Activation without a synchronization context dispatches each window and preserves its latest role", async () =>
        {
            TestEnvironment.SeedCompletedOobe();
            var probe = new HostedProbe { StartGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            var builds = 0;
            var app = new App(() => { builds++; return BuildHost(probe); });
            LockScreenHosting.IsHosted = () => false;
            var first = new ViewContext(useSynchronizationContext: false);
            var second = new ViewContext(useSynchronizationContext: false);
            first.Window.EnforceThreadAccess = true;
            second.Window.EnforceThreadAccess = true;
            first.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            first.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen)));
            second.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreenComponent)));
            probe.StartGate.SetResult();
            await WaitForDispatchAsync(first.Window.Dispatcher);
            await WaitForDispatchAsync(second.Window.Dispatcher);
            first.Invoke(() => Check(first.Window.Content is OhMyLockScreen.Controls.UI.LockScreenLoadingOverlay,
                "A continuation accessed the first window before dispatch."));
            second.Invoke(() => Check(second.Window.Content is OhMyLockScreen.Controls.UI.LockScreenLoadingOverlay,
                "A continuation accessed the second window before dispatch."));

            // A newer activation can arrive while older continuations are queued.
            first.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.Other)));
            first.Drain();
            first.Invoke(() => Check(first.Window.Content is WindowToastHost { Frame.Content: SceneManagerPage },
                "A stale queued activation replaced the latest page role."));
            second.Invoke(() => Check(second.Window.Content is OhMyLockScreen.Controls.UI.LockScreenLoadingOverlay,
                "The first view drained another view's activation."));
            second.Drain();
            second.Invoke(() => Check(second.Window.Content is WindowToastHost { Frame.Content: MainPage },
                "The lock-screen view did not receive its own page."));
            Check(first.Window.WrongThreadContentAccesses == 0 && second.Window.WrongThreadContentAccesses == 0,
                "Window.Content was accessed outside its owning UI view.");
            Check(builds == 1 && probe.Starts == 1, "Views stopped sharing one initialized host.");
            await app.ExitAsync();
        });

        await runAsync("Closing a view while activation is queued skips its page without blocking another view", async () =>
        {
            var probe = new HostedProbe { StartGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            var app = new App(() => BuildHost(probe));
            var closed = new ViewContext(useSynchronizationContext: false);
            var active = new ViewContext(useSynchronizationContext: false);
            closed.Window.EnforceThreadAccess = true;
            active.Window.EnforceThreadAccess = true;
            closed.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen)));
            active.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen)));
            probe.StartGate.SetResult();
            await WaitForDispatchAsync(closed.Window.Dispatcher);
            await WaitForDispatchAsync(active.Window.Dispatcher);
            closed.Invoke(closed.Window.Close);
            closed.Drain();
            active.Drain();
            closed.Invoke(() => Check(closed.Window.Content is not WindowToastHost &&
                (closed.Window.Content is not OhMyLockScreen.Controls.UI.LockScreenLoadingOverlay overlay || !overlay.IsLoading),
                "A queued callback created a page or left loading active after window closure."));
            active.Invoke(() => Check(active.Window.Content is WindowToastHost { Frame.Content: MainPage },
                "Closing another view suppressed the active lock-screen window."));
            Check(CoreApplication.ExitCalls == 0, "Closing one of two lock windows exited the app.");

            active.Window.ContentAccessException = new InvalidOperationException("The window is already closed.");
            active.Invoke(active.Window.Close);
            Check(CoreApplication.ExitCalls == 1 && probe.Stops == 0,
                "Losing the last lock window did not exit immediately.");
            active.Invoke(active.Window.Close);
            await app.ExitAsync();
            Check(CoreApplication.ExitCalls == 1, "Repeated close or shutdown requested another exit.");
        });

        await runAsync("Exit after activation dispatch suppresses queued page creation", async () =>
        {
            var probe = new HostedProbe { StartGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            var app = new App(() => BuildHost(probe));
            var view = new ViewContext(useSynchronizationContext: false);
            view.Window.EnforceThreadAccess = true;
            view.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen)));
            probe.StartGate.SetResult();
            await WaitForDispatchAsync(view.Window.Dispatcher);
            await app.ExitAsync();
            view.Drain();
            view.Invoke(() => Check(view.Window.Content == null, "A queued activation displayed a page after application exit."));
            Check(probe.Disposed && CoreApplication.ExitCalls == 1, "Queued activation prevented host cleanup.");
        });

        run("Page display failures are logged and do not escape async activation", () =>
        {
            var logger = new RecordingLogger<App>();
            var app = new App(() => BuildHost(new HostedProbe(), appLogger: logger));
            var window = Window.Current;
            window.ContentAccessException = new System.Runtime.InteropServices.COMException("Simulated window failure.");
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            Check(logger.Errors == 1, "Page display failure escaped or was not logged.");
            window.ContentAccessException = null;
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            Check(window.Content is WindowToastHost { Frame.Content: MainPage }, "Activation did not recover after a display failure.");
        });

        await runAsync("Exit during startup waits for cleanup without showing a page", async () =>
        {
            var probe = new HostedProbe { StartGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            var app = new App(() => BuildHost(probe));
            var window = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            var exit = app.ExitAsync();
            Check(!exit.IsCompleted && window.Content is OhMyLockScreen.Controls.UI.LockScreenLoadingOverlay { IsLoading: true },
                "Exit ignored pending startup or did not show startup loading indicator.");
            probe.StartGate.SetResult();
            await exit;
            Window.Current = window;
            window.Dispatcher.Drain();
            Check(window.Content == null && probe.Stops == 1 && probe.Disposed && CoreApplication.ExitCalls == 1,
                "Startup displayed a page or leaked the host after exit began.");
        });

        await runAsync("Animated exit cleans the page and merges overlapping shutdown requests", async () =>
        {
            var probe = new HostedProbe { StopGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            var app = new App(() => BuildHost(probe));
            app.Launch(new LaunchActivatedEventArgs());
            var page = (MainPage)((WindowToastHost)Window.Current.Content!).Frame.Content!;
            page.RootScenePresenter.ActualHeight = 720;
            page.Load();
            page.ReleasePointer(page.PressPointer(PointerDeviceType.Mouse).Pointer);
            Window.Current.Close();
            Check(probe.Stops == 0 && CoreApplication.ExitCalls == 0, "Shutdown started before the animation finished.");
            Storyboard.LastCreated!.Advance(TimeSpan.FromMilliseconds(300));
            var firstExit = app.ExitAsync();
            var secondExit = app.ExitAsync();
            Check(ReferenceEquals(firstExit, secondExit) && probe.Stops == 1 && !firstExit.IsCompleted, "Shutdown was not coalesced.");
            Check(page.KeySubscribers == 0 && page.PointerSubscribers == 0 &&
                Window.Current.CoreWindow.KeySubscribers == 0 &&
                Window.Current.CoreWindow.PointerSubscribers == 0 &&
                Window.Current.CoreWindow.Dispatcher.AcceleratorSubscribers == 0,
                "Page tracking continued while shutdown was pending.");
            Check(page.RootScenePresenter.LayersLayerElement.Opacity == 0 &&
                page.RootScenePresenter.LayersTranslation.Y == -180,
                "Shutdown restored the scene layers after the unlock animation.");
            probe.StopGate.SetResult();
            await firstExit;
            Check(CoreApplication.ExitCalls == 1 && probe.Disposed, "Overlapping exit requests exited more than once.");
        });

        await runAsync("Suspend and exit tolerate settings write failures", async () =>
        {
            var probe = new HostedProbe();
            var logger = new RecordingLogger<SettingsService>();
            var app = new App(() => BuildHost(probe, ApplicationData.Current.LocalFolder.Path, logger));
            app.Launch(new LaunchActivatedEventArgs());
            Check(app.Suspend().SuspendingOperation.Deferral.IsComplete, "Save failure leaked the suspension deferral.");
            await app.ExitAsync();
            Check(probe.Stops == 1 && probe.Disposed && CoreApplication.ExitCalls == 1, "Save failure prevented orderly exit.");
        });

        await runAsync("Hosted stop failure still disposes and exits", async () =>
        {
            var probe = new HostedProbe { ThrowOnStop = true };
            var app = new App(() => BuildHost(probe));
            app.Launch(new LaunchActivatedEventArgs());
            await app.ExitAsync();
            Check(probe.Stops == 1 && probe.Disposed && CoreApplication.ExitCalls == 1 && IAppHost.Host == null,
                "Stop failure prevented disposal or exit.");
        });

        await runAsync("Uncooperative hosted shutdown is bounded to five seconds", async () =>
        {
            var probe = new HostedProbe { StopGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            var app = new App(() => BuildHost(probe));
            app.Launch(new LaunchActivatedEventArgs());
            var stopwatch = Stopwatch.StartNew();
            await app.ExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            Check(stopwatch.Elapsed >= TimeSpan.FromSeconds(4.5) && probe.Disposed && CoreApplication.ExitCalls == 1,
                "Stop timeout failed to release the host and exit.");
            probe.StopGate.SetResult();
        });

        await runAsync("Failed startup logs the error, releases the host, and completes suspension deferrals", async () =>
        {
            var probe = new HostedProbe { ThrowOnStart = true };
            var logger = new RecordingLogger<App>();
            var app = new App(() => BuildHost(probe, appLogger: logger));
            app.Launch(new LaunchActivatedEventArgs());
            Check(logger.Errors == 1, "Startup failure was not logged before the host was disposed.");
            Check(Window.Current.Content == null && probe.Disposed && IAppHost.Host == null, "Startup failure leaked a host or showed an uninitialized page.");
            Check(app.Suspend().SuspendingOperation.Deferral.IsComplete, "Failed startup leaked a deferral.");
            await app.ExitAsync();
            Check(CoreApplication.ExitCalls == 1, "Failed startup blocked Exit.");
        });

        run("Sentry configuration enforces privacy, release/environment defaults, and coordinate scrubbing", () =>
        {
            var previousEnv = Environment.GetEnvironmentVariable("SENTRY_ENVIRONMENT");
            var previousRelease = Environment.GetEnvironmentVariable("SENTRY_RELEASE");
            try
            {
                Environment.SetEnvironmentVariable("SENTRY_ENVIRONMENT", null);
                Environment.SetEnvironmentVariable("SENTRY_RELEASE", null);

                var options = new Sentry.Extensions.Hosting.SentryGenericHostOptions();
                App.ConfigureSentry(options, "https://public@example.ingest.sentry.io/1");

                Check(!options.SendDefaultPii, "Sentry must not enable SendDefaultPii by default.");
                Check(options.IsGlobalModeEnabled, "Sentry must enable global mode for a client app.");
                Check(options.AutoSessionTracking, "Sentry must enable auto session tracking.");
                Check(options.EnableLogs, "Sentry must enable structured logs.");
                Check(options.AttachStacktrace, "Sentry must attach stack traces.");
                Check(options.InitCacheFlushTimeout == TimeSpan.Zero, "Sentry startup must not block on cache flush.");
#if DEBUG
                Check(options.TracesSampleRate == 1.0 && options.Environment == "development",
                    "Debug Sentry options did not use full sampling and development environment.");
#else
                Check(options.TracesSampleRate == 0.1 && options.Environment == "production",
                    "Release Sentry options did not use production sampling and environment.");
#endif
                Check(options.Release is { } release && release.StartsWith("ohmylockscreen@", StringComparison.Ordinal),
                    "Sentry release did not use the app prefix.");
                Check(options.CacheDirectoryPath == Path.Combine(ApplicationData.Current.LocalFolder.Path, "SentryCache"),
                    "Sentry cache path did not target LocalFolder/SentryCache.");

                var cleanBreadcrumb = new Sentry.Breadcrumb(
                    "plain-message",
                    "log",
                    new Dictionary<string, string> { ["city"] = "Beijing" },
                    "Test",
                    Sentry.BreadcrumbLevel.Info);
                Check(ReferenceEquals(cleanBreadcrumb, App.ScrubSentryBreadcrumb(cleanBreadcrumb)),
                    "Breadcrumb without coordinates was needlessly reallocated.");

                var dirtyBreadcrumb = new Sentry.Breadcrumb(
                    "weather latitude=39.9&longitude=116.4",
                    "http",
                    new Dictionary<string, string>
                    {
                        ["url"] = "https://weather.example/?latitude=-1.5&longitude=+2.5",
                        ["safe"] = "ok"
                    },
                    "Http",
                    Sentry.BreadcrumbLevel.Warning);
                var scope = new Sentry.Scope(options);
                scope.AddBreadcrumb(dirtyBreadcrumb);
                var recordedBreadcrumb = scope.Breadcrumbs.Single();
                Check(recordedBreadcrumb.Message == "weather latitude=***&longitude=***" &&
                    recordedBreadcrumb.Data!["url"] == "https://weather.example/?latitude=***&longitude=***" &&
                    recordedBreadcrumb.Data["safe"] == "ok",
                    "BeforeBreadcrumb did not redact coordinates while preserving safe metadata.");

                const string privatePath = @"C:\Users\Sample Resident\AppData\Local\Packages\Example\LocalState\scene.json";
                const string redirectedPath = @"D:\WpSystem\S-1-5-21-99999\AppData\Local\test.json";
                scope.AddBreadcrumb(new Sentry.Breadcrumb("Opening " + privatePath, "log",
                    new Dictionary<string, string> { ["path"] = redirectedPath }, "Test", Sentry.BreadcrumbLevel.Info));

                var transport = new RecordingSentryTransport();
                options.Transport = transport;
                options.CacheDirectoryPath = null;
                using var client = new Sentry.SentryClient(options);
                var dirtyEvent = new Sentry.SentryEvent
                {
                    Message = new Sentry.SentryMessage
                    {
                        Message = "raw latitude=39.9",
                        Formatted = "formatted longitude=116.4 " + privatePath,
                        Params = [redirectedPath, "latitude=-12.3"]
                    },
                    SentryExceptions =
                    [
                        new Sentry.Protocol.SentryException
                        {
                            Type = "TestException",
                            Value = "failed at latitude=-12.3&longitude=+45.6 " + privatePath,
                            Stacktrace = new Sentry.SentryStackTrace
                            {
                                Frames = [new Sentry.SentryStackFrame { FileName = "C:/Users/Sample Resident/Source.cs" }]
                            }
                        }
                    ]
                };
                dirtyEvent.SetTag("Path", privatePath);
                dirtyEvent.SetExtra("location", redirectedPath);
                App.UpdateSentryLifetimeTag(isLockScreen: false);
                client.CaptureEvent(dirtyEvent, scope);
                client.FlushAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();

                var payload = transport.Payloads.FirstOrDefault(p => p.Contains("TestException", StringComparison.Ordinal));
                Check(payload is not null && !payload.Contains("Sample Resident") && !payload.Contains("S-1-5-21-99999")
                    && payload.Contains("scene.json") && payload.Contains("Source.cs"),
                    "A user profile path reached the Sentry transport or the diagnostic filename was lost.");
                Check(payload is not null &&
                    !payload.Contains("latitude=39.9", StringComparison.Ordinal) &&
                    !payload.Contains("longitude=116.4", StringComparison.Ordinal) &&
                    !payload.Contains("latitude=-12.3", StringComparison.Ordinal) &&
                    !payload.Contains("longitude=+45.6", StringComparison.Ordinal) &&
                    payload.Contains("latitude=***", StringComparison.Ordinal) &&
                    payload.Contains("longitude=***", StringComparison.Ordinal) &&
                    payload.Contains("\"lifetime\":\"editor\"", StringComparison.Ordinal),
                    "BeforeSend did not redact coordinates or attach editor lifetime tag in event payload.");

                var unhandledEx = new InvalidOperationException("SimulatedUnhandledError");
                App.MarkUnhandledExceptionForSentry(unhandledEx);
                Check(App.IsMarkedUnhandledException(unhandledEx),
                    "MarkUnhandledExceptionForSentry did not mark the exception.");
                Check(App.ShouldFilterSentryLogEntry("OhMyLockScreen.App", LogLevel.Critical, default, unhandledEx),
                    "Sentry logger filter did not suppress duplicate capture for marked unhandled exceptions.");
                var normalEx = new InvalidOperationException("NormalLoggedError");
                Check(!App.ShouldFilterSentryLogEntry("OhMyLockScreen.App", LogLevel.Error, default, normalEx),
                    "Sentry logger filter suppressed an ordinary logged exception.");

                App.UpdateSentryLifetimeTag(isLockScreen: true);
                client.CaptureException(unhandledEx);
                client.FlushAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();

                var unhandledPayload = transport.Payloads.LastOrDefault(
                    p => p.Contains("SimulatedUnhandledError", StringComparison.Ordinal));
                Check(unhandledPayload is not null &&
                    unhandledPayload.Contains("\"type\":\"Application.UnhandledException\"", StringComparison.Ordinal) &&
                    unhandledPayload.Contains("\"handled\":false", StringComparison.Ordinal) &&
                    unhandledPayload.Contains("\"lifetime\":\"lockscreen\"", StringComparison.Ordinal),
                    "Direct unhandled exception capture did not preserve Application.UnhandledException, handled=false, and lockscreen lifetime tag.");

                VerifyNativeStackEvent(client, transport);
            }
            finally
            {
                App.CurrentSentryLifetime = null;
                Environment.SetEnvironmentVariable("SENTRY_ENVIRONMENT", previousEnv);
                Environment.SetEnvironmentVariable("SENTRY_RELEASE", previousRelease);
            }
        });

        await runAsync("Sentry structured logs omit private parameters and keep safe diagnostics", async () =>
        {
            var options = new Sentry.Extensions.Hosting.SentryGenericHostOptions();
            App.ConfigureSentry(options, "https://public@example.ingest.sentry.io/1");
            var transport = new RecordingSentryTransport();
            options.Transport = transport;
            options.CacheDirectoryPath = null;
            options.AutoSessionTracking = false;
            using (Sentry.SentrySdk.Init(options))
            {
                Sentry.SentrySdk.Logger.LogInfo("Settings saved successfully");
                Sentry.SentrySdk.Logger.LogInfo("Path {path}", @"C:\Users\Sample Resident\LocalState\Settings.json");
                Sentry.SentrySdk.Logger.LogWarning(log => log.SetAttribute("exception.message",
                    @"D:\WpSystem\S-1-5-21-99999\LocalState\scene.json"), "File failed");
                await Sentry.SentrySdk.FlushAsync(TimeSpan.FromSeconds(3));
            }

            var payload = string.Join("", transport.Payloads);
            Check(payload.Contains("Settings saved successfully") && !payload.Contains("Sample Resident")
                && !payload.Contains("S-1-5-21-99999"), "Structured logs leaked private paths or lost safe events.");
        });

        run("An unreadable opt-out cannot be overridden by stale telemetry settings", () =>
        {
            File.WriteAllText(SettingsPath, """{"EnableSentryTelemetry":false}""");
            File.WriteAllText(SettingsPath + ".bak", """{"EnableSentryTelemetry":true}""");
            using (File.Open(SettingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Check(!App.ReadPersistedSentryTelemetryEnabled(SettingsPath),
                    "A locked opt-out was ignored in favor of an old backup.");
            }

            File.WriteAllText(SettingsPath, """{"EnableSentryTelemetry":true}""");
            Check(App.ReadPersistedSentryTelemetryEnabled(SettingsPath),
                "A temporary sharing violation changed later telemetry preferences.");
        });

        await runAsync("Sentry telemetry setting defaults to enabled and skips Sentry initialization on next launch when disabled", async () =>
        {
            Check(new Settings().EnableSentryTelemetry, "EnableSentryTelemetry must default to true.");
            Check(App.ReadPersistedSentryTelemetryEnabled(SettingsPath),
                "Missing Settings.json must default Sentry telemetry to enabled.");

            File.WriteAllText(SettingsPath, """{"TestValue":1}""");
            Check(App.ReadPersistedSentryTelemetryEnabled(SettingsPath),
                "Settings.json without EnableSentryTelemetry must default Sentry telemetry to enabled.");

            File.WriteAllText(SettingsPath, """{"EnableSentryTelemetry":false}""");
            Check(!App.ReadPersistedSentryTelemetryEnabled(SettingsPath),
                "Persisted EnableSentryTelemetry=false was not read.");
            Check(!File.Exists(SettingsPath + ".bak") && ConfigureFileHelper.Errors.Count == 0,
                "Pre-host Sentry probe modified backup state or recorded errors.");

            File.WriteAllText(SettingsPath, "corrupt json");
            File.WriteAllText(SettingsPath + ".bak", """{"EnableSentryTelemetry":false}""");
            Check(!App.ReadPersistedSentryTelemetryEnabled(SettingsPath),
                "Pre-host Sentry probe did not fall back to valid backup.");

            File.Delete(SettingsPath + ".bak");
            File.WriteAllText(SettingsPath, """{"EnableSentryTelemetry":false}""");

            var previousDsnOverride = App.SentryDsnOverride;
            App.SentryDsnOverride = "https://public@example.ingest.sentry.io/1";
            App? app = null;
            try
            {
                app = new App();
                var view = new ViewContext();
                LockScreenHosting.IsHosted = () => false;
                view.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
                var stopwatch = Stopwatch.StartNew();
                while (view.Window.Content == null)
                {
                    Check(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "App startup timed out with Sentry disabled.");
                    view.Drain();
                    await Task.Delay(5);
                }

                Check(IAppHost.TryGetService<Sentry.IHub>() is null &&
                    IAppHost.TryGetService<Sentry.ISentryClient>() is null &&
                    !Sentry.SentrySdk.IsEnabled,
                    "Sentry initialized even though EnableSentryTelemetry was persisted as false.");

                var settingsPage = new GeneralSettingsPage();
                Check(!settingsPage.Settings.EnableSentryTelemetry,
                    "GeneralSettingsPage did not reflect persisted EnableSentryTelemetry=false.");
                settingsPage.Settings.EnableSentryTelemetry = true;
                Check(App.ReadPersistedSentryTelemetryEnabled(SettingsPath),
                    "Toggling EnableSentryTelemetry did not persist the updated setting.");
            }
            finally
            {
                App.SentryDsnOverride = previousDsnOverride;
                if (app != null)
                {
                    await app.ExitAsync();
                }
            }
        });

        await runAsync("Sentry UID persists per-instance GUID, attaches to Sentry events, and populates diagnostics & feedback URIs", async () =>
        {
            Check(App.ReadPersistedSentryUid(SettingsPath) is null,
                "Missing Settings.json should not report a persisted Sentry UID.");

            var firstUid = App.EnsureSentryUid(SettingsPath);
            Check(Guid.TryParse(firstUid, out var parsedFirst) && parsedFirst != Guid.Empty && firstUid == parsedFirst.ToString("D"),
                $"Generated Sentry UID was not a normalized non-empty GUID: {firstUid}");

            var options = new Sentry.Extensions.Hosting.SentryGenericHostOptions();
            App.ConfigureSentry(options, "https://public@example.ingest.sentry.io/1");
            Check(!options.SendDefaultPii, "Sentry must keep SendDefaultPii disabled when attaching instance UID.");

            var transport = new RecordingSentryTransport();
            options.Transport = transport;
            using (var client = new Sentry.SentryClient(options))
            {
                client.CaptureMessage("SentryUidProbe");
                await client.FlushAsync(TimeSpan.FromSeconds(2));
            }

            var probePayload = transport.Payloads.LastOrDefault(p => p.Contains("SentryUidProbe", StringComparison.Ordinal));
            Check(probePayload is not null && probePayload.Contains($"\"id\":\"{firstUid}\"", StringComparison.Ordinal),
                "Captured Sentry payload did not include the per-instance Sentry UID as user.id.");

            var settingsService = new SettingsService(Microsoft.Extensions.Logging.Abstractions.NullLogger<SettingsService>.Instance, SettingsPath);
            try
            {
                await settingsService.LoadSettingsAsync();
                var syncedUid = App.SyncSentryUidWithSettings(settingsService);
                Check(syncedUid == firstUid && settingsService.Settings.SentryUid == firstUid,
                    "SyncSentryUidWithSettings did not persist the generated Sentry UID into Settings.");
                Check(App.ReadPersistedSentryUid(SettingsPath) == firstUid,
                    "Persisted Sentry UID could not be read back from Settings.json.");

                // Simulate a subsequent launch: reset in-memory UID and confirm the same persisted GUID is restored.
                App.CurrentSentryUid = null;
                Check(App.EnsureSentryUid(SettingsPath) == firstUid,
                    "Subsequent launch did not reuse the persisted Sentry UID.");

                var diagnosticService = new DiagnosticService(settingsService);
                DiagnosticService.StartupDurationMs = 123;
                var info = diagnosticService.GetDiagnosticInfo();
                Check(info.Contains($"AppVersion: {App.AppVersionLong}", StringComparison.Ordinal),
                    "Diagnostic info missing AppVersion.");
                Check(info.Contains($"SystemOsVersion: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}", StringComparison.Ordinal),
                    "Diagnostic info missing SystemOsVersion.");
                Check(info.Contains($"SentryUid: {firstUid}", StringComparison.Ordinal),
                    "Diagnostic info missing SentryUid.");
                Check(info.Contains("AppStartupDurationMs: 123", StringComparison.Ordinal),
                    "Diagnostic info missing AppStartupDurationMs.");

                var bugUri = diagnosticService.BuildBugReportUri();
                Check(bugUri.AbsoluteUri.StartsWith(DiagnosticService.BugReportTemplateBaseUrl + "&diagnostics=", StringComparison.Ordinal),
                    $"Unexpected BugReport URI prefix: {bugUri}");
                var decodedDiagnostics = Uri.UnescapeDataString(bugUri.Query.Split("&diagnostics=", 2)[1]);
                Check(decodedDiagnostics.Contains($"AppVersion: {App.AppVersionLong}", StringComparison.Ordinal) &&
                    decodedDiagnostics.Contains($"SystemOsVersion: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}", StringComparison.Ordinal) &&
                    decodedDiagnostics.Contains($"SentryUid: {firstUid}", StringComparison.Ordinal) &&
                    decodedDiagnostics.Contains("AppStartupDurationMs: 123", StringComparison.Ordinal),
                    "BugReport URI diagnostics query parameter did not decode to the expected diagnostic fields.");
                Check(DiagnosticService.FeatureRequestUri == new Uri("https://github.com/HelloWRC/OhMyLockScreen/issues/new?template=FeatureRequest.yml"),
                    "FeatureRequestUri mismatch.");
                Check(DiagnosticService.DiscussionsUri == new Uri("https://github.com/HelloWRC/OhMyLockScreen/discussions"),
                    "DiscussionsUri mismatch.");

                using var host = new HostBuilder()
                    .ConfigureServices(services =>
                    {
                        services.AddSingleton(settingsService);
                        services.AddSingleton(diagnosticService);
                    })
                    .Build();
                var previousHost = IAppHost.Host;
                var previousLauncher = Windows.System.Launcher.LaunchHandler;
                IAppHost.Host = host;
                try
                {
                    var view = new ViewContext();
                    WindowToastHost? toastHost = null;
                    AboutSettingsPage? about = null;
                    view.Invoke(() =>
                    {
                        toastHost = new WindowToastHost(view.Window, new Frame());
                        view.Window.Content = toastHost;
                        about = new AboutSettingsPage();
                        toastHost.Children.Add(about);
                        about.Load();
                    });

                    Uri? launchedUri = null;
                    Windows.System.Launcher.LaunchHandler = uri =>
                    {
                        launchedUri = uri;
                        return Task.FromResult(true);
                    };

                    await about!.ClickReportBugAsync();
                    Check(launchedUri is not null &&
                        launchedUri.AbsoluteUri.StartsWith(DiagnosticService.BugReportTemplateBaseUrl + "&diagnostics=", StringComparison.Ordinal) &&
                        Uri.UnescapeDataString(launchedUri.Query.Split("&diagnostics=", 2)[1]).Contains($"SentryUid: {firstUid}", StringComparison.Ordinal),
                        $"AboutSettingsPage BugReport launch produced unexpected URI: {launchedUri}");

                    await about.ClickFeatureRequestAsync();
                    Check(launchedUri == DiagnosticService.FeatureRequestUri,
                        $"AboutSettingsPage FeatureRequest launch produced unexpected URI: {launchedUri}");

                    await about.ClickOtherIssuesAsync();
                    Check(launchedUri == DiagnosticService.DiscussionsUri,
                        $"AboutSettingsPage Discussions launch produced unexpected URI: {launchedUri}");

                    Task showTask = Task.CompletedTask;
                    view.Invoke(() => showTask = about.ClickViewDiagnosticInfoAsync());
                    await showTask;
                    Check(about.DiagnosticInfoDialog.ShowCalls == 1 &&
                        about.DiagnosticInfoText.Contains($"SentryUid: {firstUid}", StringComparison.Ordinal),
                        "AboutSettingsPage diagnostic info dialog did not show populated diagnostic text.");

                    Windows.ApplicationModel.DataTransfer.Clipboard.Reset();
                    view.Invoke(() => about.ClickCopyDiagnosticInfo());
                    Check(Windows.ApplicationModel.DataTransfer.Clipboard.LastText == about.DiagnosticInfoText &&
                        Windows.ApplicationModel.DataTransfer.Clipboard.FlushCalls == 1,
                        "Copying diagnostic info did not write the diagnostic text to clipboard and flush.");
                    Check(toastHost!.Toasts.Messages.Any(toast => toast.Message == "已复制诊断信息"),
                        "Copying diagnostic info did not show a success toast.");

                    // Simulate transient OpenClipboard contention (0x800401D0) on both SetContent and Flush.
                    Windows.ApplicationModel.DataTransfer.Clipboard.Reset();
                    Windows.ApplicationModel.DataTransfer.Clipboard.SetContentErrorProvider = attempt =>
                        attempt <= 2
                            ? new System.Runtime.InteropServices.COMException("OpenClipboard 失败", OhMyLockScreen.Shared.Helpers.UI.ClipboardHelper.ClipbrdECantOpenHResult)
                            : null;
                    Windows.ApplicationModel.DataTransfer.Clipboard.FlushErrorProvider = attempt =>
                        attempt <= 2
                            ? new System.Runtime.InteropServices.COMException("OpenClipboard 失败", OhMyLockScreen.Shared.Helpers.UI.ClipboardHelper.ClipbrdECantOpenHResult)
                            : null;

                    Task retryCopyTask = Task.CompletedTask;
                    view.Invoke(() => retryCopyTask = OhMyLockScreen.Shared.Helpers.UI.ClipboardHelper.CopyTextAsync(view.Window.Dispatcher, "retry-text", [1, 1, 1]));
                    var retryDeadline = Environment.TickCount64 + 3000;
                    while (!retryCopyTask.IsCompleted)
                    {
                        Check(Environment.TickCount64 < retryDeadline, "ClipboardHelper retry test timed out.");
                        view.Drain();
                        await Task.Delay(5);
                    }
                    await retryCopyTask;
                    Check(Windows.ApplicationModel.DataTransfer.Clipboard.LastText == "retry-text" &&
                        Windows.ApplicationModel.DataTransfer.Clipboard.SetContentCalls == 3 &&
                        Windows.ApplicationModel.DataTransfer.Clipboard.FlushCalls == 3,
                        "ClipboardHelper did not retry transient CLIPBRD_E_CANT_OPEN errors cleanly.");

                    // If SetContent succeeds but Flush continuously hits 0x800401D0, CopyTextAsync still succeeds.
                    Windows.ApplicationModel.DataTransfer.Clipboard.Reset();
                    Windows.ApplicationModel.DataTransfer.Clipboard.FlushErrorProvider = _ =>
                        new System.Runtime.InteropServices.COMException("OpenClipboard 失败", OhMyLockScreen.Shared.Helpers.UI.ClipboardHelper.ClipbrdECantOpenHResult);
                    Task flushSuppressedTask = Task.CompletedTask;
                    view.Invoke(() => flushSuppressedTask = OhMyLockScreen.Shared.Helpers.UI.ClipboardHelper.CopyTextAsync(view.Window.Dispatcher, "flush-locked", [1, 1]));
                    var flushDeadline = Environment.TickCount64 + 3000;
                    while (!flushSuppressedTask.IsCompleted)
                    {
                        Check(Environment.TickCount64 < flushDeadline, "ClipboardHelper flush-suppressed test timed out.");
                        view.Drain();
                        await Task.Delay(5);
                    }
                    await flushSuppressedTask;
                    Check(Windows.ApplicationModel.DataTransfer.Clipboard.LastText == "flush-locked" &&
                        Windows.ApplicationModel.DataTransfer.Clipboard.FlushCalls == 3,
                        "ClipboardHelper should suppress persistent Flush 0x800401D0 after SetContent succeeded.");
                    Windows.ApplicationModel.DataTransfer.Clipboard.Reset();
                }
                finally
                {
                    Windows.System.Launcher.LaunchHandler = previousLauncher;
                    IAppHost.Host = previousHost;
                }
            }
            finally
            {
                settingsService.Dispose();
            }
        });

        run("Third-party dependencies manifest loader validates URIs and opens About drawer", () =>
        {
            var manifestPath = Path.Combine(Windows.ApplicationModel.Package.Current.InstalledLocation.Path, "Assets", "dependencies.g.json");
            try
            {
                Check(OhMyLockScreen.Helpers.DependenciesManifestLoader.LoadFromFile(Path.Combine(Windows.ApplicationModel.Package.Current.InstalledLocation.Path, "Assets", "missing.json")).Count == 0,
                    "Missing dependency manifest should return an empty list.");

                var json = """
                [
                  {
                    "PackageId": "Alpha.Lib",
                    "PackageVersion": "1.2.3",
                    "PackageProjectUrl": "https://example.com/alpha",
                    "Authors": "Alice",
                    "Description": "Alpha library",
                    "License": "MIT",
                    "LicenseUrl": "https://licenses.nuget.org/MIT",
                    "LicenseInformationOrigin": 0
                  },
                  {
                    "PackageId": "Beta.FileLicense",
                    "PackageVersion": "2.0.0",
                    "PackageProjectUrl": "not-a-valid-uri",
                    "Authors": "Bob",
                    "License": "Microsoft Software License Terms",
                    "LicenseUrl": "https://aka.ms/deprecateLicenseUrl",
                    "LicenseInformationOrigin": 5
                  },
                  {
                    "PackageId": "Gamma.NoMeta",
                    "PackageVersion": "0.1.0",
                    "Authors": "Carol",
                    "LicenseInformationOrigin": 2
                  }
                ]
                """;
                File.WriteAllText(manifestPath, json);

                var loaded = OhMyLockScreen.Helpers.DependenciesManifestLoader.LoadInstalled();
                Check(loaded.Count == 3, $"Expected 3 dependencies, got {loaded.Count}.");

                var alpha = loaded[0];
                Check(alpha.HasProjectUri && alpha.ProjectUri?.AbsoluteUri == "https://example.com/alpha",
                    "Alpha project URI did not parse.");
                Check(alpha.HasLicenseUri && alpha.LicenseUri?.AbsoluteUri == "https://licenses.nuget.org/MIT",
                    "Alpha license URI did not parse.");
                Check(!alpha.HasLicenseTextOnly && alpha.LicenseDisplayText == "许可证：MIT",
                    "Alpha license display text mismatch.");
                Check(!alpha.ShowDetails, "Unselected item should not show details.");
                alpha.IsSelected = true;
                Check(alpha.ShowDetails, "Selected item with details should show details.");

                var beta = loaded[1];
                Check(!beta.HasProjectUri && !beta.HasLicenseUri && beta.HasLicenseTextOnly,
                    "Deprecated license URL and invalid project URL should fall back to text-only license.");
                beta.IsSelected = true;
                Check(beta.ShowDetails, "Selected item with text-only license should show details.");

                var gamma = loaded[2];
                gamma.IsSelected = true;
                Check(!gamma.HasAnyDetail && !gamma.ShowDetails,
                    "Item without project URL or license should not show details.");

                var window = new Window();
                Window.Current = window;
                var frame = new Frame();
                var about = new AboutSettingsPage();
                frame.Content = about;
                object? openedDrawer = null;
                using var route = OhMyLockScreen.Shared.Abstractions.Controls.SettingsPageBase.AttachDrawerRoute(window, frame, content => openedDrawer = content, () => openedDrawer = null);
                about.ClickThirdPartyLibs();
                Check(openedDrawer is OhMyLockScreen.Controls.Settings.ThirdPartyLibrariesDrawer drawer && drawer.Libraries.Count == 3,
                    "Clicking third-party libraries on AboutSettingsPage did not open drawer with loaded libraries.");

                Uri? launchedUri = null;
                var previousLauncher = Windows.System.Launcher.LaunchHandler;
                try
                {
                    Windows.System.Launcher.LaunchHandler = uri =>
                    {
                        launchedUri = uri;
                        return Task.FromResult(true);
                    };
                    about.ClickContributorsAsync().GetAwaiter().GetResult();
                    Check(launchedUri == new Uri("https://github.com/HelloWRC/OhMyLockScreen/graphs/contributors"),
                        $"Clicking contributors on AboutSettingsPage launched unexpected URI: {launchedUri}");
                }
                finally
                {
                    Windows.System.Launcher.LaunchHandler = previousLauncher;
                }
            }
            finally
            {
                if (File.Exists(manifestPath))
                {
                    File.Delete(manifestPath);
                }
            }
        });

        run("GenerateDependenciesManifest script builds manifest from project assets without touching repo", () =>
        {
            var scriptPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "OhMyLockScreen", "GenerateDependenciesManifest.ps1"));
            Check(File.Exists(scriptPath), $"Generator script not found at {scriptPath}.");

            var tempRoot = Path.Combine(Path.GetTempPath(), "omls-deps-gen-" + Guid.NewGuid().ToString("N"));
            try
            {
                var packagesDir = Path.Combine(tempRoot, "packages");
                var alphaDir = Path.Combine(packagesDir, "alpha.pkg", "1.0.0");
                var betaDir = Path.Combine(packagesDir, "beta.pkg", "2.0.0");
                Directory.CreateDirectory(alphaDir);
                Directory.CreateDirectory(betaDir);

                File.WriteAllText(Path.Combine(alphaDir, "alpha.pkg.nuspec"), """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>Alpha.Pkg</id>
                    <version>1.0.0</version>
                    <authors>Alpha Author</authors>
                    <license type="expression">Apache-2.0</license>
                    <repository type="git" url="https://github.com/example/alpha" />
                    <description>Alpha description</description>
                  </metadata>
                </package>
                """);

                File.WriteAllText(Path.Combine(betaDir, "beta.pkg.nuspec"), """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>Beta.Pkg</id>
                    <version>2.0.0</version>
                    <authors>Beta Author</authors>
                    <license type="file">LICENSE.txt</license>
                    <licenseUrl>https://aka.ms/deprecateLicenseUrl</licenseUrl>
                    <projectUrl>https://example.com/beta</projectUrl>
                    <description>Beta description</description>
                  </metadata>
                </package>
                """);
                File.WriteAllText(Path.Combine(betaDir, "LICENSE.txt"), "MIT License\nPermission is hereby granted, free of charge...");

                var assetsFile = Path.Combine(tempRoot, "project.assets.json");
                var escapedPackagesDir = packagesDir.Replace("\\", "\\\\");
                File.WriteAllText(assetsFile, $$"""
                {
                  "version": 3,
                  "libraries": {
                    "Beta.Pkg/2.0.0": { "type": "package", "path": "beta.pkg/2.0.0" },
                    "Alpha.Pkg/1.0.0": { "type": "package", "path": "alpha.pkg/1.0.0" },
                    "Local.Project/1.0.0": { "type": "project", "path": "../Local.Project.csproj" }
                  },
                  "packageFolders": {
                    "{{escapedPackagesDir}}\\": {}
                  }
                }
                """);

                var outputFile = Path.Combine(tempRoot, "obj", "Assets", "dependencies.g.json");
                using var process = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\" -AssetsFile \"{assetsFile}\" -OutputPath \"{outputFile}\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    }
                };
                process.Start();
                var stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Check(process.ExitCode == 0, $"Generator script failed with exit code {process.ExitCode}: {stderr}");
                Check(File.Exists(outputFile), "Generator script did not create output manifest.");

                var generated = OhMyLockScreen.Helpers.DependenciesManifestLoader.LoadFromFile(outputFile);
                Check(generated.Count == 2, $"Expected 2 generated packages, got {generated.Count}.");
                Check(generated[0].PackageId == "Alpha.Pkg" && generated[0].License == "Apache-2.0" &&
                      generated[0].LicenseUrl == "https://licenses.nuget.org/Apache-2.0" &&
                      generated[0].PackageProjectUrl == "https://github.com/example/alpha",
                    "Alpha.Pkg metadata mismatch.");
                Check(generated[1].PackageId == "Beta.Pkg" && generated[1].License == "MIT" &&
                      generated[1].LicenseUrl is null &&
                      generated[1].PackageProjectUrl == "https://example.com/beta",
                    "Beta.Pkg metadata mismatch.");
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, true);
                }
            }
        });

        await runAsync("StartupProfileOptimization caches profiles in LocalCacheFolder, switches once per cold start, and flushes on exit", async () =>
        {
            var roots = new List<string>();
            var profiles = new List<string?>();
            StartupProfileOptimization.ResetForTesting(roots.Add, profiles.Add);

            var expectedDir = Path.Combine(
                ApplicationData.Current.LocalCacheFolder.Path,
                StartupProfileOptimization.CacheDirectoryName);
            Check(StartupProfileOptimization.ResolveCacheDirectory() == expectedDir,
                "StartupProfileOptimization did not resolve LocalCacheFolder/StartupProfiles.");

            StartupProfileOptimization.StartCommonProfile();
            Check(Directory.Exists(expectedDir), "StartupProfileOptimization did not create cache directory.");
            Check(roots.Count == 1 && roots[0] == expectedDir, "SetProfileRoot was not called once with expected cache dir.");
            Check(profiles.SequenceEqual([StartupProfileOptimization.CommonProfileFileName]),
                "StartCommonProfile did not start startup.profile.");

            var probe = new HostedProbe();
            var app = new App(() => BuildHost(probe));
            var view = new ViewContext();
            LockScreenHosting.IsHosted = () => true;
            view.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen)));
            var stopwatch = Stopwatch.StartNew();
            while (view.Window.Content is not WindowToastHost)
            {
                Check(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "Lock-screen activation timed out.");
                view.Drain();
                await Task.Delay(5);
            }

            Check(profiles.SequenceEqual([
                StartupProfileOptimization.CommonProfileFileName,
                StartupProfileOptimization.LockScreenProfileFileName
            ]), "Lock-screen activation did not switch to lockscreen.profile.");

            // Warm re-activation in the same process must not overwrite the cold-start lifetime profile.
            LockScreenHosting.IsHosted = () => false;
            view.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            view.Drain();
            Check(profiles.Count == 2, "Warm re-activation unexpectedly switched lifetime profile again.");

            await app.ExitAsync();
            Check(profiles.Count == 3 && profiles[2] is null,
                "App exit did not flush startup profile via StartProfile(null).");

            // Flushing twice is a safe no-op.
            StartupProfileOptimization.FlushProfile();
            Check(profiles.Count == 3, "Second FlushProfile call should be a no-op.");

            // Verify editor activation uses editor.profile and empty cache path safely no-ops.
            roots.Clear();
            profiles.Clear();
            StartupProfileOptimization.ResetForTesting(roots.Add, profiles.Add);
            var previousCachePath = ApplicationData.Current.LocalCacheFolder.Path;
            try
            {
                ApplicationData.Current.LocalCacheFolder.Path = "";
                StartupProfileOptimization.StartCommonProfile();
                Check(roots.Count == 0 && profiles.Count == 0,
                    "Empty LocalCacheFolder path should be a safe no-op.");

                ApplicationData.Current.LocalCacheFolder.Path = previousCachePath;
                StartupProfileOptimization.SwitchToLifetimeProfile(isLockScreen: false);
                Check(profiles.SequenceEqual([StartupProfileOptimization.EditorProfileFileName]),
                    "Desktop activation did not select editor.profile.");
                StartupProfileOptimization.FlushProfile();
                Check(profiles.Count == 2 && profiles[1] is null,
                    "FlushProfile did not stop editor.profile.");
            }
            finally
            {
                ApplicationData.Current.LocalCacheFolder.Path = previousCachePath;
            }
        });
    }

    private static int ReadTestValue() => ConfigureFileHelper.LoadConfigUnWrapped<Settings>(SettingsPath, false).TestValue;

    private static async Task WaitForDispatchAsync(Windows.UI.Core.CoreDispatcher dispatcher)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (dispatcher.PendingCallbacks == 0)
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    private static IHost BuildHost(HostedProbe probe, string? path = null, ILogger<SettingsService>? logger = null,
        ILogger<App>? appLogger = null, Action<IServiceCollection>? configureServices = null)
    {
        return new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton<IHostLifetime, UwpHostLifetime>();
                services.AddSingleton(provider => new SettingsService(logger ?? provider.GetRequiredService<ILogger<SettingsService>>(), path ?? SettingsPath));
                services.AddSingleton<IHostedService>(_ => probe);
                if (appLogger != null)
                {
                    services.AddSingleton(appLogger);
                }

                configureServices?.Invoke(services);
            })
            .Build();
    }

    public sealed class SampleConfig
    {
        public int Value { get; set; } = 7;
        public List<string> Items { get; set; } = [];
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public int Saves { get; private set; }
        public int Errors { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Information && formatter(state, exception).StartsWith("写入应用设置：")) Saves++;
            if (logLevel == LogLevel.Error) Errors++;
        }
    }

    private sealed class HostedProbe : IHostedService, IDisposable
    {
        public TaskCompletionSource? StartGate { get; init; }
        public TaskCompletionSource? StopGate { get; init; }
        public bool ThrowOnStart { get; init; }
        public bool ThrowOnStop { get; init; }
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public bool Disposed { get; private set; }
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            Starts++;
            if (ThrowOnStart) throw new InvalidOperationException("Simulated startup failure.");
            if (StartGate != null) await StartGate.Task.WaitAsync(cancellationToken);
        }
        public async Task StopAsync(CancellationToken cancellationToken)
        {
            Stops++;
            if (ThrowOnStop) throw new InvalidOperationException("Simulated shutdown failure.");
            if (StopGate != null) await StopGate.Task;
        }
        public void Dispose() => Disposed = true;
    }

    internal sealed class ViewContext(bool useSynchronizationContext = true) : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> callbacks = new();
        internal Window Window { get; } = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            callbacks.Enqueue((d, state));
        }

        internal void Invoke(Action action)
        {
            var previous = Current;
            var previousWindow = Window.Current;
            SetSynchronizationContext(useSynchronizationContext ? this : null);
            Window.Current = Window;
            try { action(); }
            finally
            {
                SetSynchronizationContext(previous);
                Window.Current = previousWindow;
            }
        }

        internal void Drain()
        {
            Invoke(() =>
            {
                while (callbacks.TryDequeue(out var work)) work.Callback(work.State);
                Window.Dispatcher.Drain();
            });
        }
    }

    private sealed class UiThreadEnforcedSceneService(SceneService inner, Windows.UI.Core.CoreDispatcher uiDispatcher) : ISceneService
    {
        private int _initializeCalls;
        private int _reloadCalls;
        private int _loadCalls;
        private int _wrongThreadCalls;

        public int InitializeCalls => Volatile.Read(ref _initializeCalls);
        public int ReloadCalls => Volatile.Read(ref _reloadCalls);
        public int LoadCalls => Volatile.Read(ref _loadCalls);
        public int WrongThreadCalls => Volatile.Read(ref _wrongThreadCalls);

        public string ScenesPath => inner.ScenesPath;
        public Guid ActiveSceneId => inner.ActiveSceneId;
        public IReadOnlyList<string> LoadErrors => inner.LoadErrors;

        public event EventHandler<SceneChangedEventArgs>? SceneSaved
        {
            add => inner.SceneSaved += value;
            remove => inner.SceneSaved -= value;
        }

        public event EventHandler<SceneChangedEventArgs>? ActiveSceneChanged
        {
            add => inner.ActiveSceneChanged += value;
            remove => inner.ActiveSceneChanged -= value;
        }

        public event EventHandler<SceneChangedEventArgs>? SaveFailed
        {
            add => inner.SaveFailed += value;
            remove => inner.SaveFailed -= value;
        }

        private void EnforceUiThread(string operation)
        {
            if (!uiDispatcher.HasThreadAccess)
            {
                Interlocked.Increment(ref _wrongThreadCalls);
                throw new System.Runtime.InteropServices.COMException(
                    $"ISceneService.{operation} was invoked off the UI thread.",
                    unchecked((int)0x8001010E));
            }
        }

        public void Initialize()
        {
            Interlocked.Increment(ref _initializeCalls);
            EnforceUiThread(nameof(Initialize));
            inner.Initialize();
        }

        public void Reload()
        {
            Interlocked.Increment(ref _reloadCalls);
            EnforceUiThread(nameof(Reload));
            inner.Reload();
        }

        public IReadOnlyList<SceneInfo> GetScenes() => inner.GetScenes();
        public SceneInfo? TryGetCachedSceneInfo(Guid id) => inner.TryGetCachedSceneInfo(id);
        public Task<IReadOnlyList<Guid>> EnumerateSceneIdsAsync(CancellationToken cancellationToken = default) => inner.EnumerateSceneIdsAsync(cancellationToken);
        public Task<SceneInfo?> LoadSceneInfoAsync(Guid id, CancellationToken cancellationToken = default) => inner.LoadSceneInfoAsync(id, cancellationToken);
        public IReadOnlyList<SceneInfo> CompleteAsyncSceneListLoad() => inner.CompleteAsyncSceneListLoad();
        public string GetSceneDirectory(Guid id) => inner.GetSceneDirectory(id);
        public bool HasPendingChanges(Guid id) => inner.HasPendingChanges(id);
        public Exception? GetSaveError(Guid id) => inner.GetSaveError(id);

        public SceneSettings Load(Guid id)
        {
            Interlocked.Increment(ref _loadCalls);
            EnforceUiThread(nameof(Load));
            return inner.Load(id);
        }

        public SceneSettings Create(string name) => inner.Create(name);
        public SceneSettings Duplicate(Guid id) => inner.Duplicate(id);
        public void Delete(Guid id) => inner.Delete(id);
        public void SetActive(Guid id) => inner.SetActive(id);
        public Task ExportAsync(Guid id, Stream destination, CancellationToken cancellationToken = default) => inner.ExportAsync(id, destination, cancellationToken);
        public Task<SceneSettings> ImportAsync(Stream source, CancellationToken cancellationToken = default) => inner.ImportAsync(source, cancellationToken);
        public void QueueSave(SceneSettings scene) => inner.QueueSave(scene);
        public void FlushPending() => inner.FlushPending();
    }

    private static void VerifyNativeStackEvent(Sentry.SentryClient client, RecordingSentryTransport transport)
    {
        var stack = new SentryNativeStack("xaml_dispatch", new Sentry.SentryStackTrace
        {
            Frames = [new Sentry.SentryStackFrame { Platform = "native", InstructionAddress = 0x1234, ImageAddress = 0x1000 }],
            AddressAdjustment = Sentry.InstructionAddressAdjustment.All
        }, [new Sentry.Protocol.DebugImage
        {
            Type = "pe", CodeFile = "test.dll", DebugFile = "test.pdb", ImageAddress = 0x1000,
            ImageSize = 0x1000, CodeId = "123456781000", DebugId = "12345678-1234-5678-1234-567812345678-1"
        }]);
        var error = new InvalidOperationException("StacklessNativeProbe", new Exception("InnerProbe"));
        error.Data[SentryNativeStack.RestrictedReferenceKey] = "private reference";
        App.MarkUnhandledExceptionForSentry(error);
        var evt = new Sentry.SentryEvent(error)
        {
            DebugImages = [new Sentry.Protocol.DebugImage { Type = "pe", CodeFile = "existing.dll", ImageAddress = 0x5000 }]
        };
        client.CaptureEvent(evt, hint: stack.CreateHint());
        client.FlushAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        var payload = transport.Payloads.Single(p => p.Contains("StacklessNativeProbe"));
        Check(payload.Contains("\"platform\":\"native\"") && payload.Contains("\"instruction_addr\":\"0x1234\"") &&
              payload.Contains("\"native_stack_source\":\"xaml_dispatch\"") && payload.Contains("test.pdb") &&
              payload.Contains("existing.dll") && payload.Contains("12345678-1234-5678-1234-567812345678-1") &&
              !payload.Contains("private reference") && !payload.Contains(SentryNativeStack.RestrictedReferenceKey),
            "The native event must retain existing images and omit the CsWinRT reference.");
        Check(evt.SentryExceptions!.First().Stacktrace?.Frames.Count is null or 0 &&
              evt.SentryExceptions!.Last().Stacktrace == stack.Stack,
            "Only the outer exception should receive the native stack.");

        var managed = new Sentry.SentryStackTrace { Frames = [new Sentry.SentryStackFrame { Function = "Managed" }] };
        var preserved = new Sentry.SentryEvent(error)
        {
            SentryExceptions = [new Sentry.Protocol.SentryException { Stacktrace = managed }]
        };
        App.ScrubSentryEvent(preserved, stack.CreateHint());
        Check(preserved.SentryExceptions.Single().Stacktrace == managed && !preserved.Tags.ContainsKey("native_stack_source"),
            "A pre-existing managed stack was overwritten.");
    }

    private sealed class RecordingSentryTransport : Sentry.Extensibility.ITransport
    {
        internal List<string> Payloads { get; } = [];

        public async Task SendEnvelopeAsync(
            Sentry.Protocol.Envelopes.Envelope envelope,
            CancellationToken cancellationToken = default)
        {
            using var stream = new MemoryStream();
            await envelope.SerializeAsync(stream, null, cancellationToken).ConfigureAwait(false);
            Payloads.Add(Encoding.UTF8.GetString(stream.ToArray()));
        }
    }
}
