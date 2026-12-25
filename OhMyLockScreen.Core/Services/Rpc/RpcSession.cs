using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Plugins;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Services.Rpc;

internal interface IRpcRegistration
{
    Type Contract { get; }
    PluginInfo? Plugin { get; }
    object Attach(JsonRpc rpc);
}

internal sealed class RpcRegistration<TService> : IRpcRegistration where TService : class
{
    public Type Contract => typeof(TService);
    public PluginInfo? Plugin { get; init; }

    public object Attach(JsonRpc rpc) => rpc.Attach<TService>(new JsonRpcProxyOptions
    {
        MethodNameTransform = PluginRpcRoute.Transform<TService>(Plugin),
        ProxySource = JsonRpcProxyOptions.ProxyImplementation.AlwaysSourceGenerated
    });
}

/// <summary>一条双向流只属于一个 JsonRpc 实例，代理及目标随连接一起释放。</summary>
public sealed class RpcSession : IDisposable
{
    internal static readonly AsyncLocal<RpcSession?> Caller = new();
    internal RpcConnection? Owner { get; init; }
    private readonly JsonRpc _rpc;
    private readonly ILogger<RpcSession>? _logger;
    private readonly Dictionary<Type, object> _proxies = [];
    private int _disposed;

    internal RpcSession(Stream stream, IEnumerable<IRpcRegistration> registrations, ILogger<RpcSession>? logger = null)
    {
        _logger = logger;
        _rpc = new JsonRpc(new HeaderDelimitedMessageHandler(stream, new SystemTextJsonFormatter()))
        {
            CancelLocallyInvokedMethodsWhenConnectionIsClosed = true
        };
        try
        {
            foreach (var registration in registrations)
            {
                if (registration.Plugin is { IsLoaded: false }) continue;
                try
                {
                    _proxies.Add(registration.Contract, registration.Attach(_rpc));
                    if (registration.Plugin != null)
                    {
                        _logger?.LogDebug("已创建插件 {PluginId} 的 RPC 代理 {Contract}",
                            PluginManifest.LogId(registration.Plugin.Manifest.Id), registration.Contract.FullName);
                    }
                }
                catch (Exception exception) when (registration.Plugin is not null)
                {
                    registration.Plugin.Error = $"无法创建 RPC 代理 {registration.Contract.FullName}，{exception.Message}";
                    _logger?.LogError("无法创建插件 {PluginId} 的 RPC 代理 {Contract}，错误类型 {ErrorType}",
                        PluginManifest.LogId(registration.Plugin.Manifest.Id), registration.Contract.FullName, exception.GetType().Name);
                }
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public Task Completion => _rpc.Completion;

    public Task DispatchCompletion => _rpc.DispatchCompletion;

    public void AddTarget<TContract>(TContract service) where TContract : class
        => AddTarget(service, null);

    internal void AddTarget<TContract>(TContract service, PluginInfo? plugin) where TContract : class
    {
        if (!typeof(TContract).IsInterface || !typeof(TContract).IsDefined(typeof(JsonRpcContractAttribute), false))
        {
            throw new ArgumentException($"{typeof(TContract).FullName} 必须是声明了 JsonRpcContract 的接口。");
        }

        if (plugin != null && Owner != null)
        {
            service = RpcCaller<TContract>.Bind(service, this);
        }
        _rpc.AddLocalRpcTarget<TContract>(service, plugin == null ? null : new JsonRpcTargetOptions
        {
            MethodNameTransform = PluginRpcRoute.Transform<TContract>(plugin)
        });
        if (plugin != null)
        {
            _logger?.LogDebug("已发布插件 {PluginId} 的 RPC 服务 {Contract}",
                PluginManifest.LogId(plugin.Manifest.Id), typeof(TContract).FullName);
        }
    }

    internal void AddPluginTargets(IServiceProvider services)
    {
        foreach (var target in services.GetServices<IPluginRpcTarget>())
        {
            if (!target.Plugin.IsLoaded) continue;
            try
            {
                target.Register(this, services);
            }
            catch (Exception exception)
            {
                target.Plugin.Error = $"无法发布 RPC 服务，{exception.Message}";
                _logger?.LogError("无法发布插件 {PluginId} 的 RPC 服务，错误类型 {ErrorType}",
                    PluginManifest.LogId(target.Plugin.Manifest.Id), exception.GetType().Name);
            }
        }
    }

    public void StartListening() => _rpc.StartListening();

    internal T GetProxy<T>() where T : class => _proxies.TryGetValue(typeof(T), out var proxy)
        ? (T)proxy
        : throw new RpcUnavailableException($"RPC 服务 {typeof(T).FullName} 不可用。");

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _rpc.Dispose();
        foreach (var proxy in _proxies.Values.OfType<IDisposable>())
        {
            proxy.Dispose();
        }
    }
}
