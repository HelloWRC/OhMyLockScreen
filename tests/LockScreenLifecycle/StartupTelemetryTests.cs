using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen;
using OhMyLockScreen.Hosting;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Models.Scene;
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol.Envelopes;
using Windows.ApplicationModel.Activation;
using Windows.Devices.Input;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

internal static class StartupTelemetryTests
{
    private static string SettingsPath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "Settings.json");

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> runAsync)
    {
        await runAsync("Lock-screen cold start emits segmented Sentry spans, measurements, tags, and metrics without duplicating on reactivation", async () =>
        {
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(LayoutFeatureSettings).Assembly);

            var transport = new RecordingSentryTransport();
            var profileDir = StartupProfileOptimization.ResolveCacheDirectory()!;
            Directory.CreateDirectory(profileDir);
            File.WriteAllText(Path.Combine(profileDir, StartupProfileOptimization.LockScreenProfileFileName), "cached");

            StartupTelemetry.MarkProcessModuleInitialized();

            var app = new App(
                () => BuildSentryTestHost(transport, services =>
                {
                    services.AddSingleton<SlowProbeHostedService>();
                    services.AddSingleton<IHostedService>(p => p.GetRequiredService<SlowProbeHostedService>());
                    services.AddSingleton(provider => new SceneService(
                        provider.GetRequiredService<SettingsService>(),
                        provider.GetRequiredService<ILogger<SceneService>>(),
                        ApplicationData.Current.LocalFolder.Path));
                    services.AddSingleton<ISceneService>(provider => provider.GetRequiredService<SceneService>());
                }),
                deferStartupUntilLoadingOverlayRendered: true);

            var lockWindow = Window.Current;
            LockScreenHosting.IsHosted = () => true;

            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));

            // Drain the low-priority loading overlay defer callback and host startup.
            var deadline = Environment.TickCount64 + 5000;
            while (lockWindow.Content is not WindowToastHost && Environment.TickCount64 < deadline)
            {
                Window.Current = lockWindow;
                lockWindow.Dispatcher.Drain();
                await Task.Delay(5);
            }

            Window.Current = lockWindow;
            Check(lockWindow.Content is WindowToastHost, "Lock-screen cold start did not transition to WindowToastHost.");
            var toastHost = (WindowToastHost)lockWindow.Content!;
            Check(toastHost.Frame.Content is MainPage, "Lock-screen cold start did not navigate to MainPage.");
            var mainPage = (MainPage)toastHost.Frame.Content!;

            // Trigger MainPage.Loaded and drain the low-priority reveal callback.
            mainPage.Load();
            deadline = Environment.TickCount64 + 5000;
            while (StartupTelemetry.IsActive && Environment.TickCount64 < deadline)
            {
                Window.Current = lockWindow;
                lockWindow.Dispatcher.Drain();
                await Task.Delay(5);
            }

            Window.Current = lockWindow;
            Check(!StartupTelemetry.IsActive, "StartupTelemetry did not complete after MainPage revealed entrance.");

            // Reactivating or refreshing scene must not start a second cold-start transaction.
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));
            mainPage.RefreshActiveScene();

            await SentrySdk.FlushAsync(TimeSpan.FromSeconds(2));
            await app.ExitAsync();

            var items = ParseEnvelopeItems(transport.Payloads);
            var transactions = items
                .Where(static i => i.Type == "transaction")
                .Select(static i => JsonNode.Parse(i.Payload)!)
                .Where(static t => t["contexts"]?["trace"]?["op"]?.GetValue<string>() == StartupTelemetry.TransactionOperation)
                .ToList();

            Check(transactions.Count == 1, $"Expected exactly 1 startup transaction, got {transactions.Count}.");
            var tx = transactions[0];
            Check(tx["transaction"]?.GetValue<string>() == StartupTelemetry.LockScreenTransactionName,
                $"Unexpected transaction name: {tx["transaction"]}");

            var tags = tx["tags"]!.AsObject();
            Check(tags["lifetime"]?.GetValue<string>() == App.SentryLockScreenLifetime, "Missing lockscreen lifetime tag.");
            Check(tags["startup.activation_kind"]?.GetValue<string>() == "lock_screen", "Missing activation_kind tag.");
            Check(tags["startup.target_page"]?.GetValue<string>() == nameof(MainPage), "Missing target_page tag.");
            Check(tags["startup.outcome"]?.GetValue<string>() == StartupTelemetry.OutcomeOk, "Unexpected startup.outcome tag.");
            Check(tags["startup.jit_profile"]?.GetValue<string>() == "hit", "Expected jit_profile=hit when cached profile exists.");
            Check(tags["startup.scene_list_scanned"]?.GetValue<string>() == "true",
                "Expected scene_list_scanned=true on first-run empty Scenes directory.");
            Check(tags["startup.background_mode"]?.GetValue<string>() == "none", "Expected background_mode=none for default scene.");
            Check(tags["startup.background_timeout"]?.GetValue<string>() == "false", "Expected background_timeout=false.");

            var spans = tx["spans"]!.AsArray().Select(static n => n!.AsObject()).ToList();
            var spanOps = spans.Select(static s => s["op"]?.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            string[] expectedSpanOps =
            [
                $"app.startup.{StartupTelemetry.StageHostSettingsLoad}",
                $"app.startup.{StartupTelemetry.StageHostSentryUidSync}",
                $"app.startup.{StartupTelemetry.StageHostSceneServiceInit}",
                $"app.startup.{StartupTelemetry.StageHostServicesStart}",
                "app.startup.host.service",
                $"app.startup.{StartupTelemetry.StageViewDispatchToUi}",
                $"app.startup.{StartupTelemetry.StageViewWindowPrepare}",
                $"app.startup.{StartupTelemetry.StageViewNavigate}",
                $"app.startup.{StartupTelemetry.StageViewWindowActivate}",
                $"app.startup.{StartupTelemetry.StagePageWaitForLoaded}",
                $"app.startup.{StartupTelemetry.StageLockScreenSceneLoad}",
                $"app.startup.{StartupTelemetry.StageLockScreenSceneMountLayout}",
                $"app.startup.{StartupTelemetry.StageLockScreenBackgroundReady}",
                $"app.startup.{StartupTelemetry.StageLockScreenRevealDefer}"
            ];
            foreach (var op in expectedSpanOps)
            {
                Check(spanOps.Contains(op), $"Missing expected startup span op '{op}'. Actual ops: {string.Join(", ", spanOps)}");
            }

            Check(spans.Any(static s =>
                s["op"]?.GetValue<string>() == "app.startup.host.service" &&
                s["description"]?.GetValue<string>() == nameof(SlowProbeHostedService)),
                "Missing child span for wrapped SlowProbeHostedService.");

            var measurements = tx["measurements"]!.AsObject();
            string[] expectedMeasurements =
            [
                $"startup.{StartupTelemetry.StageModuleInitToAppCtor}",
                $"startup.{StartupTelemetry.StageAppCtorXaml}",
                $"startup.{StartupTelemetry.StageAppCtorToActivation}",
                $"startup.{StartupTelemetry.StageLoadingOverlayShow}",
                $"startup.{StartupTelemetry.StageLoadingOverlayDefer}",
                "startup.pre_host",
                "startup.host_start",
                "startup.first_frame",
                "startup.total"
            ];
            foreach (var measurement in expectedMeasurements)
            {
                Check(measurements.ContainsKey(measurement),
                    $"Missing expected measurement '{measurement}'. Actual: {string.Join(", ", measurements.Select(static p => p.Key))}");
            }

            var metrics = ParseMetrics(items);
            Check(metrics.Any(static m => m.Name == StartupTelemetry.MetricDuration),
                $"Missing '{StartupTelemetry.MetricDuration}' metric.");
            Check(metrics.Any(static m => m.Name == StartupTelemetry.MetricTotalDuration),
                $"Missing '{StartupTelemetry.MetricTotalDuration}' metric.");
            Check(metrics.Any(static m => m.Name == StartupTelemetry.MetricStageDuration &&
                m.Stage == StartupTelemetry.StageLockScreenSceneLoad),
                "Missing per-stage duration metric for lockscreen.scene_load.");
        });

        await runAsync("Lock-screen cold start interrupted by early dismissal finishes transaction with dismissed outcome", async () =>
        {
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(LayoutFeatureSettings).Assembly);

            var transport = new RecordingSentryTransport();
            var app = new App(() => BuildSentryTestHost(transport, services =>
            {
                services.AddSingleton(provider => new SceneService(
                    provider.GetRequiredService<SettingsService>(),
                    provider.GetRequiredService<ILogger<SceneService>>(),
                    ApplicationData.Current.LocalFolder.Path));
                services.AddSingleton<ISceneService>(provider => provider.GetRequiredService<SceneService>());
            }));

            var lockWindow = Window.Current;
            LockScreenHosting.IsHosted = () => true;
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));

            var mainPage = (MainPage)((WindowToastHost)lockWindow.Content!).Frame.Content!;
            mainPage.RootScenePresenter.ActualHeight = 720;
            mainPage.Load();
            // Dismiss before the low-priority reveal callback runs.
            mainPage.ReleasePointer(mainPage.PressPointer(PointerDeviceType.Mouse).Pointer);

            Check(!StartupTelemetry.IsActive, "Early dismissal did not complete startup telemetry.");
            await SentrySdk.FlushAsync(TimeSpan.FromSeconds(2));
            await app.ExitAsync();

            var items = ParseEnvelopeItems(transport.Payloads);
            var tx = items
                .Where(static i => i.Type == "transaction")
                .Select(static i => JsonNode.Parse(i.Payload)!)
                .Single(static t => t["contexts"]?["trace"]?["op"]?.GetValue<string>() == StartupTelemetry.TransactionOperation);
            Check(tx["tags"]?["startup.outcome"]?.GetValue<string>() == StartupTelemetry.OutcomeDismissed,
                $"Expected dismissed outcome, got {tx["tags"]?["startup.outcome"]}");
        });

        await runAsync("Host startup failure completes startup transaction with error outcome", async () =>
        {
            var transport = new RecordingSentryTransport();
            var app = new App(() => BuildSentryTestHost(transport, services =>
            {
                services.AddHostedService<FailingHostedService>();
            }));

            LockScreenHosting.IsHosted = () => false;
            app.Launch(new LaunchActivatedEventArgs());

            Check(!StartupTelemetry.IsActive, "Host startup failure did not complete startup telemetry.");
            await SentrySdk.FlushAsync(TimeSpan.FromSeconds(2));
            await app.ExitAsync();

            var items = ParseEnvelopeItems(transport.Payloads);
            var tx = items
                .Where(static i => i.Type == "transaction")
                .Select(static i => JsonNode.Parse(i.Payload)!)
                .Single(static t => t["contexts"]?["trace"]?["op"]?.GetValue<string>() == StartupTelemetry.TransactionOperation);
            Check(tx["transaction"]?.GetValue<string>() == StartupTelemetry.EditorTransactionName,
                $"Unexpected editor transaction name: {tx["transaction"]}");
            Check(tx["tags"]?["startup.outcome"]?.GetValue<string>() == StartupTelemetry.OutcomeError,
                $"Expected error outcome, got {tx["tags"]?["startup.outcome"]}");
        });
    }

    private static IHost BuildSentryTestHost(
        RecordingSentryTransport transport,
        Action<IServiceCollection>? configureServices = null) =>
        new HostBuilder()
            .UseSentry(options =>
            {
                App.ConfigureSentry(options, "https://public@example.ingest.sentry.io/1");
                options.Transport = transport;
                options.CacheDirectoryPath = null;
                options.TracesSampleRate = 1.0;
            })
            .ConfigureServices(services =>
            {
                services.AddSingleton<IHostLifetime, UwpHostLifetime>();
                services.AddSingleton(provider => new SettingsService(
                    provider.GetRequiredService<ILogger<SettingsService>>(),
                    SettingsPath));
                configureServices?.Invoke(services);
            })
            .Build();

    private readonly record struct EnvelopeItem(string Type, string Payload);
    private readonly record struct MetricRecord(string Name, string? Stage);

    private static List<EnvelopeItem> ParseEnvelopeItems(IEnumerable<string> payloads)
    {
        var result = new List<EnvelopeItem>();
        foreach (var raw in payloads)
        {
            var lines = raw.Split('\n');
            // Line 0 is the envelope header; items follow as (item-header, item-payload) pairs.
            for (var i = 1; i + 1 < lines.Length; i += 2)
            {
                var headerLine = lines[i].Trim();
                if (string.IsNullOrEmpty(headerLine))
                {
                    continue;
                }

                try
                {
                    var header = JsonNode.Parse(headerLine);
                    var type = header?["type"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(type))
                    {
                        result.Add(new EnvelopeItem(type, lines[i + 1]));
                    }
                }
                catch (JsonException)
                {
                }
            }
        }

        return result;
    }

    private static List<MetricRecord> ParseMetrics(List<EnvelopeItem> items)
    {
        var metrics = new List<MetricRecord>();
        foreach (var item in items.Where(static i => i.Type == "trace_metric"))
        {
            var root = JsonNode.Parse(item.Payload);
            var metricItems = root?["items"]?.AsArray();
            if (metricItems is null)
            {
                continue;
            }

            foreach (var entry in metricItems)
            {
                var name = entry?["name"]?.GetValue<string>();
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var stage = entry?["attributes"]?["startup.stage"]?["value"]?.GetValue<string>();
                metrics.Add(new MetricRecord(name, stage));
            }
        }

        return metrics;
    }

    private sealed class SlowProbeHostedService : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            using var _ = StartupTelemetry.IsActive
                ? StartupTelemetry.BeginHostedServiceStart(nameof(SlowProbeHostedService))
                : default;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FailingHostedService : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) =>
            Task.FromException(new InvalidOperationException("Simulated startup failure"));
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingSentryTransport : ITransport
    {
        private readonly ConcurrentQueue<string> _payloads = new();

        internal IReadOnlyCollection<string> Payloads => _payloads;

        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            using var stream = new MemoryStream();
            await envelope.SerializeAsync(stream, null, cancellationToken).ConfigureAwait(false);
            _payloads.Enqueue(Encoding.UTF8.GetString(stream.ToArray()));
        }
    }
}
