using OhMyLockScreen.FutariNo.Helpers.Security;
using System.ComponentModel;
using System.Security.Principal;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Abstractions.Services.Http;
using OhMyLockScreen.Core.Models.Http;
using Windows.ApplicationModel;
using Windows.Storage;

namespace OhMyLockScreen.FutariNo.Services.Http;

internal sealed class HttpQueueHost : IHttpQueueRpc, IDisposable
{
    private readonly Func<OpenHttpQueueRequest, CancellationToken, Task<IDisposable>> _create;
    private readonly CancellationToken _stopping;
    private readonly ILogger<HttpQueueHost>? _logger;
    private readonly Dictionary<string, Lease> _leases = new(StringComparer.Ordinal);
    private bool _disposed;

    public HttpQueueHost(IHostApplicationLifetime lifetime, ILogger<HttpQueueHost> logger)
        : this(CreateControllerAsync, lifetime.ApplicationStopping)
    {
        _logger = logger;
    }

    internal HttpQueueHost(
        Func<OpenHttpQueueRequest, CancellationToken, Task<IDisposable>> create,
        CancellationToken stopping = default)
    {
        _create = create;
        _stopping = stopping;
    }

    public async Task<OpenHttpQueueResult> OpenHttpQueueAsync(
        OpenHttpQueueRequest request, CancellationToken cancellationToken)
    {
        if (!HttpQueueProtocol.IsValidRequestId(request.RequestId) ||
            request.QueueName != HttpQueueProtocol.QueueNamePrefix + request.RequestId ||
            !HttpQueueProtocol.TryValidateLoopbackUrlPrefix(request.UrlPrefix, out _))
        {
            return new(request.RequestId, false, null, null, null, "HTTP 队列请求无效。");
        }

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopping);
        var token = operation.Token;
        token.ThrowIfCancellationRequested();
        var lease = new Lease();
        lock (_leases)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_leases.TryAdd(request.RequestId, lease))
            {
                return new(request.RequestId, false, null, null, null, "HTTP 队列租约已存在。");
            }
        }

        IDisposable? controller = null;
        try
        {
            controller = await _create(request, token).ConfigureAwait(false);
            lock (_leases)
            {
                token.ThrowIfCancellationRequested();
                // 取消或断开连接可能在 HTTP.sys 完成创建之前就释放了租约。
                if (!_leases.TryGetValue(request.RequestId, out var current) || current != lease)
                {
                    return new(request.RequestId, false, null, null, null, "HTTP 队列租约已释放。");
                }

                lease.Controller = controller;
                controller = null;
            }

            _logger?.LogInformation("HTTP.sys 队列已创建");
            return new(request.RequestId, true, request.QueueName, request.UrlPrefix, null, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var win32Error = exception is Win32Exception win32 ? win32.NativeErrorCode : (int?)null;
            _logger?.LogWarning("创建 HTTP.sys 队列失败，Win32 错误 {Win32Error}", win32Error);
            WriteDiagnostic($"初始化 HTTP.sys 队列失败 ({request.UrlPrefix}, Win32={win32Error}): {exception.Message}");
            return new(request.RequestId, false, request.QueueName, request.UrlPrefix, win32Error, exception.Message);
        }
        finally
        {
            lock (_leases)
            {
                if (lease.Controller is null && _leases.TryGetValue(request.RequestId, out var current) && current == lease)
                {
                    _leases.Remove(request.RequestId);
                }
            }

            controller?.Dispose();
        }
    }

    public Task CloseHttpQueueAsync(string requestId, CancellationToken cancellationToken)
    {
        lock (_leases)
        {
            if (_leases.Remove(requestId, out var lease))
            {
                lease.Controller?.Dispose();
            }
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (_leases)
        {
            _disposed = true;
            foreach (var lease in _leases.Values)
            {
                lease.Controller?.Dispose();
            }

            _leases.Clear();
        }
    }

    private static async Task<IDisposable> CreateControllerAsync(OpenHttpQueueRequest request, CancellationToken token)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var userSid = identity.User?.Value ?? throw new InvalidOperationException("无法读取当前用户的安全标识符。");
        var packageSid = AppContainerIdentity.DeriveAppContainerSid(Package.Current.Id.FamilyName);
        var sddl = HttpSysQueueController.BuildQueueSddl(userSid, packageSid);
        return await HttpSysQueueController.CreateAsync(request.QueueName, request.UrlPrefix, sddl, token)
            .ConfigureAwait(false);
    }

    private static void WriteDiagnostic(string message)
    {
        try
        {
            var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, HttpQueueProtocol.DiagnosticDirectoryName);
            Directory.CreateDirectory(directory);
            var logPath = Path.Combine(directory, HttpQueueProtocol.DiagnosticLogFileName);
            File.AppendAllText(logPath, $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }

    private sealed class Lease
    {
        internal IDisposable? Controller { get; set; }
    }
}
