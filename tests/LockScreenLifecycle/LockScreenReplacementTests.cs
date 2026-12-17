using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen;
using OhMyLockScreen.Controls.Settings;
using OhMyLockScreen.Hosting;
using OhMyLockScreen.NativeHost;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.LockScreenProvider;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers;
using OhMyLockScreen.Shared.Models.LockScreenProvider;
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
        run("Lock-screen helper protocol round trips with source generation", () =>
        {
            var request = new LockScreenProviderRequest("abc", LockScreenProviderOperation.Query);
            var requestJson = JsonSerializer.Serialize(
                request,
                LockScreenProviderJsonContext.Default.LockScreenProviderRequest);
            var parsedRequest = JsonSerializer.Deserialize(
                requestJson,
                LockScreenProviderJsonContext.Default.LockScreenProviderRequest);
            Check(parsedRequest == request, "Protocol request did not round trip.");

            var response = new LockScreenProviderResponse("abc", true, true, "value", null)
            {
                EnableWarning = "warning",
                NeedsExplorerRestart = true
            };
            var responseJson = JsonSerializer.Serialize(
                response,
                LockScreenProviderJsonContext.Default.LockScreenProviderResponse);
            var parsedResponse = JsonSerializer.Deserialize(
                responseJson,
                LockScreenProviderJsonContext.Default.LockScreenProviderResponse);
            Check(parsedResponse == response, "Protocol response did not round trip.");
        });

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

        run("NativeHost rechecks eligibility and recovers only our activation after writes", () =>
        {
            var view = new FakeRegistryView();
            string? warning = null;
            var recovered = new List<string>();
            var restarts = 0;
            ShellExperienceRecoveryResult result = new(false, 0, false, false, [], "clean");
            LockScreenProviderResponse Execute(LockScreenProviderOperation operation) =>
                LockScreenProviderCommand.Execute(new("id", operation), "omls",
                    new([view], "key", "name"), () => warning, target =>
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

        run("Lock-screen unlock protocol round trips", () =>
        {
            var request = new LockScreenProviderRequest("unlock", LockScreenProviderOperation.Unlock);
            var json = JsonSerializer.Serialize(
                request,
                LockScreenProviderJsonContext.Default.LockScreenProviderRequest);
            var parsed = JsonSerializer.Deserialize(
                json,
                LockScreenProviderJsonContext.Default.LockScreenProviderRequest);

            Check(parsed == request, "Unlock protocol request did not round trip.");
        });
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> runAsync)
    {
        await runAsync("Lock-screen unlock records receive latency for each request", async () =>
        {
            var directory = Path.Combine(
                ApplicationData.Current.LocalFolder.Path,
                LockScreenProviderProtocol.RequestDirectoryName);
            var logPath = Path.Combine(directory, LockScreenProviderProtocol.UnlockLatencyFileName);
            var expectedEntries = new List<string>();
            var beforeRequest = Stopwatch.GetTimestamp();
            Windows.ApplicationModel.FullTrustProcessLauncher.Launch = async parameterGroup =>
            {
                Check(parameterGroup == LockScreenProviderProtocol.HelperParameterGroupId, "Wrong helper parameter group.");
                var json = await File.ReadAllTextAsync(Path.Combine(directory, LockScreenProviderProtocol.RequestFileName));
                var request = JsonSerializer.Deserialize(json, LockScreenProviderJsonContext.Default.LockScreenProviderRequest)!;
                var receivedTimestamp = Stopwatch.GetTimestamp();
                var startTimestamp = request.UnlockStartTimestamp.GetValueOrDefault();
                Check(startTimestamp >= beforeRequest && startTimestamp <= receivedTimestamp, "Unlock start timestamp was missing or invalid.");

                await LockScreenUnlockCommand.TryAppendReceiveLatencyAsync(directory, request, receivedTimestamp, "File");
                var elapsed = Stopwatch.GetElapsedTime(startTimestamp, receivedTimestamp);
                expectedEntries.Add(FormattableString.Invariant($"Transport=File RequestId={request.RequestId} LatencyMs={elapsed.TotalMilliseconds:F3}"));

                var response = new LockScreenProviderResponse(request.RequestId, true, false, null, null);
                await File.WriteAllTextAsync(
                    Path.Combine(directory, LockScreenProviderProtocol.ResponseFileName),
                    JsonSerializer.Serialize(response, LockScreenProviderJsonContext.Default.LockScreenProviderResponse));
            };

            using var client = new LockScreenHelperClient();
            await client.ExecuteAsync(LockScreenProviderOperation.Unlock);
            await client.ExecuteAsync(LockScreenProviderOperation.Unlock);

            var lines = await File.ReadAllLinesAsync(logPath);
            Check(lines.Length == 2 && lines[0].EndsWith(expectedEntries[0], StringComparison.Ordinal) &&
                lines[1].EndsWith(expectedEntries[1], StringComparison.Ordinal), "Latency log did not retain both requests.");
        });

        await runAsync("Unlock preconnects a named pipe and sends once after dismissal", async () =>
        {
            var client = new FakeClient(_ => throw new InvalidOperationException("File fallback must not run."));
            using var settings = CreateSettingsService();
            var service = new LockScreenUnlockService(settings, client, NullLogger<LockScreenUnlockService>.Instance);
            var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, LockScreenProviderProtocol.RequestDirectoryName);
            var eventName = $"Local\\OhMyLockScreen.Tests.{Guid.NewGuid():N}";
            using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var ready = new TaskCompletionSource<Task<LockScreenProviderResponse?>>(TaskCreationOptions.RunContinuationsAsynchronously);
            Windows.ApplicationModel.FullTrustProcessLauncher.Launch = async parameterGroup =>
            {
                Check(parameterGroup == LockScreenProviderProtocol.UnlockPipeParameterGroupId, "Wrong prelaunch parameter group.");
                var (pipe, id) = await ConnectTestUnlockPipeAsync(directory, timeout.Token);
                ready.SetResult(ServeAsync(pipe, id));
            };

            async Task<LockScreenProviderResponse?> ServeAsync(NamedPipeClientStream pipe, string id)
            {
                await using (pipe)
                {
                    return await LockScreenUnlockCommand.ServePipeAsync(
                        pipe, directory, id, new LockAppHostGlobalUnlockSignal(eventName), timeout.Token);
                }
            }

            var send = service.PrepareUnlock();
            var host = await ready.Task.WaitAsync(timeout.Token);
            Check(!host.IsCompleted && !signal.WaitOne(0), "Prelaunch sent an unlock before dismissal.");
            var operation = send();
            Check(ReferenceEquals(operation, send()) && await operation, "Prepared unlock did not succeed exactly once.");
            var response = await host;
            Check(response is { Success: true } && signal.WaitOne(0) && client.Operations.IsEmpty,
                "The pipe did not deliver the unlock or it also used file fallback.");

            var log = await File.ReadAllLinesAsync(Path.Combine(directory, LockScreenProviderProtocol.UnlockLatencyFileName));
            Check(log.Length == 1 && log[0].Contains($"Transport=Pipe RequestId={response!.RequestId} LatencyMs=", StringComparison.Ordinal),
                "The pipe unlock was not recorded in the latency log.");
            Check(!Directory.EnumerateFiles(Path.Combine(directory, LockScreenProviderProtocol.UnlockPipeDirectoryName)).Any(),
                "Pipe rendezvous marker was not removed.");
        });

        await runAsync("Unlock falls back to a file when prelaunch fails before sending", async () =>
        {
            var client = new FakeClient(_ => Task.FromResult(Response(false, success: true)));
            using var settings = CreateSettingsService();
            var service = new LockScreenUnlockService(settings, client, NullLogger<LockScreenUnlockService>.Instance);
            var launched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Windows.ApplicationModel.FullTrustProcessLauncher.Launch = _ =>
            {
                launched.SetResult();
                return Task.FromException(new InvalidOperationException("Simulated prelaunch failure."));
            };

            var send = service.PrepareUnlock();
            await launched.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(client.Operations.IsEmpty, "File fallback started before dismissal.");
            var beforeSend = Stopwatch.GetTimestamp();
            var operation = send();
            var afterSend = Stopwatch.GetTimestamp();
            Check(await operation && client.Operations.SequenceEqual([LockScreenProviderOperation.Unlock]),
                "File fallback did not wait until dismissal or did not send exactly once.");
            Check(client.UnlockStartTimestamp is long timestamp && timestamp >= beforeSend && timestamp <= afterSend,
                "File fallback did not keep the original unlock timestamp.");
        });

        await runAsync("Unlock does not resend when the pipe closes after accepting the request", async () =>
        {
            var client = new FakeClient(_ => throw new InvalidOperationException("File fallback must not run."));
            using var settings = CreateSettingsService();
            var service = new LockScreenUnlockService(settings, client, NullLogger<LockScreenUnlockService>.Instance);
            var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, LockScreenProviderProtocol.RequestDirectoryName);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var ready = new TaskCompletionSource<Task<string?>>(TaskCreationOptions.RunContinuationsAsynchronously);
            Windows.ApplicationModel.FullTrustProcessLauncher.Launch = async _ =>
            {
                var (pipe, _) = await ConnectTestUnlockPipeAsync(directory, timeout.Token);
                ready.SetResult(ReadAndDisconnectAsync(pipe));
            };

            async Task<string?> ReadAndDisconnectAsync(NamedPipeClientStream pipe)
            {
                await using (pipe)
                using (var reader = new StreamReader(pipe, leaveOpen: true))
                {
                    return await reader.ReadLineAsync(timeout.Token);
                }
            }

            var send = service.PrepareUnlock();
            var host = await ready.Task.WaitAsync(timeout.Token);
            Check(!await send() && await host != null && client.Operations.IsEmpty,
                "A lost reply retried an unlock that might already have been handled.");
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
            var service = new LockScreenUnlockService(
                settings,
                client,
                NullLogger<LockScreenUnlockService>.Instance);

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
            var service = new LockScreenUnlockService(
                settings,
                client,
                NullLogger<LockScreenUnlockService>.Instance);

            Windows.ApplicationModel.FullTrustProcessLauncher.Launch = _ =>
                throw new InvalidOperationException("Compatibility mode must not start a pipe host.");
            Check(!await service.PrepareUnlock()(), "Compatibility mode did not request the legacy exit.");
            Check(client.Operations.IsEmpty, "Compatibility mode invoked the helper.");
        });

        await runAsync("Failed system unlock requests the legacy exit", async () =>
        {
            var client = new FakeClient(_ => Task.FromResult(Response(false, success: false)));
            using var settings = CreateSettingsService();
            var service = new LockScreenUnlockService(
                settings,
                client,
                NullLogger<LockScreenUnlockService>.Instance);

            Check(!await service.TryUnlockAsync(), "Failed system unlock did not request the legacy exit.");
            Check(
                client.Operations.SequenceEqual([LockScreenProviderOperation.Unlock]),
                "Failed system unlock did not attempt the helper operation.");
        });

        await runAsync("System unlock exceptions request the legacy exit", async () =>
        {
            var client = new FakeClient(_ => throw new TimeoutException("simulated timeout"));
            using var settings = CreateSettingsService();
            var service = new LockScreenUnlockService(
                settings,
                client,
                NullLogger<LockScreenUnlockService>.Instance);

            Check(!await service.TryUnlockAsync(), "System unlock exception did not request the legacy exit.");
        });

        await runAsync("Untrusted mount point on unlock pipe skips file fallback and logs warning only", async () =>
        {
            var client = new FakeClient(_ => throw new InvalidOperationException("File fallback must not run."));
            using var settings = CreateSettingsService();
            var logger = new RecordingLogger<LockScreenUnlockService>();
            var service = new LockScreenUnlockService(settings, client, logger);

            Windows.ApplicationModel.FullTrustProcessLauncher.Launch = _ =>
                throw new COMException("Simulated untrusted mount point.", NativeHostLaunchMonitor.ErrorUntrustedMountPointHResult);

            var requestUnlock = service.PrepareUnlock();
            Check(!await requestUnlock(), "Untrusted mount point did not fall back to legacy exit.");
            Check(client.Operations.IsEmpty, "Untrusted mount point still invoked the file fallback helper.");
            Check(logger.Levels.Contains(LogLevel.Warning), "Untrusted mount point did not log a warning.");
            Check(!logger.Levels.Contains(LogLevel.Error), "Untrusted mount point logged an Error event.");
        });

        await runAsync("Untrusted mount point on direct file unlock logs warning instead of error", async () =>
        {
            var client = new FakeClient(_ =>
                throw new COMException("Simulated untrusted mount point.", NativeHostLaunchMonitor.ErrorUntrustedMountPointHResult));
            using var settings = CreateSettingsService();
            var logger = new RecordingLogger<LockScreenUnlockService>();
            var service = new LockScreenUnlockService(settings, client, logger);

            Check(!await service.TryUnlockAsync(), "Direct file unlock did not fall back to legacy exit.");
            Check(logger.Levels.Contains(LogLevel.Warning), "Direct file unlock did not log a warning.");
            Check(!logger.Levels.Contains(LogLevel.Error), "Direct file unlock logged an Error event.");
        });

        await runAsync("Startup NativeHost launch failure shows non-auto-closing warning toast in OOBE and on lock screen", async () =>
        {
            var probeCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Windows.ApplicationModel.FullTrustProcessLauncher.Launch = group =>
            {
                if (string.IsNullOrEmpty(group))
                {
                    probeCompleted.TrySetResult();
                }

                return Task.FromException(new COMException(
                    "Simulated untrusted mount point.",
                    NativeHostLaunchMonitor.ErrorUntrustedMountPointHResult));
            };

            var app = new App(() => new HostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IHostLifetime, UwpHostLifetime>();
                    services.AddSingleton(_ => CreateSettingsService());
                    services.AddSingleton<ILogger<NativeHostLaunchMonitor>>(NullLogger<NativeHostLaunchMonitor>.Instance);
                    services.AddSingleton<NativeHostLaunchMonitor>();
                })
                .Build());

            LockScreenHosting.IsHosted = () => false;
            var desktop = new InfrastructureTests.ViewContext(useSynchronizationContext: false);
            desktop.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            await probeCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(() =>
            {
                desktop.Drain();
                return desktop.Window.Content is WindowToastHost { Toasts.Messages.Count: 1 };
            });

            var desktopHost = (WindowToastHost)desktop.Window.Content!;
            Check(desktopHost.Frame.Content is OhMyLockScreen.Views.OobePage, "Startup warning displaced OOBE.");
            var desktopToast = desktopHost.Toasts.Messages.Single();
            Check(desktopToast.Severity == InfoBarSeverity.Warning && !desktopToast.AutoClose,
                "Desktop NativeHost failure toast did not use non-auto-closing Warning severity.");
            Check(
                desktopToast.Message.Contains("本机宿主启动失败，部分功能将不可用：Simulated untrusted mount point.", StringComparison.Ordinal) &&
                desktopToast.Message.Contains(NativeHostLaunchMonitor.UntrustedMountPointNotice, StringComparison.Ordinal),
                $"Unexpected desktop NativeHost failure toast message: {desktopToast.Message}");

            desktop.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            Check(desktopHost.Toasts.Messages.Count == 1, "Repeated desktop activation duplicated the NativeHost warning toast.");

            LockScreenHosting.IsHosted = () => true;
            var lockWindow = Window.Current = new Window();
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            await WaitUntilAsync(() => lockWindow.Content is WindowToastHost { Toasts.Messages.Count: 1 });

            var lockHost = (WindowToastHost)lockWindow.Content!;
            var lockToast = lockHost.Toasts.Messages.Single();
            Check(lockToast.Severity == InfoBarSeverity.Warning && !lockToast.AutoClose,
                "Lock-screen NativeHost failure toast did not use non-auto-closing Warning severity.");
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

    private static async Task<(NamedPipeClientStream Pipe, string Id)> ConnectTestUnlockPipeAsync(
        string directory,
        CancellationToken cancellationToken)
    {
        var rendezvous = Path.Combine(directory, LockScreenProviderProtocol.UnlockPipeDirectoryName);
        var marker = Directory.EnumerateFiles(rendezvous, "*" + LockScreenProviderProtocol.UnlockPipeRequestExtension).Single();
        var id = Path.GetFileNameWithoutExtension(marker);
        var pipe = new NamedPipeClientStream(".", @"LOCAL\" + LockScreenProviderProtocol.UnlockPipeNamePrefix + id,
            PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(cancellationToken);
            return (pipe, id);
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }
    }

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
        Func<LockScreenProviderOperation, Task<LockScreenProviderResponse>> handler) : ILockScreenHelperClient
    {
        internal ConcurrentQueue<LockScreenProviderOperation> Operations { get; } = new();
        internal long? UnlockStartTimestamp { get; private set; }

        public Task<LockScreenProviderResponse> ExecuteAsync(
            LockScreenProviderOperation operation,
            CancellationToken cancellationToken = default,
            long? unlockStartTimestamp = null)
        {
            UnlockStartTimestamp = unlockStartTimestamp;
            Operations.Enqueue(operation);
            return handler(operation);
        }
    }
}
