using System.Reflection;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Services.Rpc;

/// <summary>只缓存方法的调用方式，每次调用都从当前连接取得实际的源生成代理。</summary>
internal class RpcForwarder<TService> : DispatchProxy where TService : class
{
    private delegate object InvokeMethod(RpcConnection connection, object?[] arguments);

    private static readonly Lazy<Dictionary<MethodInfo, InvokeMethod>> Methods = new(BuildMethods);
    private RpcConnection _connection = null!;

    internal static void Validate() => _ = Methods.Value;

    internal static TService Create(RpcConnection connection)
    {
        var proxy = Create<TService, RpcForwarder<TService>>();
        ((RpcForwarder<TService>)(object)proxy)._connection = connection;
        return proxy;
    }

    protected override object Invoke(MethodInfo? targetMethod, object?[]? args) =>
        Methods.Value[targetMethod!](_connection, args ?? []);

    private static Dictionary<MethodInfo, InvokeMethod> BuildMethods()
    {
        var methods = new Dictionary<MethodInfo, InvokeMethod>();
        foreach (var contract in typeof(TService).GetInterfaces().Prepend(typeof(TService)))
        {
            foreach (var method in contract.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                var parameters = method.GetParameters();
                var result = method.ReturnType;
                var kind = result.IsGenericType ? result.GetGenericTypeDefinition() : result;
                if (method.IsGenericMethod || method.IsSpecialName ||
                    parameters.Any(p => p.ParameterType.IsByRef ||
                        p.ParameterType == typeof(CancellationToken) && p.Position != parameters.Length - 1) ||
                    kind != typeof(Task) && kind != typeof(ValueTask) &&
                    kind != typeof(Task<>) && kind != typeof(ValueTask<>))
                {
                    throw new ArgumentException($"不支持的 RPC 方法 {contract.FullName}.{method.Name}。");
                }

                var call = new Call(method, parameters.LastOrDefault()?.ParameterType == typeof(CancellationToken));
                methods.Add(method, call.CreateInvoker(result));
            }
        }

        return methods;
    }

    private sealed class Call(MethodInfo method, bool hasToken)
    {
        private readonly MethodInvoker _invoker = MethodInvoker.Create(method);
        private readonly bool _connectedOnly = method.IsDefined(typeof(RpcConnectedOnlyAttribute));

        internal InvokeMethod CreateInvoker(Type result)
        {
            if (result == typeof(Task))
            {
                return (connection, args) => InvokeValueTaskAsync(connection, args).AsTask();
            }

            if (result == typeof(ValueTask))
            {
                return (connection, args) => InvokeValueTaskAsync(connection, args);
            }

            var factory = typeof(Call).GetMethod(nameof(CreateGenericInvoker),
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            return (InvokeMethod)factory.MakeGenericMethod(result.GenericTypeArguments[0])
                .Invoke(this, [result.GetGenericTypeDefinition() == typeof(Task<>)])!;
        }

        private InvokeMethod CreateGenericInvoker<TResult>(bool task) => task
            ? (connection, args) => InvokeValueTaskAsync<TResult>(connection, args).AsTask()
            : (connection, args) => InvokeValueTaskAsync<TResult>(connection, args);

        private async ValueTask<object> StartAsync(RpcConnection connection, object?[] args)
        {
            var token = hasToken ? (CancellationToken)args[^1]! : default;
            var session = await connection.GetSessionAsync(_connectedOnly, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // 从此处开始，断线不能自动重放调用，远端可能已经产生副作用。
            return _invoker.Invoke(session.GetProxy<TService>(), args.AsSpan())!;
        }

        private async ValueTask InvokeValueTaskAsync(RpcConnection connection, object?[] args)
        {
            try
            {
                var call = await StartAsync(connection, args).ConfigureAwait(false);
                var result = call is Task task ? new ValueTask(task) : (ValueTask)call;
                await result.ConfigureAwait(false);
            }
            catch (RemoteMethodNotFoundException error) when (connection.IsPluginService<TService>())
            {
                throw new RpcUnavailableException($"插件服务 {typeof(TService).FullName} 当前不可用。", error);
            }
        }

        private async ValueTask<TResult> InvokeValueTaskAsync<TResult>(RpcConnection connection, object?[] args)
        {
            try
            {
                var call = await StartAsync(connection, args).ConfigureAwait(false);
                var result = call is Task<TResult> task ? new ValueTask<TResult>(task) : (ValueTask<TResult>)call;
                return await result.ConfigureAwait(false);
            }
            catch (RemoteMethodNotFoundException error) when (connection.IsPluginService<TService>())
            {
                throw new RpcUnavailableException($"插件服务 {typeof(TService).FullName} 当前不可用。", error);
            }
        }
    }
}
