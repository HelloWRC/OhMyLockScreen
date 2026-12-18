using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Models;
using OhMyLockScreen.Models.Mcp;
using OhMyLockScreen.Core;

namespace OhMyLockScreen.Services.Mcp;

public sealed class McpServerConfigurator(Action<IMcpServerBuilder> configure)
{
    internal void Apply(IMcpServerBuilder builder)
    {
        configure(builder);
    }
}

public static class McpServiceCollectionExtensions
{
    public static IServiceCollection AddMcpServerFoundation(
        this IServiceCollection services,
        Action<IMcpServerBuilder>? configure = null)
    {
        services.TryAddSingleton<McpServerEndpointOptions>();
        services.TryAddSingleton<IMcpHttpQueueController, FutariNoMcpHttpQueueController>();
        services.TryAddSingleton<McpServerService>();
        services.TryAddSingleton<IMcpServerService>(provider => provider.GetRequiredService<McpServerService>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<McpServerService>());

        if (configure is not null)
        {
            services.AddSingleton(new McpServerConfigurator(configure));
        }

        return services;
    }
}

public sealed class McpServerService : IMcpServerService, IHostedService, IDisposable
{
    private const int ErrorAccessDenied = 5;
    private const int ErrorSharingViolation = 32;
    private const int ErrorAlreadyExists = 183;
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(3);

    private readonly SettingsService _settingsService;
    private readonly IMcpHttpQueueController _queueController;
    private readonly IMcpQueueConnectionEvents? _connectionEvents;
    private readonly McpServerEndpointOptions _endpointOptions;
    private readonly IReadOnlyList<McpServerConfigurator> _configurators;
    private readonly IServiceProvider _applicationServices;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<McpServerService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();

    private Settings? _trackedSettings;
    private McpHttpRuntime? _runtime;
    private IMcpHttpQueueLease? _queueLease;
    private CancellationTokenSource? _startupCts;
    private Task _pendingReconcile = Task.CompletedTask;
    private bool _desktopActivated;
    private bool _isStopped;
    private bool _disposed;
    private bool _startFailedForCurrentEnable;
    private bool _waitingForConnection;
    private McpServerState _state = McpServerState.Stopped;
    private string? _lastError;

    public McpServerService(
        SettingsService settingsService,
        IMcpHttpQueueController queueController,
        McpServerEndpointOptions endpointOptions,
        IEnumerable<McpServerConfigurator> configurators,
        IServiceProvider applicationServices,
        ILoggerFactory loggerFactory,
        ILogger<McpServerService> logger)
    {
        _settingsService = settingsService;
        _queueController = queueController;
        _connectionEvents = queueController as IMcpQueueConnectionEvents;
        _endpointOptions = endpointOptions;
        _configurators = configurators.ToArray();
        _applicationServices = applicationServices;
        _loggerFactory = loggerFactory;
        _logger = logger;
    }

