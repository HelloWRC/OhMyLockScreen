using StreamJsonRpc;

namespace OhMyLockScreen.Core.Services.Rpc;

internal interface IRpcRegistration
{
    Type Contract { get; }
    object Attach(JsonRpc rpc);
}

internal sealed class RpcRegistration<TService> : IRpcRegistration where TService : class
{
    public Type Contract => typeof(TService);

    public object Attach(JsonRpc rpc) => rpc.Attach<TService>(new JsonRpcProxyOptions
    {
        ProxySource = JsonRpcProxyOptions.ProxyImplementation.AlwaysSourceGenerated
    });
}

/// <summary>一条双向流只属于一个 JsonRpc 实例，代理及目标随连接一起释放。</summary>
public sealed class RpcSession : IDisposable
{
    private readonly JsonRpc _rpc;
    private readonly Dictionary<Type, object> _proxies = [];
    private int _disposed;

    internal RpcSession(Stream stream, IEnumerable<IRpcRegistration> registrations)
    {
        _rpc = new JsonRpc(new HeaderDelimitedMessageHandler(stream, new SystemTextJsonFormatter()))
        {
            CancelLocallyInvokedMethodsWhenConnectionIsClosed = true
        };
        try
        {
            foreach (var registration in registrations)
            {
                _proxies.Add(registration.Contract, registration.Attach(_rpc));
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
    {
        if (!typeof(TContract).IsInterface || !typeof(TContract).IsDefined(typeof(JsonRpcContractAttribute), false))
        {
            throw new ArgumentException($"{typeof(TContract).FullName} 必须是声明了 JsonRpcContract 的接口。");
        }

        _rpc.AddLocalRpcTarget<TContract>(service, null);
    }

    public void StartListening() => _rpc.StartListening();

    internal T GetProxy<T>() where T : class => (T)_proxies[typeof(T)];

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
