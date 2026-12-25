using Microsoft.Extensions.Logging;

namespace OhMyLockScreen.Core.Services.Rpc;

/// <summary>在一次主机生命周期中共享建连任务。业务调用的取消只结束本次等待。</summary>
public sealed class RpcConnection : IDisposable
{
    private readonly object _sync = new();
    private readonly IRpcRegistration[] _registrations;
    private readonly ILogger<RpcSession>? _sessionLogger;
    private readonly CancellationTokenSource _stop = new();
    private Func<CancellationToken, Task<RpcSession>>? _connect;
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<RpcSession>? _attempt;
    private Task _disconnect = Task.CompletedTask;
    private RpcSession? _current;
    private bool _suspended;
    private bool _disposed;

    internal RpcConnection(IEnumerable<IRpcRegistration> registrations, ILogger<RpcSession>? sessionLogger)
    {
        _registrations = registrations.ToArray();
        _sessionLogger = sessionLogger;
    }

    public event EventHandler? Connected;
    public event EventHandler? Disconnected;
    public event EventHandler<Exception>? ConnectionFailed;

    public bool IsConnected
    {
        get
        {
            lock (_sync)
            {
                return _current is { Completion.IsCompleted: false };
            }
        }
    }

    public RpcSession CreateSession(Stream stream) => new(stream, _registrations, _sessionLogger);

    internal bool IsPluginService<T>() =>
        _registrations.Any(registration => registration.Contract == typeof(T) && registration.Plugin != null);

    public void Start(Func<CancellationToken, Task<RpcSession>> connect)
    {
        ArgumentNullException.ThrowIfNull(connect);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started.Task.IsCompleted)
            {
                throw new InvalidOperationException("RPC 连接已启动。");
            }

            _connect = connect;
            _started.SetResult();
            StartAttemptLocked();
        }
    }

    internal RpcSession CreateClientSession(Stream stream) =>
        new(stream, _registrations, _sessionLogger) { Owner = this };

    // 无调用上下文的后台回调只发往 UWP，绝不自动切换至另一个客户端。
    internal void SetPrimaryClient(RpcSession? client)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _current = client;
            _started.TrySetResult();
        }
    }

    public void Attach(RpcSession session)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started.Task.IsCompleted)
            {
                throw new InvalidOperationException("RPC 连接已启动。");
            }

            _current = session;
            _started.SetResult();
        }
    }

    public void Suspend()
    {
        lock (_sync)
        {
            _suspended = true;
        }
    }

    internal async Task DisconnectForRestartAsync(CancellationToken token)
    {
        Task closed;
        lock (_sync)
        {
            _suspended = true;
            if (_current != null) RetireLocked(_current);
            closed = _disconnect;
        }
        await closed.WaitAsync(token).ConfigureAwait(false);
    }

    public void Resume()
    {
        lock (_sync)
        {
            _suspended = false;
            if (!_disposed && _current is null && _connect is not null)
            {
                StartAttemptLocked();
            }
        }
    }

    public async Task EnsureConnectedAsync(CancellationToken cancellationToken = default) =>
        _ = await GetSessionAsync(false, cancellationToken).ConfigureAwait(false);

    internal async ValueTask<RpcSession> GetSessionAsync(bool connectedOnly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (RpcSession.Caller.Value is { } caller && ReferenceEquals(caller.Owner, this))
        {
            if (caller.Completion.IsCompleted) throw new RpcUnavailableException("调用方已断开。");
            return caller;
        }
        if (!connectedOnly)
        {
            await _started.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        Task<RpcSession> attempt;
        lock (_sync)
        {
            if (_current is { Completion.IsCompleted: false })
            {
                return _current;
            }

            if (_disposed || _suspended || connectedOnly || _connect is null)
            {
                throw new RpcUnavailableException("RPC 会话未连接。");
            }

            attempt = StartAttemptLocked();
        }

        return await attempt.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private Task<RpcSession> StartAttemptLocked()
    {
        // 调用方也可能先于 Completion 的延续发现断链。两条路径按同一顺序交接会话。
        if (_current is { Completion.IsCompleted: true } previous)
        {
            RetireLocked(previous);
        }

        if (_attempt is { IsCompleted: false })
        {
            return _attempt;
        }

        var connect = _connect!;
        var token = _stop.Token;
        var disconnect = _disconnect;
        _attempt = Task.Run(async () =>
        {
            await disconnect.ConfigureAwait(false);
            lock (_sync)
            {
                if (_disposed || _suspended)
                {
                    _attempt = null;
                    throw new RpcUnavailableException("主机已停止或挂起。");
                }
            }

            return await ConnectAsync(connect, token).ConfigureAwait(false);
        });
        // 启动和自动重连没有调用方等待，失败通过 ConnectionFailed 统一报告。
        _ = _attempt.ContinueWith(task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return _attempt;
    }

    private async Task<RpcSession> ConnectAsync(Func<CancellationToken, Task<RpcSession>> connect, CancellationToken token)
    {
        RpcSession session;
        try
        {
            token.ThrowIfCancellationRequested();
            session = await connect(token).ConfigureAwait(false);
            lock (_sync)
            {
                if (_disposed || session.Completion.IsCompleted)
                {
                    session.Dispose();
                    throw new RpcUnavailableException("RPC 会话已关闭。");
                }

                _current = session;
                _attempt = null;
            }
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                Notify(ConnectionFailed, handler => handler(this, error));
            }

            throw new RpcUnavailableException("无法连接 FutariNo。", error);
        }

        Notify(Connected, handler => handler(this, EventArgs.Empty));
        _ = ObserveDisconnectAsync(session);
        return session;
    }

    private async Task ObserveDisconnectAsync(RpcSession session)
    {
        await session.Completion.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lock (_sync)
        {
            if (!ReferenceEquals(session, _current))
            {
                return;
            }

            RetireLocked(session);
            if (!_disposed && !_suspended)
            {
                StartAttemptLocked();
            }
        }
    }

    private void RetireLocked(RpcSession session)
    {
        _current = null;
        _disconnect = Task.Run(() =>
        {
            session.Dispose();
            Notify(Disconnected, handler => handler(this, EventArgs.Empty));
        });
    }

    private static void Notify<T>(T? handlers, Action<T> invoke) where T : Delegate
    {
        // 单个业务服务的恢复异常不能阻止其他订阅者收到状态变化或后续重连。
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                invoke(handler);
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceError(error.ToString());
            }
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        if (_attempt is not null)
        {
            await ((Task)_attempt).WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        await _disconnect.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        RpcSession? session;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _started.TrySetResult();
            session = _current;
            _current = null;
            _connect = null;
        }

        _stop.Cancel();
        session?.Dispose();
        _stop.Dispose();
    }
}
