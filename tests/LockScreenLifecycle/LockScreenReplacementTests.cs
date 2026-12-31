using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen;
using OhMyLockScreen.Controls.Settings;
using OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Models.LockScreenProvider;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.FutariNo.Models;
using OhMyLockScreen.FutariNo.Services.LockScreenProvider;
using OhMyLockScreen.Hosting;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.LockScreenProvider;
using OhMyLockScreen.Shared.Controls.UI;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Windows.UI.Xaml;

internal static class LockScreenReplacementTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    internal static void Run(Action<string, Action> run)
    {
        run("Lock-screen registry queries both views for the current provider", () =>
        {
            const string expectedAumId = "dev.test!App";
            const string anotherAumId = "other.app!App";
            var view64 = new FakeRegistryView(anotherAumId);
            var view32 = new FakeRegistryView();
            var registry = new LockScreenRegistryAccess(
                [view64, view32],
                @"Software\Test\Lock Screen",
                "LockAppAumId");

            Check(
                registry.Read(expectedAumId) == new LockScreenRegistryState(false, anotherAumId),
                "An unrelated provider was incorrectly detected as enabled.");

            view32.Value = "DEV.TEST!App";
            Check(registry.Read(expectedAumId).IsEnabled, "Legacy 32-bit provider was not detected.");

            view32.Value = null;
            view64.Value = expectedAumId;
            Check(registry.Read(expectedAumId).IsEnabled, "64-bit provider was not detected.");
        });

        run("Provider eligibility matches the UAC policy and current token", () =>
        {
            Check(LockScreenEnvironment.Evaluate(true, false, false, false) == null &&
                  LockScreenEnvironment.Evaluate(true, true, true, false) == null, "Filtered users were blocked.");
            Check(LockScreenEnvironment.Evaluate(false, false, false, false)!.Contains("UAC") &&
                  LockScreenEnvironment.Evaluate(true, true, false, false)!.Contains("Administrator"),
                "UAC or Administrator policy was ignored.");
            var both = LockScreenEnvironment.Evaluate(false, true, false, true)!;
            Check(both.Contains("UAC") && both.Contains("，且") && both.Contains("Administrator") &&
                  !both.Contains("重启") && LockScreenEnvironment.Evaluate(true, false, true, true)!.Contains("重启"),
                "Policy reasons and unfiltered token lost their precedence.");
            if (OperatingSystem.IsWindows())
            {
                Check(LockScreenEnvironment.IsBuiltInAdministrator(new("S-1-5-21-1-2-3-500")) &&
                      !LockScreenEnvironment.IsBuiltInAdministrator(new("S-1-5-21-1-2-3-1001")),
                    "Built-in Administrator was not identified by SID.");
            }
        });

        run("Provider changes verify both views and preserve external selections on disable", () =>
        {
            var first = new FakeRegistryView();
            var second = new FakeRegistryView("other");
            var registry = new LockScreenRegistryAccess([first, second], "key", "name");
            Check(registry.SetEnabled("omls", true).IsEnabled && first.Value == "omls" && second.Value == "omls",
                "Enable did not write both views.");
            first.Value = "external";
            Check(!registry.SetEnabled("omls", false).IsEnabled && first.Value == "external" &&
                  second.Value == LockScreenProviderProtocol.DefaultLockAppAumId, "Disable replaced an external choice.");
            registry.SetEnabled("omls", false);
            Check(first.Writes == 1 && second.Writes == 2, "Stale disable wrote to the registry.");
        });

        run("Failed registry verification restores missing and existing values without undoing concurrent writes", () =>
        {
            foreach (var original in new string?[] { null, "previous", "concurrent" })
            {
                var first = new FakeRegistryView(original);
                var second = new FakeRegistryView("other")
                {
                    IgnoreWrites = true,
                    BeforeWrite = () =>
                    {
                        if (original == "concurrent")
                        {
                            first.Value = "external";
                        }
                    }
                };
                var registry = new LockScreenRegistryAccess([first, second], "key", "name");
                try
                {
                    registry.SetEnabled("omls", true);
                    throw new Exception("Partial registration was reported as successful.");
                }
                catch (InvalidOperationException)
                {
                    Check(first.Value == (original == "concurrent" ? "external" : original) && second.Value == "other",
                        "Failed write did not restore the original registry state.");
                }
            }
        });

        run("FutariNo rechecks eligibility and recovers only our activation after writes", () =>
        {
            var view = new FakeRegistryView();
            string? warning = null;
            var recovered = new List<string>();
            var restarts = 0;
            ShellExperienceRecoveryResult result = new(false, 0, false, false, [], "clean");
            LockScreenProviderResponse Execute(LockScreenProviderOperation operation) =>
                LockScreenProviderCommand.Execute(new("id", operation), "omls",
                    new([view], "key", "name"), true, () => warning, target =>
                    {
                        recovered.Add(target);
                        return result;
                    }, () => ++restarts == 1);

            Check(Execute(LockScreenProviderOperation.Query).EnableWarning == null, "Initial query failed.");
            warning = "blocked";
            Check(Execute(LockScreenProviderOperation.Enable) is { Success: false, EnableWarning: "blocked" } &&
                  view.Writes == 0 && recovered.Count == 0, "A stale eligibility result allowed enable.");
            warning = null;
            Check(Execute(LockScreenProviderOperation.Enable) is { IsEnabled: true, NeedsExplorerRestart: false },
                "A clean route unnecessarily requested Explorer restart.");
            warning = "blocked";
            result = new(false, -1, false, false, [], "failed");
            Check(Execute(LockScreenProviderOperation.Disable) is
                  { Success: true, IsEnabled: false, EnableWarning: "blocked", NeedsExplorerRestart: true } &&
                  view.Value == LockScreenProviderProtocol.DefaultLockAppAumId && restarts == 0,
                "Recovery failure rolled back disable or restarted Explorer without consent.");
            Check(Execute(LockScreenProviderOperation.RestartExplorer).Success && restarts == 1,
                "Confirmed restart was not routed independently.");
            warning = null;
            result = new(true, 0, true, false, [1], "recovered");
            Check(!Execute(LockScreenProviderOperation.Enable).NeedsExplorerRestart &&
                  recovered.SequenceEqual(["omls", "omls", "omls"]), "Wrong recovery target or redundant restart.");
        });

        run("Systems without key exclusions can query but cannot write either provider state", () =>
        {
            var view = new FakeRegistryView();
            LockScreenProviderResponse Execute(LockScreenProviderOperation operation) =>
                LockScreenProviderCommand.Execute(new("id", operation), "omls",
                    new([view], "key", "name"), false, () => null,
                    _ => throw new Exception("Unexpected activation recovery."),
                    () => throw new Exception("Unexpected Explorer restart."));

            Check(!Execute(LockScreenProviderOperation.Enable).Success, "Legacy enable succeeded.");
            view.Value = "omls";
            Check(Execute(LockScreenProviderOperation.Query) is { Success: true, IsEnabled: true },
                "The external provider selection was not detected.");
            Check(!Execute(LockScreenProviderOperation.Disable).Success && view.Writes == 0,
                "Legacy provider changes must not write to a private registry hive.");
        });

        run("Legacy setup and settings guide users to LockScreenSwitcher and recheck external changes", () =>
        {
            foreach (var setup in new[] { false, true })
            {
                var enabled = false;
                var client = new FakeClient(_ => Task.FromResult(Response(enabled, true)));
                var control = new LockScreenProviderControl(new LockScreenReplacementService(client), false)
                {
                    IsSetup = setup
                };
                var completed = 0;
                control.SetupCompleted += (_, _) => completed++;
                control.Load();
                if (setup)
                {
                    control.BeginSetup();
                }

                Check(control.ProviderCard.Visibility == (setup ? Visibility.Collapsed : Visibility.Visible) &&
                      control.LegacySetupCard.Visibility == (setup ? Visibility.Visible : Visibility.Collapsed) &&
                      control.SwitcherLink.Visibility == Visibility.Visible &&
                      control.ProviderToggle.Visibility == Visibility.Collapsed &&
                      control.EnableButton.Visibility == Visibility.Collapsed &&
                      control.NotNowButton.IsEnabled && completed == 0, "Legacy actions were incorrect.");
                enabled = true;
                Window.Current.Activate();
                Check(control.ProviderCard.IsExpanded == !setup, "Legacy provider expansion did not respect setup mode.");
                Check(completed == (setup ? 1 : 0) && control.ProviderCard.Description.Contains("Windows 默认锁屏") &&
                      client.Operations.SequenceEqual([LockScreenProviderOperation.Query, LockScreenProviderOperation.Query]),
                    "Returning from the switcher did not refresh the provider without writes.");
                control.Unload();
            }
        });

        run("Provider settings expand on enable and preserve manual collapse across refreshes", () =>
        {
            var enabled = true;
            var client = new FakeClient(operation =>
            {
                enabled = operation switch
                {
                    LockScreenProviderOperation.Enable => true,
                    LockScreenProviderOperation.Disable => false,
                    _ => enabled
                };
                return Task.FromResult(Response(enabled, true));
            });
            var control = new LockScreenProviderControl(new LockScreenReplacementService(client));
            control.Load();
            Check(control.ProviderCard.IsExpanded, "An already enabled provider should start expanded.");
            control.ProviderCard.IsExpanded = false;
            Window.Current.Activate();
            Check(!control.ProviderCard.IsExpanded, "Refreshing the same state undid manual collapse.");
            control.ProviderToggle.IsOn = false;
            control.ProviderToggle.IsOn = true;
            Check(control.ProviderCard.IsExpanded, "Turning on the provider did not expand its settings.");
            control.ProviderToggle.IsOn = false;
            Check(!control.ProviderCard.IsExpanded, "Turning off the provider did not collapse its settings.");
            control.Unload();
        });

        run("Provider settings allow disable even while the environment blocks enable", () =>
        {
            var enabled = false;
            string? warning = null;
            var client = new FakeClient(operation =>
            {
                if (operation == LockScreenProviderOperation.Disable)
                {
                    enabled = false;
                }

                return Task.FromResult(Response(enabled, true) with { EnableWarning = warning });
            });
            var control = new LockScreenProviderControl(new LockScreenReplacementService(client));
            control.Load();
            Check(control.ProviderToggle.IsEnabled && !control.ProviderToggle.IsOn && !control.EnvironmentWarning.IsOpen,
                "Supported environment did not allow enable.");
            enabled = true;
            Window.Current.Activate();
            Check(control.ProviderToggle.IsEnabled && control.ProviderToggle.IsOn && !control.EnvironmentWarning.IsOpen,
                "External enable was not reflected.");
            warning = "blocked";
            Window.Current.Activate();
            Check(control.ProviderToggle.IsEnabled && control.ProviderToggle.IsOn &&
                  control.EnvironmentWarning is { IsOpen: true, Message: "blocked" }, "Disable was blocked.");
            control.ProviderToggle.IsOn = false;
            Check(!control.ProviderToggle.IsEnabled && !control.ProviderToggle.IsOn && control.EnvironmentWarning.IsOpen &&
                  client.Operations.Last() == LockScreenProviderOperation.Disable, "Re-enable was not blocked.");
            control.Unload();
            Check(Window.Current.ActivationSubscribers == 0 && Window.Current.ClosedSubscribers == 0,
                "Settings leaked a window subscription.");
        });

        run("Failed changes requery the provider and unreadable state offers a retry", () =>
        {
            var host = new WindowToastHost(Window.Current, new Windows.UI.Xaml.Controls.Frame());
            Window.Current.Content = host;
            var readable = true;
            var client = new FakeClient(operation =>
                Task.FromResult(Response(true, readable && operation == LockScreenProviderOperation.Query)));
            var control = new LockScreenProviderControl(new LockScreenReplacementService(client)) { VisualParent = host.Frame };
            control.Load();
            control.ProviderToggle.IsOn = false;
            Check(control.ProviderToggle.IsOn && control.ProviderToggle.IsEnabled && host.Toasts.Messages.Count == 1 &&
                  client.Operations.SequenceEqual([LockScreenProviderOperation.Query, LockScreenProviderOperation.Disable,
                      LockScreenProviderOperation.Query]), "Failed disable lost the confirmed state.");
            readable = false;
            Window.Current.Activate();
            Check(control.ProviderToggle.Visibility == Visibility.Collapsed && control.EnvironmentWarning.IsOpen &&
                  control.RetryButton.Visibility == Visibility.Visible, "Unknown state was shown as disabled.");
            readable = true;
            control.RetryButton.RaiseClick();
            Check(control.ProviderToggle.Visibility == Visibility.Visible && control.ProviderToggle.IsOn &&
                  !control.EnvironmentWarning.IsOpen, "Retry did not restore the actual state.");
            control.Unload();
        });

        run("OOBE checks only on entry, skips existing providers and allows skipping warnings", () =>
        {
            foreach (var enabled in new[] { true, false })
            {
                var completed = 0;
                var client = new FakeClient(_ => Task.FromResult(Response(enabled, true) with { EnableWarning = "blocked" }));
                var control = new LockScreenProviderControl(new LockScreenReplacementService(client)) { IsSetup = true };
                control.SetupCompleted += (_, _) => completed++;
                control.Load();
                Check(client.Operations.IsEmpty, "Hidden setup started a provider query.");
                control.BeginSetup();
                if (!enabled)
                {
                    Check(completed == 0 && control.EnvironmentWarning.IsOpen && !control.EnableButton.IsEnabled &&
                          control.NotNowButton.IsEnabled, "Blocked setup cannot be skipped.");
                    control.NotNowButton.RaiseClick();
                }

                Check(completed == 1 && client.Operations.SequenceEqual([LockScreenProviderOperation.Query]),
                    "OOBE did not complete without writes.");
                control.Unload();
            }
        });

        run("OOBE enable preserves the selection across Explorer confirmation, cancellation and failure", () =>
        {
            foreach (var confirm in new[] { false, true })
            {
                var host = new WindowToastHost(Window.Current, new Windows.UI.Xaml.Controls.Frame());
                Window.Current.Content = host;
                var client = new FakeClient(operation => Task.FromResult(operation switch
                {
                    LockScreenProviderOperation.Query => Response(false, true),
                    LockScreenProviderOperation.Enable => Response(true, true) with { NeedsExplorerRestart = true },
                    LockScreenProviderOperation.RestartExplorer => Response(false, false),
                    _ => throw new Exception("Unexpected operation.")
                }));
                var control = new LockScreenProviderControl(new LockScreenReplacementService(client))
                {
                    IsSetup = true,
                    VisualParent = host.Frame
                };
                var completed = 0;
                control.SetupCompleted += (_, _) => completed++;
                control.RestartExplorerDialog.DeferShow = true;
                control.Load();
                control.BeginSetup();
                control.EnableButton.RaiseClick();
                Window.Current.Activate();
                Check(completed == 0 && !control.NotNowButton.IsEnabled && !control.EnableButton.IsEnabled &&
                      client.Operations.Count == 2 && control.RestartExplorerDialog.ShowCalls == 1,
                    "OOBE completed before confirmation or activation interrupted a change.");
                control.RestartExplorerDialog.Complete(confirm
                    ? Windows.UI.Xaml.Controls.ContentDialogResult.Primary
                    : Windows.UI.Xaml.Controls.ContentDialogResult.None);
                Check(completed == 1 && control.ProviderToggle.IsOn &&
                      client.Operations.Contains(LockScreenProviderOperation.RestartExplorer) == confirm &&
                      host.Toasts.Messages.Count == (confirm ? 1 : 0), "Explorer fallback lost the saved selection.");
                control.Unload();
            }
        });

        run("Late provider checks cannot overwrite a newer query or update an unloaded view", () =>
        {
            var pending = new TaskCompletionSource<LockScreenProviderResponse>();
            var latest = new TaskCompletionSource<LockScreenProviderResponse>();
            var queries = new Queue<Task<LockScreenProviderResponse>>(
                [pending.Task, Task.FromResult(Response(true, true)), latest.Task]);
            var control = new LockScreenProviderControl(new LockScreenReplacementService(new FakeClient(_ => queries.Dequeue())));
            control.Load();
            Window.Current.Activate();
            pending.SetResult(Response(false, true));
            Check(control.ProviderToggle.IsOn, "An older query overwrote the current state.");
            Window.Current.Activate();
            control.Unload();
            latest.SetResult(Response(false, true));
            Check(control.ProviderToggle.IsOn, "A late query updated the unloaded view.");
        });

        run("Compatibility unlock mode defaults off and persists", () =>
        {
            var path = Path.Combine(
                ApplicationData.Current.LocalFolder.Path,
                "CompatibilityUnlockMode.json");
            var settings = new Settings();
            Check(!settings.CompatibilityUnlockMode, "Compatibility unlock mode was enabled by default.");

            settings.CompatibilityUnlockMode = true;
            ConfigureFileHelper.SaveConfig(path, settings);

            var loaded = ConfigureFileHelper.LoadConfig<Settings>(path);
            Check(loaded.CompatibilityUnlockMode, "Compatibility unlock mode was not persisted.");
        });

        run("Lock-screen unlock signal sets a test event without touching the real host event", () =>
        {
            Check(
                LockAppHostGlobalUnlockSignal.DefaultEventName == @"Local\LockAppHostGlobalUnlockEvent",
                "The production unlock event name changed.");
            var eventName = $"Local\\OhMyLockScreen.Tests.{Guid.NewGuid():N}";
            using var expectedEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            var signal = new LockAppHostGlobalUnlockSignal(eventName);

            Check(signal.TrySignal(out var errorCode), $"Test unlock event was not signaled: {errorCode}.");
            Check(errorCode == 0 && expectedEvent.WaitOne(0), "Test unlock event was not observed.");
        });

        run("Lock-screen helper maps unlock signals to protocol responses", () =>
        {
            var eventName = $"Local\\OhMyLockScreen.Tests.{Guid.NewGuid():N}";
            using var expectedEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            var request = new LockScreenProviderRequest("unlock", LockScreenProviderOperation.Unlock);

            var success = LockScreenUnlockCommand.Execute(
                request,
                new LockAppHostGlobalUnlockSignal(eventName));
            Check(
                success is { Success: true, IsEnabled: false, Value: null, Error: null } &&
                expectedEvent.WaitOne(0),
                "Successful unlock response or event was incorrect.");

            var missingName = $"Local\\OhMyLockScreen.Tests.{Guid.NewGuid():N}";
            var failure = LockScreenUnlockCommand.Execute(
                request,
                new LockAppHostGlobalUnlockSignal(missingName));
            Check(
                failure is { Success: false, IsEnabled: false, Value: null } &&
                !string.IsNullOrWhiteSpace(failure.Error),
                "Missing unlock event did not produce a diagnostic failure.");
        });
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> runAsync)
    {
        await runAsync("Unlock RPC records the receive latency for each request", async () =>
        {
            var directory = Path.Combine(
                ApplicationData.Current.LocalFolder.Path,
                LockScreenProviderProtocol.DiagnosticDirectoryName);
            Directory.CreateDirectory(directory);
            var logPath = Path.Combine(directory, LockScreenProviderProtocol.UnlockLatencyFileName);
            var expectedEntries = new List<string>();
            for (var i = 0; i < 2; ++i)
            {
                var startTimestamp = Stopwatch.GetTimestamp();
                var request = new LockScreenProviderRequest(Guid.NewGuid().ToString("N"), LockScreenProviderOperation.Unlock)
                {
                    UnlockStartTimestamp = startTimestamp
                };
                var receivedTimestamp = Stopwatch.GetTimestamp();
                await LockScreenUnlockCommand.TryAppendReceiveLatencyAsync(directory, request, receivedTimestamp);
                var elapsed = Stopwatch.GetElapsedTime(startTimestamp, receivedTimestamp);
                expectedEntries.Add(FormattableString.Invariant(
                    $"Transport=Rpc RequestId={request.RequestId} LatencyMs={elapsed.TotalMilliseconds:F3}"));
            }

            var lines = await File.ReadAllLinesAsync(logPath);
            Check(lines.Length == 2 && lines[0].EndsWith(expectedEntries[0], StringComparison.Ordinal) &&
                lines[1].EndsWith(expectedEntries[1], StringComparison.Ordinal), "Latency log did not retain both requests.");
        });

        await runAsync("Unlock prepares the shared connection and submits only once on dismissal", async () =>
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var prepares = 0;
            var client = new FakeClient(_ => Task.FromResult(Response(false, success: true)));
            using var settings = CreateSettingsService();
            var service = new LockScreenUnlockService(settings, client, NullLogger<LockScreenUnlockService>.Instance, token =>
            {
                prepares++;
                Check(token.CanBeCanceled, "The connection had no timeout.");
                return ready.Task;
            });

            var send = service.PrepareUnlock();
            Check(prepares == 1 && client.Operations.IsEmpty, "Connection preparation sent an unlock.");
            var beforeSend = Stopwatch.GetTimestamp();
            var operation = send();
            var afterSend = Stopwatch.GetTimestamp();
            Check(ReferenceEquals(operation, send()) && !operation.IsCompleted && client.Operations.IsEmpty,
                "An early unload duplicated the request or bypassed connection preparation.");
            ready.SetResult();
            Check(await operation && client.Operations.SequenceEqual([LockScreenProviderOperation.Unlock]),
                "The prepared unlock did not complete exactly once.");
            Check(client.UnlockStartTimestamp is long timestamp && timestamp >= beforeSend && timestamp <= afterSend,
                "Connection wait changed the submission timestamp.");
        });

        await runAsync("Lost connectivity before submission falls back to exit without launching another helper", async () =>
        {
            var launches = 0;
            Windows.ApplicationModel.FullTrustProcessLauncher.Launch = _ =>
            {
                ++launches;
                return Task.CompletedTask;
            };
            var client = new FakeClient(_ => throw new InvalidOperationException("No RPC should be sent."));
            using var settings = CreateSettingsService();
            var service = new LockScreenUnlockService(settings, client, NullLogger<LockScreenUnlockService>.Instance,
                _ => throw new RpcUnavailableException("Simulated connection failure."));

            var send = service.PrepareUnlock();
            Check(!await send() && client.Operations.IsEmpty && launches == 0,
                "The failed connection caused a fallback request.");
        });

        await runAsync("A connection that never completes cannot block dismissal", async () =>
        {
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var client = new FakeClient(_ => throw new InvalidOperationException("No RPC should be sent."));
            using var settings = CreateSettingsService();
            var service = new LockScreenUnlockService(settings, client, NullLogger<LockScreenUnlockService>.Instance,
                _ => pending.Task);

            Check(!await service.PrepareUnlock()().WaitAsync(TimeSpan.FromSeconds(5)) && client.Operations.IsEmpty,
                "The stalled connection did not fall back to exit.");
        });

        await runAsync("A lost RPC reply does not replay a submitted unlock or provider change", async () =>
        {
            var client = new FakeClient(_ => throw new IOException("Reply lost after submission."));
            using var settings = CreateSettingsService();
            var service = CreateUnlockService(settings, client);
            var send = service.PrepareUnlock();
            Check(!await send() && !await send(), "Unlock returned success after a lost reply.");

            var provider = new LockScreenReplacementService(client);
            foreach (var change in new Func<Task>[] { () => provider.SetEnabledAsync(true), provider.RestartExplorerAsync })
            {
                try
                {
                    await change();
                    throw new Exception("A lost provider reply was reported as success.");
                }
                catch (IOException)
                {
                }
            }

            Check(client.Operations.SequenceEqual([
                LockScreenProviderOperation.Unlock,
                LockScreenProviderOperation.Enable,
                LockScreenProviderOperation.RestartExplorer
            ]), "A lost RPC reply replayed a system operation.");
            var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, LockScreenProviderProtocol.DiagnosticDirectoryName);
            var diagnostic = await File.ReadAllTextAsync(Path.Combine(directory, LockScreenProviderProtocol.ClientDiagnosticFileName));
            Check(diagnostic.Contains("Operation=RestartExplorer") && !File.Exists(Path.Combine(directory, "request.json")) &&
                !File.Exists(Path.Combine(directory, "response.json")), "Unexpected client diagnostics or control files.");
        });

        await runAsync("A pending provider operation does not block an unlock", async () =>
        {
            var pending = new TaskCompletionSource<LockScreenProviderResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            var client = new FakeClient(operation => operation == LockScreenProviderOperation.Unlock
                ? Task.FromResult(Response(false, true))
                : pending.Task);
            var restart = new LockScreenReplacementService(client).RestartExplorerAsync();
            using var settings = CreateSettingsService();
            Check(await CreateUnlockService(settings, client).PrepareUnlock()().WaitAsync(TimeSpan.FromSeconds(1)) &&
                !restart.IsCompleted, "An unrelated system operation blocked the unlock.");
            pending.SetResult(Response(false, true));
            await restart;
        });

        await runAsync("Lock-screen status reflects the latest helper query", async () =>
        {
            var enabled = false;
            var client = new FakeClient(_ => Task.FromResult(Response(enabled, success: true)));
            var service = new LockScreenReplacementService(client);

            Check(!await service.IsEnabledAsync(), "Disabled status was not returned.");
            enabled = true;
            Check(await service.IsEnabledAsync(), "External selection was not detected on the next query.");
            Check(
                client.Operations.SequenceEqual([
                    LockScreenProviderOperation.Query,
                    LockScreenProviderOperation.Query
                ]),
                "Unexpected helper operation.");
        });

        await runAsync("A failed lock-screen query surfaces the helper error", async () =>
        {
            var client = new FakeClient(_ => Task.FromResult(Response(false, success: false)));
            var service = new LockScreenReplacementService(client);

            try
            {
                await service.IsEnabledAsync();
            }
            catch (InvalidOperationException exception) when (exception.Message == "test failure")
            {
                return;
            }

            throw new Exception("Query failure was not reported.");
        });

        await runAsync("System unlock uses the helper and reports success", async () =>
        {
            var client = new FakeClient(operation => Task.FromResult(
                Response(false, success: operation == LockScreenProviderOperation.Unlock)));
            using var settings = CreateSettingsService();
            var service = CreateUnlockService(settings, client);

            Check(await service.TryUnlockAsync(), "Successful system unlock was not reported.");
            Check(
                client.Operations.SequenceEqual([LockScreenProviderOperation.Unlock]),
                "System unlock did not use the unlock helper operation.");
        });

        await runAsync("Compatibility unlock bypasses the helper and requests the legacy exit", async () =>
        {
            var client = new FakeClient(_ => throw new InvalidOperationException("Helper must not run."));
            using var settings = CreateSettingsService();
            settings.Settings.CompatibilityUnlockMode = true;
            var prepares = 0;
            var service = new LockScreenUnlockService(settings, client, NullLogger<LockScreenUnlockService>.Instance, _ =>
            {
                ++prepares;
                return Task.CompletedTask;
            });

            Check(!await service.PrepareUnlock()(), "Compatibility mode did not request the legacy exit.");
            Check(prepares == 0 && client.Operations.IsEmpty, "Compatibility mode contacted the RPC host.");
        });

        await runAsync("Failed system unlock requests the legacy exit", async () =>
        {
            var client = new FakeClient(_ => Task.FromResult(Response(false, success: false)));
            using var settings = CreateSettingsService();
            var service = CreateUnlockService(settings, client);

            Check(!await service.TryUnlockAsync(), "Failed system unlock did not request the legacy exit.");
            Check(
                client.Operations.SequenceEqual([LockScreenProviderOperation.Unlock]),
                "Failed system unlock did not attempt the helper operation.");
        });

        await runAsync("System unlock exceptions request the legacy exit", async () =>
        {
            var client = new FakeClient(_ => throw new TimeoutException("simulated timeout"));
            using var settings = CreateSettingsService();
            var service = CreateUnlockService(settings, client);

            Check(!await service.TryUnlockAsync(), "System unlock exception did not request the legacy exit.");
        });

        await runAsync("An untrusted mount point falls back to exit with a warning", async () =>
        {
            var failure = new COMException("Simulated untrusted mount point.", FutariNoLaunchMonitor.ErrorUntrustedMountPointHResult);
            var client = new FakeClient(_ => throw failure);
            using var settings = CreateSettingsService();
            var logger = new RecordingLogger<LockScreenUnlockService>();
            var service = new LockScreenUnlockService(settings, client, logger, _ => throw failure);

            Check(!await service.PrepareUnlock()() && client.Operations.IsEmpty,
                "Preparation failure attempted an unlock.");
            Check(!await service.TryUnlockAsync(), "Direct RPC failure did not request the legacy exit.");
            Check(logger.Levels.SequenceEqual([LogLevel.Warning, LogLevel.Warning]),
                "An untrusted mount point should log a warning for each failed attempt.");
        });

        await runAsync("Startup FutariNo launch failure shows non-auto-closing warning toast in OOBE and on lock screen", async () =>
        {
            var app = new App(() => new HostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IHostLifetime, UwpHostLifetime>();
                    services.AddSingleton(_ => CreateSettingsService());
                    services.AddSingleton<ILogger<FutariNoLaunchMonitor>>(NullLogger<FutariNoLaunchMonitor>.Instance);
                    services.AddSingleton<FutariNoLaunchMonitor>();
                })
                .Build());

            LockScreenHosting.IsHosted = () => false;
            var desktop = new InfrastructureTests.ViewContext(useSynchronizationContext: false);
            desktop.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            FutariNoLaunchMonitor.ReportCurrentFailure(new COMException(
                "Simulated untrusted mount point.",
                FutariNoLaunchMonitor.ErrorUntrustedMountPointHResult));
            await WaitUntilAsync(() =>
            {
                desktop.Drain();
                return desktop.Window.Content is WindowToastHost { Toasts.Messages.Count: 1 };
            });

            var desktopHost = (WindowToastHost)desktop.Window.Content!;
            Check(desktopHost.Frame.Content is OhMyLockScreen.Views.OobePage, "Startup warning displaced OOBE.");
            var desktopToast = desktopHost.Toasts.Messages.Single();
            Check(desktopToast.Severity == InfoBarSeverity.Warning && !desktopToast.AutoClose,
                "Desktop FutariNo failure toast did not use non-auto-closing Warning severity.");
            Check(
                desktopToast.Message.Contains("本机宿主启动失败，部分功能将不可用：Simulated untrusted mount point.", StringComparison.Ordinal) &&
                desktopToast.Message.Contains(FutariNoLaunchMonitor.UntrustedMountPointNotice, StringComparison.Ordinal),
                $"Unexpected desktop FutariNo failure toast message: {desktopToast.Message}");

            desktop.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            Check(desktopHost.Toasts.Messages.Count == 1, "Repeated desktop activation duplicated the FutariNo warning toast.");

            LockScreenHosting.IsHosted = () => true;
            var lockWindow = Window.Current = new Window();
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            await WaitUntilAsync(() => lockWindow.Content is WindowToastHost { Toasts.Messages.Count: 1 });

            var lockHost = (WindowToastHost)lockWindow.Content!;
            var lockToast = lockHost.Toasts.Messages.Single();
            Check(lockToast.Severity == InfoBarSeverity.Warning && !lockToast.AutoClose,
                "Lock-screen FutariNo failure toast did not use non-auto-closing Warning severity.");
            Check(lockToast.Message == desktopToast.Message, "Lock-screen warning toast message differed from desktop.");

            await app.ExitAsync();
        });
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Timed out waiting for expected test state.");
            }

            await Task.Delay(20);
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        internal ConcurrentQueue<LogLevel> Levels { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Levels.Enqueue(logLevel);
    }

    private static LockScreenUnlockService CreateUnlockService(SettingsService settings, ILockScreenUnlockRpc client) =>
        new(settings, client, NullLogger<LockScreenUnlockService>.Instance, _ => Task.CompletedTask);

    private sealed class FakeRegistryView(string? value = null) : ILockScreenRegistryView
    {
        internal string? Value { get; set; } = value;

        internal bool IgnoreWrites { get; init; }
        internal Action? BeforeWrite { get; init; }
        internal int Writes { get; private set; }

        public LockScreenRegistryValue ReadValue(string keyPath, string valueName) =>
            Value == null ? default : new(Value);

        public void WriteValue(string keyPath, string valueName, LockScreenRegistryValue requested)
        {
            Writes++;
            BeforeWrite?.Invoke();
            if (!IgnoreWrites)
            {
                Value = (string?)requested.Value;
            }
        }
    }

    private static SettingsService CreateSettingsService()
    {
        var path = Path.Combine(
            ApplicationData.Current.LocalFolder.Path,
            $"Settings-{Guid.NewGuid():N}.json");
        var service = new SettingsService(NullLogger<SettingsService>.Instance, path);
        service.LoadSettingsAsync().GetAwaiter().GetResult();
        return service;
    }

    private static LockScreenProviderResponse Response(bool enabled, bool success) =>
        new("request", success, enabled, enabled ? "test-aumid" : null, success ? null : "test failure");

    private sealed class FakeClient(
        Func<LockScreenProviderOperation, Task<LockScreenProviderResponse>> handler) : ILockScreenProviderRpc, ILockScreenUnlockRpc
    {
        internal ConcurrentQueue<LockScreenProviderOperation> Operations { get; } = new();
        internal long? UnlockStartTimestamp { get; private set; }

        public Task<LockScreenProviderResponse> QueryLockScreenProviderAsync(string requestId, CancellationToken cancellationToken) =>
            ExecuteAsync(requestId, LockScreenProviderOperation.Query, cancellationToken);

        public Task<LockScreenProviderResponse> SetLockScreenProviderEnabledAsync(
            string requestId,
            bool enabled,
            CancellationToken cancellationToken) =>
            ExecuteAsync(requestId, enabled ? LockScreenProviderOperation.Enable : LockScreenProviderOperation.Disable, cancellationToken);

        public Task<LockScreenProviderResponse> RestartExplorerAsync(string requestId, CancellationToken cancellationToken) =>
            ExecuteAsync(requestId, LockScreenProviderOperation.RestartExplorer, cancellationToken);

        public Task<LockScreenProviderResponse> RequestUnlockAsync(
            string requestId,
            long startTimestamp,
            CancellationToken cancellationToken)
        {
            UnlockStartTimestamp = startTimestamp;
            return ExecuteAsync(requestId, LockScreenProviderOperation.Unlock, cancellationToken);
        }

        private async Task<LockScreenProviderResponse> ExecuteAsync(
            string requestId,
            LockScreenProviderOperation operation,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Operations.Enqueue(operation);
            var response = await handler(operation).ConfigureAwait(false);
            return response with { RequestId = requestId };
        }
    }
}
