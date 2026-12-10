using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Abstractions.Services.Update;
using OhMyLockScreen.Services;
using Sentry;
using Windows.ApplicationModel.Core;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;

namespace OhMyLockScreen;

public sealed partial class App
{
    private readonly Lazy<Task> _initializeHost;
    private readonly Queue<Exception> _earlyUnhandledExceptions = new();
    private readonly object _exitSync = new();
    private IHost? _host;
    private Task? _exitTask;
    private volatile bool _isExiting;
    private async Task StartHostAsync(Func<IHost> hostFactory)
    {
        var startupStopwatch = Stopwatch.StartNew();
        _host = hostFactory();
        IAppHost.Host = _host;
        var startupTransaction = SentrySdk.StartTransaction("app.host.start", "app.lifecycle");
        try
        {
            lock (_earlyUnhandledExceptions)
            {
                while (_earlyUnhandledExceptions.TryDequeue(out var exception))
                {
                    MarkUnhandledExceptionForSentry(exception);
                    _host.Services.GetService<ILogger<App>>()?.LogCritical(exception, UnhandledExceptionToastTitle);
                    CaptureUnhandledExceptionForSentry(exception);
                }
            }
            var settingsService = _host.Services.GetRequiredService<SettingsService>();
            await settingsService.LoadSettingsAsync();
            SyncSentryUidWithSettings(settingsService);
            _host.Services.GetService<ISceneService>()?.Initialize();
            await _host.StartAsync();
            startupStopwatch.Stop();
            DiagnosticService.StartupDurationMs = startupStopwatch.ElapsedMilliseconds;
            startupTransaction.Finish(SpanStatus.Ok);
        }
        catch (Exception ex)
        {
            LogLifecycleError(ex, "应用主机启动失败");
            startupTransaction.Finish(ex);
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

    private void LogUnhandledException(Exception exception)
    {
        MarkUnhandledExceptionForSentry(exception);
        ILogger<App>? logger;
        lock (_earlyUnhandledExceptions)
        {
            if (_host == null && !_isExiting)
            {
                // XAML can report an exception before the first activation creates the host.
                _earlyUnhandledExceptions.Enqueue(exception);
                Debug.WriteLine($"{UnhandledExceptionToastTitle}: {exception}");
                return;
            }
            logger = _host?.Services.GetService<ILogger<App>>();
        }

        logger?.LogCritical(exception, UnhandledExceptionToastTitle);
        CaptureUnhandledExceptionForSentry(exception);
    }

    private void LogLifecycleError(Exception exception, string message)
    {
        Debug.WriteLine($"{message}: {exception}");
        _host?.Services.GetService<ILogger<App>>()?.LogError(exception, "{Message}", message);
    }
}
