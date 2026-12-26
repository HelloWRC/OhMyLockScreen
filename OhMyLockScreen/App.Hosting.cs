using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Abstractions.Services.Update;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Scene;
using Sentry;
using Windows.ApplicationModel.Core;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Services.Diagnostics;

namespace OhMyLockScreen;

public sealed partial class App
{
    private readonly Lazy<Task> _initializeHost;
    private readonly Queue<(Exception Exception, SentryNativeStack? Stack)> _earlyUnhandledExceptions = new();
    private readonly object _exitSync = new();
    private IHost? _host;
    private Task? _exitTask;
    private volatile bool _isExiting;
    private async Task StartHostAsync(Func<IHost> hostFactory)
    {
        var startupStopwatch = Stopwatch.StartNew();
        _host = hostFactory();
        IAppHost.Host = _host;
        StartupTelemetry.BeginHostStartTransaction(_host.Services);
        try
        {
            lock (_earlyUnhandledExceptions)
            {
                while (_earlyUnhandledExceptions.TryDequeue(out var pending))
                {
                    var (exception, nativeStack) = pending;
                    MarkUnhandledExceptionForSentry(exception);
                    _host.Services.GetService<ILogger<App>>()?.LogCritical(exception, UnhandledExceptionToastTitle);
                    CaptureUnhandledExceptionForSentry(exception, nativeStack);
                }
            }
            var settingsService = _host.Services.GetRequiredService<SettingsService>();
            using (var settingsStage = StartupTelemetry.BeginStage(StartupTelemetry.StageHostSettingsLoad, "Load Settings.json"))
            {
                try
                {
                    await settingsService.LoadSettingsAsync();
                }
                catch (Exception ex)
                {
                    settingsStage.Fail(ex);
                    throw;
                }
            }

            using (var uidStage = StartupTelemetry.BeginStage(StartupTelemetry.StageHostSentryUidSync, "Sync Sentry UID"))
            {
                try
                {
                    SyncSentryUidWithSettings(settingsService);
                }
                catch (Exception ex)
                {
                    uidStage.Fail(ex);
                    throw;
                }
            }

            using (var sceneStage = StartupTelemetry.BeginStage(StartupTelemetry.StageHostSceneServiceInit, "Initialize SceneService"))
            {
                try
                {
                    var sceneService = _host.Services.GetService<ISceneService>();
                    sceneService?.Initialize();
                    if (sceneService is SceneService concreteSceneService)
                    {
                        var scanned = concreteSceneService.WasSceneListScannedDuringInitialize;
                        sceneStage.SetData("scene_list_scanned", scanned);
                        StartupTelemetry.SetTag("startup.scene_list_scanned", scanned ? "true" : "false");
                    }
                }
                catch (Exception ex)
                {
                    sceneStage.Fail(ex);
                    throw;
                }
            }

            using (var hostedServicesStage = StartupTelemetry.BeginStage(
                StartupTelemetry.StageHostServicesStart,
                "Start IHostedService instances",
                isHostedServicesParent: true))
            {
                try
                {
                    await _host.StartAsync();
                }
                catch (Exception ex)
                {
                    hostedServicesStage.Fail(ex);
                    throw;
                }
            }

            startupStopwatch.Stop();
            DiagnosticService.StartupDurationMs = startupStopwatch.ElapsedMilliseconds;
            StartupTelemetry.MarkHostStartCompleted(startupStopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            LogLifecycleError(ex, "应用主机启动失败");
            StartupTelemetry.Complete(
                StartupTelemetry.OutcomeError,
                SpanStatus.InternalError,
                ex,
                _host?.Services.GetService<ILogger<App>>());
            DisposeHost();
            throw;
        }
    }

    internal Task ExitAsync()
    {
        lock (_exitSync)
        {
            return _exitTask ??= ExitCoreAsync();
        }
    }

    private void ExitIfLastLockScreenWindowLost()
    {
        lock (_exitSync)
        {
            // Include replacement views still waiting for host startup.
            if (_isExiting || _viewActivations.Any(static view => view.Value.IsActive))
            {
                return;
            }

            _isExiting = true;
            _exitTask = Task.CompletedTask;
        }

        try
        {
            IAppHost.TryGetService<ILogger<App>>()?.LogWarning("锁屏窗口意外关闭，立即退出应用");
        }
        finally
        {
            // The lost view can no longer dispatch asynchronous host shutdown.
            CoreApplication.Exit();
        }
    }

    private async Task ExitCoreAsync()
    {
        _isExiting = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            if (_initializeHost.IsValueCreated)
            {
                await _initializeHost.Value.WaitAsync(timeout.Token);
            }

            SaveSettingsSafely("应用退出");
            StartupProfileOptimization.FlushProfile();
            StartupTelemetry.CompleteIfActive(StartupTelemetry.OutcomeAppExit);
            if (_desktopActivated &&
                _host?.Services.GetService<IAppUpdateService>() is { HasPendingDeploy: true } updateService)
            {
                await updateService.TryRequestDeployOnEditorClosingAsync(TimeSpan.FromSeconds(4))
                    .WaitAsync(timeout.Token);
            }

            if (_host != null)
            {
                // WaitAsync also bounds hosted services that ignore cancellation.
                await _host.StopAsync(timeout.Token).WaitAsync(timeout.Token);
            }
        }
        catch (Exception exception)
        {
            LogLifecycleError(exception, "停止应用主机失败");
        }
        finally
        {
            DisposeHost();
            CoreApplication.Exit();
        }
    }

    private void SaveSettingsSafely(string note)
    {
        try
        {
            _host?.Services.GetService<ISceneService>()?.FlushPending();
        }
        catch (Exception exception)
        {
            LogLifecycleError(exception, "保存场景失败");
        }

        try
        {
            _host?.Services.GetService<SettingsService>()?.SaveSettings(note);
        }
        catch (Exception exception)
        {
            LogLifecycleError(exception, "保存应用设置失败");
        }
    }

    private void DisposeHost()
    {
        var currentHost = _host;
        _host = null;
        if (ReferenceEquals(IAppHost.Host, currentHost))
        {
            IAppHost.Host = null;
        }

        try
        {
            currentHost?.Dispose();
        }
        catch (Exception exception)
        {
            LogLifecycleError(exception, "释放应用主机失败");
        }
    }

    private void LogUnhandledException(Exception exception, SentryNativeStack? nativeStack)
    {
        MarkUnhandledExceptionForSentry(exception);
        ILogger<App>? logger;
        lock (_earlyUnhandledExceptions)
        {
            if (_host == null && !_isExiting)
            {
                // XAML can report an exception before the first activation creates the host.
                _earlyUnhandledExceptions.Enqueue((exception, nativeStack));
                Debug.WriteLine($"{UnhandledExceptionToastTitle}: {exception}");
                return;
            }
            logger = _host?.Services.GetService<ILogger<App>>();
        }

        logger?.LogCritical(exception, UnhandledExceptionToastTitle);
        CaptureUnhandledExceptionForSentry(exception, nativeStack);
    }

    private void LogLifecycleError(Exception exception, string message)
    {
        Debug.WriteLine($"{message}: {exception}");
        _host?.Services.GetService<ILogger<App>>()?.LogError(exception, "{Message}", message);
    }
}
