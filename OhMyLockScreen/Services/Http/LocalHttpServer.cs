using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Abstractions.Services.Http;
using OhMyLockScreen.Core.Models.Http;
using OhMyLockScreen.Models;
using OhMyLockScreen.Models.Http;
using OhMyLockScreen.Shared.Extensions.Http;

namespace OhMyLockScreen.Services.Http;

internal static class LocalHttpServiceCollectionExtensions
{
    public static IServiceCollection AddLocalHttpServer(this IServiceCollection services)
    {
        services.TryAddSingleton<LocalHttpOptions>();
        services.TryAddSingleton<IHttpQueueController, FutariNoHttpQueueController>();
        services.TryAddSingleton<HttpLoopbackGuard>();
        services.AddSingleton(new ConfiguredHttpRoute(
            new LocalHttpRoute("GET", HttpQueueProtocol.DefaultPath, HttpRootPage.HandleAsync)));
        services.TryAddSingleton<LocalHttpRouter>();
        services.TryAddSingleton<LocalHttpServer>();
        services.TryAddSingleton<ILocalHttpServer>(provider => provider.GetRequiredService<LocalHttpServer>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<LocalHttpServer>());
        return services;
    }
}

internal sealed class LocalHttpServer : ILocalHttpServer, IHostedService, IDisposable
{
    private const int ErrorAccessDenied = 5;
    private const int ErrorSharingViolation = 32;
    private const int ErrorAlreadyExists = 183;
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(3);

    private readonly SettingsService _settingsService;
    private readonly IHttpQueueController _queueController;
    private readonly IHttpQueueConnectionEvents? _connectionEvents;
    private readonly LocalHttpOptions _endpointOptions;
    private readonly LocalHttpRouter _router;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<HttpQueueServer> _queueLogger;
    private readonly ILogger<LocalHttpServer> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();

    private Settings? _trackedSettings;
    private HttpQueueServer? _runtime;
    private IHttpQueueLease? _queueLease;
    private CancellationTokenSource? _startupCts;
    private Task _pendingReconcile = Task.CompletedTask;
    private CancellationTokenSource? _desktopLifetime;
    private bool _isStopped;
    private bool _disposed;
    private bool _startFailedForCurrentEnable;
    private bool _waitingForConnection;
    private LocalHttpServerState _state = LocalHttpServerState.Stopped;
    private string? _lastError;

    public LocalHttpServer(
        SettingsService settingsService,
        IHttpQueueController queueController,
        LocalHttpOptions endpointOptions,
        LocalHttpRouter router,
        IServiceScopeFactory scopes,
        ILogger<HttpQueueServer> queueLogger,
        ILogger<LocalHttpServer> logger)
    {
        _settingsService = settingsService;
        _queueController = queueController;
        _connectionEvents = queueController as IHttpQueueConnectionEvents;
        _endpointOptions = endpointOptions;
        _router = router;
        _scopes = scopes;
        _queueLogger = queueLogger;
        _logger = logger;
    }

    private bool DesktopActivated => _desktopLifetime != null;

    internal CancellationToken? DesktopToken
    {
        get
        {
            lock (_sync)
            {
                return _desktopLifetime?.Token;
            }
        }
    }

    public LocalHttpServerState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public string BaseUrl => _endpointOptions.BaseUrl;

    public string? LastError
    {
        get
        {
            lock (_sync)
            {
                return _lastError;
            }
        }
    }

    public event EventHandler? StateChanged;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var _ = StartupTelemetry.IsActive
            ? StartupTelemetry.BeginHostedServiceStart(nameof(LocalHttpServer))
            : default;
        lock (_sync)
        {
            if (_disposed || _isStopped)
            {
                return Task.CompletedTask;
            }

            AttachSettingsListeners();
            if (_connectionEvents is not null)
            {
                _connectionEvents.Disconnected += OnQueueDisconnected;
                _connectionEvents.Connected += OnQueueConnected;
            }
        }

