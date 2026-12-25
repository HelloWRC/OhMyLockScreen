using System.Reflection;
using System.Runtime.ExceptionServices;

namespace OhMyLockScreen.Core.Services.Rpc;

// 插件服务是单例。一次入站调用及其异步延续只能回调发起请求的会话。
internal class RpcCaller<T> : DispatchProxy where T : class
{
    private RpcSession _session = null!;
    private T _target = null!;

    internal static T Bind(T target, RpcSession session)
    {
        var proxy = Create<T, RpcCaller<T>>();
        var caller = (RpcCaller<T>)(object)proxy;
        caller._session = session;
        caller._target = target;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var previous = RpcSession.Caller.Value;
        RpcSession.Caller.Value = _session;
        try
        {
            return targetMethod!.Invoke(_target, args);
        }
        catch (TargetInvocationException e) when (e.InnerException != null)
        {
            ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
        finally
        {
            RpcSession.Caller.Value = previous;
        }
    }
}
