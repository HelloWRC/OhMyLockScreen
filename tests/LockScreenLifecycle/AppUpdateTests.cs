using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen;
using OhMyLockScreen.Abstractions.Services.Update;
using OhMyLockScreen.Controls.Update;
using OhMyLockScreen.Hosting;
using OhMyLockScreen.Models;
using OhMyLockScreen.Models.Update;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Update;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.UI;
using OhMyLockScreen.Views;
using OhMyLockScreen.Views.SettingsPages;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Windows.UI.Core.Preview;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

internal static class AppUpdateTests
{
    private static string SettingsPath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "Settings.json");

    internal static async Task RunAsync(Action<string, Action> run, Func<string, Func<Task>, Task> runAsync)
    {
        run("Settings defaults AutoCheckUpdates and AutoDownloadUpdates to true and persists changes", () =>
        {
            var settings = new Settings();
            Check(settings.AutoCheckUpdates && settings.AutoDownloadUpdates,
                "Update settings did not default to enabled.");

            var service = new SettingsService(NullLogger<SettingsService>.Instance, SettingsPath);
            service.LoadSettingsAsync().GetAwaiter().GetResult();
            Check(service.Settings.AutoCheckUpdates && service.Settings.AutoDownloadUpdates,
                "Loaded default Settings did not enable update toggles.");

            service.Settings.AutoCheckUpdates = false;
            service.Settings.AutoDownloadUpdates = false;

            var reloaded = new SettingsService(NullLogger<SettingsService>.Instance, SettingsPath);
            reloaded.LoadSettingsAsync().GetAwaiter().GetResult();
            Check(!reloaded.Settings.AutoCheckUpdates && !reloaded.Settings.AutoDownloadUpdates,
                "Updated toggle values did not persist across SettingsService reload.");
        });

        await runAsync("Lock-screen activation never checks, downloads, shows update toasts, or deploys on close", async () =>
        {
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = true,
                NextCheckResult = new FakeUpdateBatch(hasMandatoryUpdate: true)
            };
            var scenes = new RecordingSceneService();
            var app = new App(() => BuildUpdateHost(source, scenes));
            var lockWindow = Window.Current;
            LockScreenHosting.IsHosted = () => true;

            app.Launch(new LaunchActivatedEventArgs());
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            await Task.Delay(25);
            Drain(lockWindow);
            OnWindow(lockWindow, lockWindow.Close);
            await app.ExitAsync();

            var host = (WindowToastHost)lockWindow.Content!;
            Check(source.CheckCalls == 0 && source.DownloadCalls == 0 && source.DeployCalls == 0,
                "Lock-screen lifecycle invoked store update operations.");
            Check(host.Toasts.Messages.Count == 0,
                "Lock-screen view displayed update toasts.");
        });

        await runAsync("Desktop opens check once per window, ignore repeat activations, and recheck on a new window", async () =>
        {
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = true,
                NextCheckResult = null
            };
            var scenes = new RecordingSceneService();
            var app = new App(() => BuildUpdateHost(source, scenes));
            LockScreenHosting.IsHosted = () => false;

            var firstWindow = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            await WaitUntilAsync(() => source.CheckCalls == 1);

            OnWindow(firstWindow, () =>
            {
                app.Launch(new LaunchActivatedEventArgs());
                app.ActivateFile(new FileActivatedEventArgs([new StorageFile { Path = @"C:\Scenes\sample.omls" }]));
            });
            await Task.Delay(20);
            Check(source.CheckCalls == 1,
                $"Repeat activations in same window re-checked updates ({source.CheckCalls} calls).");

            var secondWindow = new Window();
            OnWindow(secondWindow, () => app.Launch(new LaunchActivatedEventArgs()));
            await WaitUntilAsync(() => source.CheckCalls == 2);

            Drain(firstWindow);
            Drain(secondWindow);
            await app.ExitAsync();
        });

        await runAsync("Disabled system auto-update disables toggles in GeneralSettingsPage and launches Store page", async () =>
        {
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = false,
                NextCheckResult = new FakeUpdateBatch(hasMandatoryUpdate: false)
            };
            var scenes = new RecordingSceneService();
            var app = new App(() => BuildUpdateHost(source, scenes));
            LockScreenHosting.IsHosted = () => false;

            var window = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            await Task.Delay(20);
            Drain(window);

            Check(source.CheckCalls == 0, "Auto-check ran when system disallowed silent updates.");

            var settingsPage = OnWindow(window, () =>
            {
                var page = new GeneralSettingsPage();
                page.Load();
                return page;
            });
            Check(!settingsPage.CanAutoUpdate && !settingsPage.CanAutoDownloadUpdates &&
                  settingsPage.CanInvokeUpdateAction && settingsPage.UpdateActionButtonText == "前往商店检查更新",
                "GeneralSettingsPage did not disable update toggles and present Store fallback.");

            await OnWindowAsync(window, settingsPage.ClickUpdateActionAsync);
            Check(source.OpenStoreCalls == 1 && source.LastOpenedStoreUri == source.StorePageUri &&
                  source.StorePageUri.AbsoluteUri == "ms-windows-store://pdp/?ProductId=9PNH2X9K2V25",
                "Manual action did not navigate to the Microsoft Store product page.");

            source.CanSilentlyDownload = true;
            OnWindow(window, window.Activate);
            Drain(window);
            Check(settingsPage.CanAutoUpdate && settingsPage.CanAutoDownloadUpdates &&
                  settingsPage.UpdateActionButtonText == "检查更新",
                "Returning to window did not refresh enabled system auto-update state.");

            OnWindow(window, settingsPage.Unload);
            await app.ExitAsync();
        });

        await runAsync("Auto-check without auto-download prompts persistent toast, tracks progress, and prompts install", async () =>
        {
            var downloadGate = new TaskCompletionSource<StoreUpdateOperationState>();
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = true,
                NextCheckResult = new FakeUpdateBatch(hasMandatoryUpdate: false),
                DownloadHandler = async (_, progress, _) =>
                {
                    progress?.Report(new StoreUpdateDownloadProgress(0, true, StoreUpdateOperationState.Pending, 0, 0));
                    progress?.Report(new StoreUpdateDownloadProgress(0.45, false, StoreUpdateOperationState.Downloading, 45, 100));
                    return await downloadGate.Task;
                }
            };
            var scenes = new RecordingSceneService();
            var app = new App(() => BuildUpdateHost(source, scenes, autoCheck: true, autoDownload: false));
            LockScreenHosting.IsHosted = () => false;

            var window = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            var updateService = IAppHost.GetRequiredService<IAppUpdateService>();
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.UpdateAvailable);
            Drain(window);

            var host = (WindowToastHost)OnWindow(window, () => window.Content!);
            Check(host.Toasts.Messages.Count == 1, "Expected update-available toast.");
            var availableToast = host.Toasts.Messages[0];
            Check(!availableToast.AutoClose && availableToast.CanUserClose &&
                  availableToast.Title == "发现新版本" && availableToast.ActionContent is Button,
                "Update-available toast did not keep AutoClose=false or provide a download button.");

            OnWindow(window, () => ((Button)availableToast.ActionContent!).RaiseClick());
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.Downloading &&
                                       Math.Abs(updateService.CurrentState.DownloadProgress - 0.45) < 0.01);
            Drain(window);

            Check(host.Toasts.Messages.Count == 1, "Progress toast did not replace update-available toast.");
            var progressToast = host.Toasts.Messages[0];
            Check(!progressToast.AutoClose && progressToast.CanUserClose &&
                  progressToast.Message == "已下载 45%" &&
                  progressToast.Content is UpdateDownloadProgressContent content &&
                  !content.IsIndeterminate && Math.Abs(content.ProgressPercentage - 45) < 0.1,
                "Download progress toast did not update in place with user-closable non-auto-closing progress UI.");

            downloadGate.SetResult(StoreUpdateOperationState.Completed);
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.ReadyToInstall);
            Drain(window);

            Check(host.Toasts.Messages.Count == 1, "Ready-to-install toast did not replace progress toast.");
            var readyToast = host.Toasts.Messages[0];
            Check(!readyToast.AutoClose && readyToast.CanUserClose &&
                  readyToast.Severity == InfoBarSeverity.Success &&
                  readyToast.Title == "更新已准备就绪" &&
                  readyToast.ActionContent is Button { Content: "重启并安装更新" },
                "Ready-to-install toast did not display restart/install action cleanly.");

            await app.ExitAsync();
        });

        await runAsync("Auto-download updates automatically, flushes state, and deploys on restart click", async () =>
        {
            var deployGate = new TaskCompletionSource<StoreUpdateOperationState>();
            var events = new List<string>();
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = true,
                NextCheckResult = new FakeUpdateBatch(hasMandatoryUpdate: false),
                DownloadHandler = (_, progress, _) =>
                {
                    progress?.Report(new StoreUpdateDownloadProgress(1.0, false, StoreUpdateOperationState.Downloading, 100, 100));
                    return Task.FromResult(StoreUpdateOperationState.Completed);
                },
                DeployHandler = async (_, _, ct) =>
                {
                    events.Add($"deploy:{ct.CanBeCanceled}");
                    return await deployGate.Task;
                }
            };
            var scenes = new RecordingSceneService(() => events.Add("flush_scenes"));
            var app = new App(() => BuildUpdateHost(source, scenes, autoCheck: true, autoDownload: true,
                onSettingsSave: () => events.Add("save_settings")));
            LockScreenHosting.IsHosted = () => false;

            var window = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            var updateService = IAppHost.GetRequiredService<IAppUpdateService>();
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.ReadyToInstall);
            Drain(window);

            Check(source.DownloadCalls == 1 && source.DeployCalls == 0,
                "Auto-download did not download once without prematurely deploying.");

            var host = (WindowToastHost)OnWindow(window, () => window.Content!);
            var readyToast = host.Toasts.Messages[0];
            OnWindow(window, () => ((Button)readyToast.ActionContent!).RaiseClick());
            await WaitUntilAsync(() => source.DeployCalls == 1);
            Drain(window);

            Check(events.SequenceEqual(["flush_scenes", "save_settings", "deploy:False"]),
                $"Deploy did not flush scenes/settings before calling Store deploy: [{string.Join(", ", events)}]");
            Check(updateService.CurrentState.Status == AppUpdateStatus.Deploying,
                "Update service did not enter Deploying status.");

            deployGate.SetResult(StoreUpdateOperationState.Completed);
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.UpToDate);
            await app.ExitAsync();
        });

        await runAsync("Closing editor triggers one-time deploy when ready while Suspending never deploys", async () =>
        {
            var deployGate = new TaskCompletionSource<StoreUpdateOperationState>();
            var events = new List<string>();
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = true,
                NextCheckResult = new FakeUpdateBatch(hasMandatoryUpdate: false),
                DownloadHandler = (_, _, _) => Task.FromResult(StoreUpdateOperationState.Completed),
                DeployHandler = async (_, progress, ct) =>
                {
                    events.Add($"deploy:{ct.CanBeCanceled}");
                    progress?.Report(new StoreUpdateDownloadProgress(1, true, StoreUpdateOperationState.Deploying, 100, 100));
                    return await deployGate.Task;
                }
            };
            var scenes = new RecordingSceneService(() => events.Add("flush_scenes"));
            var app = new App(() => BuildUpdateHost(source, scenes, autoCheck: true, autoDownload: true));
            LockScreenHosting.IsHosted = () => false;

            var window = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            var updateService = IAppHost.GetRequiredService<IAppUpdateService>();
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.ReadyToInstall);
            Drain(window);

            // Minimizing / background suspension must never trigger update deployment.
            OnWindow(window, () => app.Suspend());
            await Task.Delay(20);
            Check(source.DeployCalls == 0, "Application.Suspending triggered update deployment.");

            var closeArgs = OnWindow(window, () => SystemNavigationManagerPreview.GetForCurrentView().RaiseCloseRequested());
            Check(closeArgs.Deferral is not null && !closeArgs.Handled,
                "CloseRequested did not acquire a deferral without blocking window close.");
            await WaitUntilAsync(() => closeArgs.Deferral!.IsComplete);

            // Follow-up close/exit signals must not duplicate Store deployment.
            OnWindow(window, () =>
            {
                ApplicationView.GetForCurrentView().RaiseConsolidated();
                window.Close();
            });
            deployGate.SetResult(StoreUpdateOperationState.Completed);
            await app.ExitAsync();

            Check(source.DeployCalls == 1 && events.Contains("flush_scenes") && events.Contains("deploy:False"),
                $"Editor close deployed {source.DeployCalls} times (expected 1).");
        });

        await runAsync("Closing editor before download finishes does not trigger deployment", async () =>
        {
            var downloadGate = new TaskCompletionSource<StoreUpdateOperationState>();
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = true,
                NextCheckResult = new FakeUpdateBatch(hasMandatoryUpdate: false),
                DownloadHandler = async (_, _, _) => await downloadGate.Task
            };
            var scenes = new RecordingSceneService();
            var app = new App(() => BuildUpdateHost(source, scenes, autoCheck: true, autoDownload: true));
            LockScreenHosting.IsHosted = () => false;

            var window = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            var updateService = IAppHost.GetRequiredService<IAppUpdateService>();
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.Downloading);

            var closeArgs = OnWindow(window, () => SystemNavigationManagerPreview.GetForCurrentView().RaiseCloseRequested());
            Check(closeArgs.Deferral is null, "CloseRequested took a deploy deferral while still downloading.");
            OnWindow(window, window.Close);
            await app.ExitAsync();

            Check(source.DeployCalls == 0, "Closing while downloading unexpectedly triggered deploy.");
            downloadGate.TrySetResult(StoreUpdateOperationState.Canceled);
        });

        await runAsync("Mandatory update auto-downloads even when AutoDownloadUpdates is disabled and immediately deploys", async () =>
        {
            var events = new List<string>();
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = true,
                NextCheckResult = new FakeUpdateBatch(hasMandatoryUpdate: true),
                DownloadHandler = (_, progress, _) =>
                {
                    events.Add("download_start");
                    progress?.Report(new StoreUpdateDownloadProgress(0.5, false, StoreUpdateOperationState.Downloading, 50, 100));
                    events.Add("download_complete");
                    return Task.FromResult(StoreUpdateOperationState.Completed);
                },
                DeployHandler = (_, _, ct) =>
                {
                    events.Add($"deploy:{ct.CanBeCanceled}");
                    return Task.FromResult(StoreUpdateOperationState.Completed);
                }
            };
            var scenes = new RecordingSceneService(() => events.Add("flush_scenes"));
            var app = new App(() => BuildUpdateHost(source, scenes, autoCheck: true, autoDownload: false,
                onSettingsSave: () => events.Add("save_settings")));
            LockScreenHosting.IsHosted = () => false;

            var window = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            var updateService = IAppHost.GetRequiredService<IAppUpdateService>();
            await WaitUntilAsync(() => source.DeployCalls == 1 && updateService.CurrentState.Status == AppUpdateStatus.UpToDate);
            Drain(window);

            Check(events.SequenceEqual(["download_start", "download_complete", "flush_scenes", "save_settings", "deploy:False"]),
                $"Mandatory update flow deviated from expected sequence: [{string.Join(", ", events)}]");
            await app.ExitAsync();
        });

        await runAsync("Manual check handles up-to-date, Store license error, silent auto-check errors, and download retries", async () =>
        {
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = true,
                CheckException = new InvalidOperationException("网络不可达")
            };
            var scenes = new RecordingSceneService();
            var app = new App(() => BuildUpdateHost(source, scenes, autoCheck: true, autoDownload: false));
            LockScreenHosting.IsHosted = () => false;

            var window = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            var updateService = IAppHost.GetRequiredService<IAppUpdateService>();
            await WaitUntilAsync(() => source.CheckCalls == 1);
            Drain(window);

            var host = (WindowToastHost)OnWindow(window, () => window.Content!);
            Check(host.Toasts.Messages.Count == 0 && updateService.CurrentState.Status == AppUpdateStatus.Idle,
                "Automatic check error was not handled silently.");

            var settingsPage = OnWindow(window, () =>
            {
                var page = new GeneralSettingsPage();
                page.Load();
                return page;
            });
            IAppHost.GetRequiredService<SettingsService>().Settings.AutoCheckUpdates = false;
            Drain(window);
            Check(!settingsPage.CanAutoDownloadUpdates,
                "Disabling AutoCheckUpdates did not disable AutoDownloadUpdates in GeneralSettingsPage.");

            source.CheckException = new COMException("未关联许可", unchecked((int)0x803F6107));
            await OnWindowAsync(window, settingsPage.ClickUpdateActionAsync);
            Drain(window);
            Check(settingsPage.HasUpdateError && settingsPage.UpdateErrorMessage.Contains("Microsoft Store 许可", StringComparison.Ordinal),
                "Manual Store license failure did not surface friendly message in GeneralSettingsPage.");
            Check(host.Toasts.Messages.Count == 1 && !host.Toasts.Messages[0].AutoClose &&
                  host.Toasts.Messages[0].Severity == InfoBarSeverity.Error,
                "Manual check failure did not show persistent error toast.");

            source.CheckException = null;
            source.NextCheckResult = null;
            await OnWindowAsync(window, settingsPage.ClickUpdateActionAsync);
            Drain(window);
            Check(!settingsPage.HasUpdateError &&
                  host.Toasts.Messages.Any(m => m.Severity == InfoBarSeverity.Success && m.Message.Contains("最新版本", StringComparison.Ordinal)),
                "Manual up-to-date check did not clear error or show success toast.");

            source.NextCheckResult = new FakeUpdateBatch(hasMandatoryUpdate: false);
            var failDownload = true;
            source.DownloadHandler = (_, _, _) => Task.FromResult(
                failDownload ? StoreUpdateOperationState.ErrorLowBattery : StoreUpdateOperationState.Completed);
            await OnWindowAsync(window, settingsPage.ClickUpdateActionAsync);
            await OnWindowAsync(window, settingsPage.ClickUpdateActionAsync);
            Drain(window);

            Check(updateService.CurrentState.Status == AppUpdateStatus.Failed &&
                  updateService.CurrentState.CanRetryDownload &&
                  settingsPage.UpdateActionButtonText == "重试下载",
                "Download failure did not expose retry state.");
            var retryToast = host.Toasts.Messages.FirstOrDefault(m => m.Title == "下载更新失败");
            Check(retryToast is { AutoClose: false, ActionContent: Button { Content: "重试" } },
                "Download failure did not display persistent retry toast.");

            failDownload = false;
            OnWindow(window, () => ((Button)retryToast!.ActionContent!).RaiseClick());
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.ReadyToInstall);
            Drain(window);
            Check(host.Toasts.Messages.Any(m => m.Title == "更新已准备就绪" && m.IsOpen),
                "Retry download did not transition to ready-to-install toast.");

            OnWindow(window, settingsPage.Unload);
            await app.ExitAsync();
        });

        await runAsync("GeneralSettingsPage loads and handles manual check click asynchronously without blocking", async () =>
        {
            var initialCapabilityGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var clickCapabilityGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var capabilityCalls = 0;
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = true,
                NextCheckResult = null,
                CapabilityHandler = _ =>
                {
                    var call = Interlocked.Increment(ref capabilityCalls);
                    return call switch
                    {
                        1 => initialCapabilityGate.Task,
                        2 => clickCapabilityGate.Task,
                        _ => Task.FromResult(true)
                    };
                }
            };
            var scenes = new RecordingSceneService();
            var app = new App(() => BuildUpdateHost(source, scenes, autoCheck: false, autoDownload: true));
            LockScreenHosting.IsHosted = () => false;

            var window = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            Drain(window);

            // Entering GeneralSettingsPage must return immediately while capability query is pending.
            var settingsPage = OnWindow(window, () =>
            {
                var page = new GeneralSettingsPage();
                page.Load();
                return page;
            });
            Drain(window);

            Check(settingsPage.IsUpdateBusy &&
                  !settingsPage.CanInvokeUpdateAction &&
                  !settingsPage.CanAutoUpdate &&
                  settingsPage.UpdateActionButtonText == "正在获取状态…",
                "GeneralSettingsPage did not show non-blocking loading state while capability is pending.");

            // Concurrent load + editor-open capability refreshes should coalesce into a single query.
            Check(capabilityCalls == 1,
                $"Expected concurrent capability refreshes to coalesce into 1 call, got {capabilityCalls}.");

            initialCapabilityGate.SetResult(true);
            await WaitUntilAsync(() =>
            {
                Drain(window);
                OnWindow(window, settingsPage.Dispatcher.Drain);
                return settingsPage.CanAutoUpdate && settingsPage.CanInvokeUpdateAction;
            });

            Check(!settingsPage.IsUpdateBusy && settingsPage.UpdateActionButtonText == "检查更新",
                "GeneralSettingsPage did not transition to ready state once capability resolved.");

            // Clicking the action button must not block while capability refresh is pending.
            var clickTask = OnWindowAsync(window, settingsPage.ClickUpdateActionAsync);
            Check(!clickTask.IsCompleted && settingsPage.IsUpdateBusy && !settingsPage.CanInvokeUpdateAction,
                "Clicking update action button did not immediately enter async busy state.");

            clickCapabilityGate.SetResult(true);
            await clickTask;
            Drain(window);
            OnWindow(window, settingsPage.Dispatcher.Drain);

            Check(source.CheckCalls == 1 &&
                  !settingsPage.IsUpdateBusy &&
                  settingsPage.CanInvokeUpdateAction &&
                  settingsPage.UpdateSectionDescription == "当前已是最新版本。",
                "Async update action click did not complete manual check cleanly.");

            OnWindow(window, settingsPage.Unload);
            await app.ExitAsync();
        });

        await runAsync("Persistent update toasts recover cleanly after ScenePreviewPage clears WindowToastHost", async () =>
        {
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = true,
                NextCheckResult = new FakeUpdateBatch(hasMandatoryUpdate: false),
                DownloadHandler = (_, _, _) => Task.FromResult(StoreUpdateOperationState.Completed)
            };
            var scenes = new RecordingSceneService();
            var app = new App(() => BuildUpdateHost(source, scenes, autoCheck: true, autoDownload: true));
            LockScreenHosting.IsHosted = () => false;

            var window = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            var updateService = IAppHost.GetRequiredService<IAppUpdateService>();
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.ReadyToInstall);
            Drain(window);

            var host = (WindowToastHost)OnWindow(window, () => window.Content!);
            var originalToast = host.Toasts.Messages[0];
            OnWindow(window, () =>
            {
                Check(host.Frame.Navigate(typeof(ScenePreviewPage)), "Could not navigate to ScenePreviewPage.");
                ((ScenePreviewPage)host.Frame.Content!).Load();
            });
            Drain(window);
            Check(!originalToast.IsOpen && host.Toasts.Messages.Count == 0,
                "ScenePreviewPage did not clear existing update toast.");

            OnWindow(window, () =>
            {
                ((ScenePreviewPage)host.Frame.Content!).Unload();
                host.Frame.Navigate(typeof(SceneManagerPage));
            });
            Drain(window);
            Check(host.Toasts.Messages.Count == 1 && !ReferenceEquals(host.Toasts.Messages[0], originalToast) &&
                  host.Toasts.Messages[0].IsOpen && host.Toasts.Messages[0].Title == "更新已准备就绪",
                "Returning from ScenePreviewPage did not recreate a fresh ready-to-install toast.");

            await app.ExitAsync();
        });

        await runAsync("Downloading and deploying update toasts stay open without auto-close, allow manual close, and stay dismissed within the same status", async () =>
        {
            var downloadProgressGate = new TaskCompletionSource();
            var downloadCompleteGate = new TaskCompletionSource<StoreUpdateOperationState>();
            var deployProgressGate = new TaskCompletionSource();
            var deployCompleteGate = new TaskCompletionSource<StoreUpdateOperationState>();
            var source = new FakeStoreUpdateSource
            {
                CanSilentlyDownload = true,
                NextCheckResult = new FakeUpdateBatch(hasMandatoryUpdate: false),
                DownloadHandler = async (_, progress, _) =>
                {
                    progress?.Report(new StoreUpdateDownloadProgress(0.25, false, StoreUpdateOperationState.Downloading, 25, 100));
                    await downloadProgressGate.Task;
                    progress?.Report(new StoreUpdateDownloadProgress(0.75, false, StoreUpdateOperationState.Downloading, 75, 100));
                    return await downloadCompleteGate.Task;
                },
                DeployHandler = async (_, progress, _) =>
                {
                    progress?.Report(new StoreUpdateDownloadProgress(0.2, true, StoreUpdateOperationState.Deploying, 20, 100));
                    await deployProgressGate.Task;
                    progress?.Report(new StoreUpdateDownloadProgress(0.8, true, StoreUpdateOperationState.Deploying, 80, 100));
                    return await deployCompleteGate.Task;
                }
            };
            var scenes = new RecordingSceneService();
            var app = new App(() => BuildUpdateHost(source, scenes, autoCheck: true, autoDownload: true));
            LockScreenHosting.IsHosted = () => false;

            var window = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            var updateService = IAppHost.GetRequiredService<IAppUpdateService>();
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.Downloading &&
                                       Math.Abs(updateService.CurrentState.DownloadProgress - 0.25) < 0.01);
            Drain(window);

            var host = (WindowToastHost)OnWindow(window, () => window.Content!);
            Check(host.Toasts.Messages.Count == 1, "Expected downloading toast.");
            var downloadingToast = host.Toasts.Messages[0];
            Check(!downloadingToast.AutoClose && downloadingToast.CanUserClose,
                "Downloading toast must be non-auto-closing and user-closable.");

            OnWindow(window, downloadingToast.Close);
            Drain(window);
            Check(host.Toasts.Messages.Count == 0, "Manually closing downloading toast did not remove it.");

            downloadProgressGate.SetResult();
            await WaitUntilAsync(() => Math.Abs(updateService.CurrentState.DownloadProgress - 0.75) < 0.01);
            Drain(window);
            Check(host.Toasts.Messages.Count == 0,
                "Subsequent download progress updates reopened a user-dismissed downloading toast.");

            downloadCompleteGate.SetResult(StoreUpdateOperationState.Completed);
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.ReadyToInstall);
            Drain(window);
            Check(host.Toasts.Messages.Count == 1 && host.Toasts.Messages[0].Title == "更新已准备就绪",
                "Transitioning to ReadyToInstall did not display ready toast after downloading toast was dismissed.");

            var readyToast = host.Toasts.Messages[0];
            OnWindow(window, () => ((Button)readyToast.ActionContent!).RaiseClick());
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.Deploying);
            Drain(window);

            Check(host.Toasts.Messages.Count == 1, "Expected deploying toast.");
            var deployingToast = host.Toasts.Messages[0];
            Check(!deployingToast.AutoClose && deployingToast.CanUserClose,
                "Deploying toast must be non-auto-closing and user-closable.");

            OnWindow(window, deployingToast.Close);
            Drain(window);
            Check(host.Toasts.Messages.Count == 0, "Manually closing deploying toast did not remove it.");

            deployProgressGate.SetResult();
            await Task.Delay(20);
            Drain(window);
            Check(host.Toasts.Messages.Count == 0,
                "Subsequent deploy progress updates reopened a user-dismissed deploying toast.");

            deployCompleteGate.SetResult(StoreUpdateOperationState.Completed);
            await WaitUntilAsync(() => updateService.CurrentState.Status == AppUpdateStatus.UpToDate);
            await app.ExitAsync();
        });
    }

    private static IHost BuildUpdateHost(
        FakeStoreUpdateSource source,
        RecordingSceneService scenes,
        bool autoCheck = true,
        bool autoDownload = true,
        Action? onSettingsSave = null)
    {
        ConfigureFileHelper.SaveConfig(SettingsPath, new Settings
        {
            AutoCheckUpdates = autoCheck,
            AutoDownloadUpdates = autoDownload
        });

        return new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton<IHostLifetime, UwpHostLifetime>();
                services.AddSingleton(_ => new SettingsService(
                    new CallbackSettingsLogger(onSettingsSave),
                    SettingsPath));
                services.AddSingleton<ISceneService>(scenes);
                services.AddSingleton<IStoreUpdateSource>(source);
                services.AddSingleton<AppUpdateService>();
                services.AddSingleton<IAppUpdateService>(provider => provider.GetRequiredService<AppUpdateService>());
            })
            .Build();
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 4000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Timed out waiting for asynchronous update condition.");
            }

            await Task.Delay(5);
        }
    }

    private static void Drain(Window window) => OnWindow(window, window.Dispatcher.Drain);

    private static void OnWindow(Window window, Action action)
    {
        var previous = Window.Current;
        Window.Current = window;
        try
        {
            action();
        }
        finally
        {
            Window.Current = previous;
        }
    }

    private static T OnWindow<T>(Window window, Func<T> action)
    {
        var previous = Window.Current;
        Window.Current = window;
        try
        {
            return action();
        }
        finally
        {
            Window.Current = previous;
        }
    }

    private static async Task OnWindowAsync(Window window, Func<Task> action)
    {
        var previous = Window.Current;
        Window.Current = window;
        try
        {
            await action();
        }
        finally
        {
            Window.Current = previous;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class FakeUpdateBatch(bool hasMandatoryUpdate, int packageCount = 1) : IStoreUpdatePackageBatch
    {
        public int PackageCount { get; } = packageCount;
        public bool HasMandatoryUpdate { get; } = hasMandatoryUpdate;
        public IReadOnlyList<string> PackageFamilyNames { get; } = ["HelloWRC.Dev.OhMyLockScreen_test"];
    }

    private sealed class FakeStoreUpdateSource : IStoreUpdateSource
    {
        public Uri StorePageUri { get; } = new("ms-windows-store://pdp/?ProductId=9PNH2X9K2V25");
        public bool CanSilentlyDownload { get; set; }
        public Func<CancellationToken, Task<bool>>? CapabilityHandler { get; set; }
        public IStoreUpdatePackageBatch? NextCheckResult { get; set; }
        public Exception? CheckException { get; set; }
        public Func<IStoreUpdatePackageBatch, IProgress<StoreUpdateDownloadProgress>?, CancellationToken, Task<StoreUpdateOperationState>>? DownloadHandler { get; set; }
        public Func<IStoreUpdatePackageBatch, IProgress<StoreUpdateDownloadProgress>?, CancellationToken, Task<StoreUpdateOperationState>>? DeployHandler { get; set; }

        public int CheckCalls { get; private set; }
        public int DownloadCalls { get; private set; }
        public int DeployCalls { get; private set; }
        public int OpenStoreCalls { get; private set; }
        public Uri? LastOpenedStoreUri { get; private set; }

        public Task<bool> CanSilentlyDownloadUpdatesAsync(CancellationToken cancellationToken = default) =>
            CapabilityHandler is not null
                ? CapabilityHandler(cancellationToken)
                : Task.FromResult(CanSilentlyDownload);

        public Task<IStoreUpdatePackageBatch?> CheckUpdatesAsync(CancellationToken cancellationToken = default)
        {
            CheckCalls++;
            if (CheckException is not null)
            {
                return Task.FromException<IStoreUpdatePackageBatch?>(CheckException);
            }

            return Task.FromResult(NextCheckResult);
        }

        public Task<StoreUpdateOperationState> DownloadUpdatesAsync(
            IStoreUpdatePackageBatch batch,
            IProgress<StoreUpdateDownloadProgress>? progress,
            CancellationToken cancellationToken = default)
        {
            DownloadCalls++;
            return DownloadHandler is not null
                ? DownloadHandler(batch, progress, cancellationToken)
                : Task.FromResult(StoreUpdateOperationState.Completed);
        }

        public Task<StoreUpdateOperationState> DeployUpdatesAsync(
            IStoreUpdatePackageBatch batch,
            IProgress<StoreUpdateDownloadProgress>? progress,
            CancellationToken cancellationToken = default)
        {
            DeployCalls++;
            return DeployHandler is not null
                ? DeployHandler(batch, progress, cancellationToken)
                : Task.FromResult(StoreUpdateOperationState.Completed);
        }

        public Task<bool> OpenStorePageAsync()
        {
            OpenStoreCalls++;
            LastOpenedStoreUri = StorePageUri;
            return Task.FromResult(true);
        }
    }

    private sealed class CallbackSettingsLogger(Action? onSave) : ILogger<SettingsService>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Information && formatter(state, exception).StartsWith("写入应用设置：", StringComparison.Ordinal))
            {
                onSave?.Invoke();
            }
        }
    }

    private sealed class RecordingSceneService(Action? onFlush = null) : ISceneService
    {
        public string ScenesPath { get; } = Path.Combine(ApplicationData.Current.LocalFolder.Path, "Scenes");
        public Guid ActiveSceneId { get; set; }
        public IReadOnlyList<string> LoadErrors { get; } = [];

        public event EventHandler<SceneChangedEventArgs>? SceneSaved
        {
            add { }
            remove { }
        }

        public event EventHandler<SceneChangedEventArgs>? ActiveSceneChanged
        {
            add { }
            remove { }
        }

        public event EventHandler<SceneChangedEventArgs>? SaveFailed
        {
            add { }
            remove { }
        }

        public void Initialize() { }
        public void Reload() { }
        public IReadOnlyList<SceneInfo> GetScenes() => [];
        public SceneInfo? TryGetCachedSceneInfo(Guid id) => null;
        public Task<IReadOnlyList<Guid>> EnumerateSceneIdsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Guid>>([]);
        public Task<SceneInfo?> LoadSceneInfoAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<SceneInfo?>(null);
        public IReadOnlyList<SceneInfo> CompleteAsyncSceneListLoad() => [];
        public string GetSceneDirectory(Guid id) => ScenesPath;
        public bool HasPendingChanges(Guid id) => false;
        public Exception? GetSaveError(Guid id) => null;
        public SceneSettings Load(Guid id) => throw new NotSupportedException();
        public SceneSettings Create(string name) => throw new NotSupportedException();
        public SceneSettings Duplicate(Guid id) => throw new NotSupportedException();
        public void Delete(Guid id) { }
        public void SetActive(Guid id) { }
        public Task ExportAsync(Guid id, Stream destination, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<SceneSettings> ImportAsync(Stream source, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void QueueSave(SceneSettings scene) { }
        public void FlushPending() => onFlush?.Invoke();
    }
}