    public McpServerState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public string EndpointUrl => _endpointOptions.EndpointUrl;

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
            ? StartupTelemetry.BeginHostedServiceStart(nameof(McpServerService))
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
            if (_disposed || _isStopped || !_desktopActivated || !_settingsService.Settings.EnableMcpServer ||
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
            if (_desktopActivated && _settingsService.Settings.EnableMcpServer)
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
            _desktopActivated = true;
            QueueReconcileLocked();
        }
    }

    public void NotifyDesktopDeactivated()
    {
        CancellationTokenSource? inFlightStartup;
        lock (_sync)
        {
            if (_disposed || _isStopped || !_desktopActivated)
            {
                return;
            }

            _desktopActivated = false;
            _startFailedForCurrentEnable = false;
            inFlightStartup = _startupCts;
            QueueReconcileLocked();
        }

        inFlightStartup?.Cancel();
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
            DetachListeners();
            inFlightStartup = _startupCts;
        }

        inFlightStartup?.Cancel();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopRuntimeAsync(cancellationToken).ConfigureAwait(false);
            SetState(McpServerState.Stopped, null);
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
                _logger.LogError(exception, "释放 MCP 服务运行时失败");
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
    }

    private void DetachListeners()
    {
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
            if (!_settingsService.Settings.EnableMcpServer)
            {
                _startFailedForCurrentEnable = false;
            }

            if (_desktopActivated)
            {
                QueueReconcileLocked();
            }
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!string.IsNullOrEmpty(args.PropertyName) &&
            !string.Equals(args.PropertyName, nameof(Settings.EnableMcpServer), StringComparison.Ordinal))
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed || _isStopped)
            {
                return;
            }

            if (!_settingsService.Settings.EnableMcpServer)
            {
                _startFailedForCurrentEnable = false;
                _startupCts?.Cancel();
            }

            if (_desktopActivated)
            {
                QueueReconcileLocked();
            }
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
                if (resetFailureState || State != McpServerState.Failed)
                {
                    SetState(McpServerState.Stopped, null);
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
            var enabled = _settingsService.Settings.EnableMcpServer;
            if (!enabled || !_desktopActivated)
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
            if (_disposed || _isStopped || !_desktopActivated || !_settingsService.Settings.EnableMcpServer)
            {
                return;
            }

            startupCts = new CancellationTokenSource();
            _startupCts = startupCts;
        }

        SetState(McpServerState.Starting, null);

        IMcpHttpQueueLease? lease = null;
        McpHttpRuntime? runtime = null;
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
                SetState(McpServerState.Stopped, null);
                return;
            }

            var queueName = lease.QueueName;
            _runtime = runtime;
            _queueLease = lease;
            runtime = null;
            lease = null;

            _logger.LogInformation(
                "MCP 服务已启动：{Endpoint}（队列 {QueueName}）",
                _endpointOptions.EndpointUrl,
                queueName);
            SetState(McpServerState.Running, null);
        }
        catch (Exception) when (startupCts.IsCancellationRequested)
        {
            await DisposeResourcesAsync(runtime, lease).ConfigureAwait(false);
            SetState(McpServerState.Stopped, null);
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

            _logger.LogError(exception, "启动 MCP 服务失败：{Message}", friendlyError);
            SetState(McpServerState.Failed, friendlyError);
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

    private McpHttpRuntime BuildRuntime(string queueName)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("HTTP.sys MCP 服务仅支持 Windows 平台。");
        }

        var mcpServices = new ServiceCollection();
        mcpServices.AddLogging(logging =>
        {
            logging.AddProvider(new ForwardingLoggerProvider(_loggerFactory));
        });
        mcpServices.AddSingleton(_endpointOptions);
        mcpServices.AddSingleton(new McpMainApplicationServices(_applicationServices));
        mcpServices.AddSingleton<McpLoopbackGuard>();
        mcpServices.AddSingleton<McpToolSentryTelemetry>();
        mcpServices.AddSingleton<McpStreamableHttpHandler>();

        var mcpBuilder = mcpServices.AddMcpServer(options =>
        {
            options.ServerInfo = new Implementation
            {
                Name = "OhMyLockScreen",
                Version = IAppHost.AppVersion
            };
        });

        mcpBuilder.WithRequestFilters(filters =>
        {
            filters.AddCallToolFilter(next => (context, cancellationToken) =>
            {
                var telemetry = context.Services?.GetService<McpToolSentryTelemetry>();
                return telemetry is not null
                    ? telemetry.InvokeAsync(context, next, cancellationToken)
                    : next(context, cancellationToken);
            });
        });

        foreach (var configurator in _configurators)
        {
            configurator.Apply(mcpBuilder);
        }

        var serviceProvider = mcpServices.BuildServiceProvider();
        try
        {
            var handler = serviceProvider.GetRequiredService<McpStreamableHttpHandler>();
            var queueLogger = serviceProvider.GetRequiredService<ILogger<McpQueueServer>>();
            var queueServer = new McpQueueServer(queueName, handler.HandleRequestAsync, queueLogger);
            return new McpHttpRuntime(serviceProvider, queueServer);
        }
        catch
        {
            serviceProvider.Dispose();
            throw;
        }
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
        _logger.LogInformation("MCP 服务已停止：{Endpoint}", _endpointOptions.EndpointUrl);
    }

    private static async Task DisposeResourcesAsync(
        McpHttpRuntime? runtime,
        IMcpHttpQueueLease? lease,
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

    private static async Task DisposeRuntimeAsync(McpHttpRuntime runtime, CancellationToken cancellationToken = default)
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
            await runtime.DisposeAsync().ConfigureAwait(false);
        }
    }

    private string FormatStartupError(Exception exception)
    {
        if (exception is McpHttpQueueException queueException)
        {
            return queueException.Win32Error switch
            {
                ErrorSharingViolation or ErrorAlreadyExists =>
                    $"无法监听 {_endpointOptions.EndpointUrl}：端口 {_endpointOptions.Port} 已被其他程序占用或位于系统动态保留端口区间（Win32 {queueException.Win32Error}）。",
                ErrorAccessDenied =>
                    $"无法监听 {_endpointOptions.EndpointUrl}：HTTP.sys 拒绝访问（Win32 {queueException.Win32Error}）。",
                _ => queueException.Message
            };
        }

        return $"启动本地 MCP 服务失败：{exception.Message}";
    }

    private void SetState(McpServerState state, string? error)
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

    private sealed class McpHttpRuntime(
        ServiceProvider serviceProvider,
        McpQueueServer queueServer) : IAsyncDisposable
    {
        public void Start() => queueServer.Start();

        public Task StopAsync(CancellationToken cancellationToken) => queueServer.StopAsync(cancellationToken);

        public ValueTask DisposeAsync()
        {
            queueServer.Dispose();
            return serviceProvider.DisposeAsync();
        }
    }

    private sealed class ForwardingLoggerProvider(ILoggerFactory target) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName)
        {
            return target.CreateLogger(categoryName);
        }

        public void Dispose()
        {
        }
    }
}