        // Wait for explicit desktop view activation so lock-screen mode never opens HTTP.sys.
        return Task.CompletedTask;
    }

    private void OnQueueDisconnected(object? sender, EventArgs args)
    {
        lock (_sync)
        {
            if (_disposed || _isStopped || !DesktopActivated || !_router.HasRoutes ||
                _startFailedForCurrentEnable)
            {
                return;
            }

            _waitingForConnection = _connectionEvents?.IsConnected != true;
            _startupCts?.Cancel();
            // 断线时仅释放旧 Worker，统一连接恢复后才重新创建队列。
            QueueReconcileLocked(releaseOnly: true);
            if (!_waitingForConnection)
            {
                QueueReconcileLocked();
            }
        }
    }

    private void OnQueueConnected(object? sender, EventArgs args)
    {
        lock (_sync)
        {
            if (_disposed || _isStopped || !_waitingForConnection)
            {
                return;
            }

            _waitingForConnection = false;
            if (DesktopActivated && _router.HasRoutes)
            {
                QueueReconcileLocked();
            }
        }
    }

    public void NotifyDesktopActivated()
    {
        lock (_sync)
        {
            if (_disposed || _isStopped)
            {
                return;
            }

            AttachSettingsListeners();
            _desktopLifetime ??= new CancellationTokenSource();
            QueueReconcileLocked();
        }
    }

    public void NotifyDesktopDeactivated()
    {
        CancellationTokenSource? inFlightStartup;
        lock (_sync)
        {
            if (_disposed || _isStopped || !DesktopActivated)
            {
                return;
            }

            EndDesktopLifetime();
            _startFailedForCurrentEnable = false;
            inFlightStartup = _startupCts;
            QueueReconcileLocked();
        }

        inFlightStartup?.Cancel();
    }

    private void EndDesktopLifetime()
    {
        var lifetime = _desktopLifetime;
        _desktopLifetime = null;
        if (lifetime != null)
        {
            // 插件的取消回调不能在生命周期锁内同步执行。
            _ = CancelDesktopCallsAsync(lifetime);
        }
    }

    private async Task CancelDesktopCallsAsync(CancellationTokenSource lifetime)
    {
        try
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
        catch (AggregateException)
        {
            _logger.LogWarning("取消桌面工具调用时回调失败");
        }
        finally
        {
            lifetime.Dispose();
        }
    }

    internal Task WaitForPendingWorkAsync()
    {
        lock (_sync)
        {
            return _pendingReconcile;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? inFlightStartup;
        lock (_sync)
        {
            _isStopped = true;
            EndDesktopLifetime();
            DetachListeners();
            inFlightStartup = _startupCts;
        }

        inFlightStartup?.Cancel();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopRuntimeAsync(cancellationToken).ConfigureAwait(false);
            SetState(LocalHttpServerState.Stopped, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? inFlightStartup;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isStopped = true;
            EndDesktopLifetime();
            DetachListeners();
            inFlightStartup = _startupCts;
        }

        inFlightStartup?.Cancel();

        if (_gate.Wait(ShutdownTimeout))
        {
            try
            {
                StopRuntimeAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "释放 HTTP 服务运行时失败");
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private void AttachSettingsListeners()
    {
        _settingsService.PropertyChanged -= OnSettingsServicePropertyChanged;
        _settingsService.PropertyChanged += OnSettingsServicePropertyChanged;
        RebindTrackedSettings();
        _router.Update(_trackedSettings);
    }

    private void DetachListeners()
    {
        _router.Update(null);
        if (_connectionEvents is not null)
        {
            _connectionEvents.Disconnected -= OnQueueDisconnected;
            _connectionEvents.Connected -= OnQueueConnected;
        }

        _settingsService.PropertyChanged -= OnSettingsServicePropertyChanged;
        if (_trackedSettings is not null)
        {
            _trackedSettings.PropertyChanged -= OnSettingsPropertyChanged;
            _trackedSettings = null;
        }
    }

    private void RebindTrackedSettings()
    {
        var current = _settingsService.Settings;
        if (ReferenceEquals(_trackedSettings, current))
        {
            return;
        }

        if (_trackedSettings is not null)
        {
            _trackedSettings.PropertyChanged -= OnSettingsPropertyChanged;
        }

        _trackedSettings = current;
        _trackedSettings.PropertyChanged += OnSettingsPropertyChanged;
    }

    private void OnSettingsServicePropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!string.IsNullOrEmpty(args.PropertyName) &&
            !string.Equals(args.PropertyName, nameof(SettingsService.Settings), StringComparison.Ordinal))
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed || _isStopped)
            {
                return;
            }

            RebindTrackedSettings();
            RefreshRoutes();
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!_router.DependsOn(args.PropertyName))
        {
            return;
        }

        lock (_sync)
        {
            if (!_disposed && !_isStopped)
            {
                RefreshRoutes();
            }
        }
    }

    private void RefreshRoutes()
    {
        _router.Update(_trackedSettings);
        _startFailedForCurrentEnable = false;
        if (!_router.HasRoutes)
        {
            _startupCts?.Cancel();
        }

        if (DesktopActivated)
        {
            QueueReconcileLocked();
        }
    }

    private void QueueReconcileLocked(bool releaseOnly = false)
    {
        _pendingReconcile = ReconcileAsync(_pendingReconcile, releaseOnly);
    }

    private async Task ReconcileAsync(Task previous, bool releaseOnly)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var shouldRun = ShouldRun(out var resetFailureState);
            if (releaseOnly || !shouldRun)
            {
                await StopRuntimeAsync(CancellationToken.None).ConfigureAwait(false);
                if (resetFailureState || State != LocalHttpServerState.Failed)
                {
                    SetState(LocalHttpServerState.Stopped, null);
                }

                return;
            }

            if (_runtime is not null || _startFailedForCurrentEnable)
            {
                return;
            }

            await StartRuntimeAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool ShouldRun(out bool resetFailureState)
    {
        lock (_sync)
        {
            var enabled = _router.HasRoutes;
            if (!enabled || !DesktopActivated)
            {
                _startFailedForCurrentEnable = false;
                resetFailureState = true;
                return false;
            }

            resetFailureState = false;
            return !_disposed && !_isStopped;
        }
    }

    private async Task StartRuntimeAsync()
    {
        CancellationTokenSource startupCts;
        lock (_sync)
        {
            if (_disposed || _isStopped || !DesktopActivated || !_router.HasRoutes)
            {
                return;
            }

            startupCts = new CancellationTokenSource();
            _startupCts = startupCts;
        }

        SetState(LocalHttpServerState.Starting, null);

        IHttpQueueLease? lease = null;
        HttpQueueServer? runtime = null;
        try
        {
            lease = await _queueController.OpenAsync(_endpointOptions.UrlPrefix, startupCts.Token)
                .ConfigureAwait(false);
            startupCts.Token.ThrowIfCancellationRequested();

            runtime = BuildRuntime(lease.QueueName);
            runtime.Start();

            if (!ShouldRun(out _))
            {
                await DisposeRuntimeAsync(runtime).ConfigureAwait(false);
                await lease.DisposeAsync().ConfigureAwait(false);
                SetState(LocalHttpServerState.Stopped, null);
                return;
            }

            var queueName = lease.QueueName;
            _runtime = runtime;
            _queueLease = lease;
            runtime = null;
            lease = null;

            _logger.LogInformation(
                "HTTP 服务已启动：{Endpoint}（队列 {QueueName}）",
                _endpointOptions.UrlPrefix,
                queueName);
            SetState(LocalHttpServerState.Running, null);
        }
        catch (Exception) when (startupCts.IsCancellationRequested)
        {
            await DisposeResourcesAsync(runtime, lease).ConfigureAwait(false);
            SetState(LocalHttpServerState.Stopped, null);
        }
        catch (Exception exception)
        {
            await DisposeResourcesAsync(runtime, lease).ConfigureAwait(false);

            var friendlyError = FormatStartupError(exception);
            lock (_sync)
            {
                _waitingForConnection = _connectionEvents is { IsConnected: false };
                _startFailedForCurrentEnable = !_waitingForConnection;
            }

            _logger.LogError(exception, "启动 HTTP 服务失败：{Message}", friendlyError);
            SetState(LocalHttpServerState.Failed, friendlyError);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_startupCts, startupCts))
                {
                    _startupCts = null;
                }
            }

            startupCts.Dispose();
        }
    }

    private HttpQueueServer BuildRuntime(string queueName)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("HTTP.sys 服务仅支持 Windows 平台。");
        }

        return new HttpQueueServer(queueName, _scopes, _router.DispatchAsync, _queueLogger);
    }

    private async Task StopRuntimeAsync(CancellationToken cancellationToken)
    {
        var runtime = _runtime;
        var lease = _queueLease;
        _runtime = null;
        _queueLease = null;

        if (runtime is null && lease is null)
        {
            return;
        }

        // Close the UWP OPEN_EXISTING queue handle before releasing the controller lease.
        await DisposeResourcesAsync(runtime, lease, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("HTTP 服务已停止：{Endpoint}", _endpointOptions.UrlPrefix);
    }

    private static async Task DisposeResourcesAsync(
        HttpQueueServer? runtime,
        IHttpQueueLease? lease,
        CancellationToken cancellationToken = default)
    {
        if (runtime is not null)
        {
            await DisposeRuntimeAsync(runtime, cancellationToken).ConfigureAwait(false);
        }

        if (lease is not null)
        {
            await lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task DisposeRuntimeAsync(HttpQueueServer runtime, CancellationToken cancellationToken = default)
    {
        try
        {
            using var stopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stopCts.CancelAfter(ShutdownTimeout);
            await runtime.StopAsync(stopCts.Token).ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            runtime.Dispose();
        }
    }

    private string FormatStartupError(Exception exception)
    {
        if (exception is HttpQueueException queueException)
        {
            return queueException.Win32Error switch
            {
                ErrorSharingViolation or ErrorAlreadyExists =>
                    $"无法监听 {_endpointOptions.UrlPrefix}：端口 {_endpointOptions.Port} 已被其他程序占用或位于系统动态保留端口区间（Win32 {queueException.Win32Error}）。",
                ErrorAccessDenied =>
                    $"无法监听 {_endpointOptions.UrlPrefix}：HTTP.sys 拒绝访问（Win32 {queueException.Win32Error}）。",
                _ => queueException.Message
            };
        }

        return $"启动本地 HTTP 服务失败：{exception.Message}";
    }

    private void SetState(LocalHttpServerState state, string? error)
    {
        lock (_sync)
        {
            if (_state == state && string.Equals(_lastError, error, StringComparison.Ordinal))
            {
                return;
            }

            _state = state;
            _lastError = error;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
