using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Core.Plugins;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Services.Rpc;

internal interface IPluginRpcTarget
{
    PluginInfo Plugin { get; }
    void Register(RpcSession session, IServiceProvider services);
}

internal sealed class PluginRpcTarget<T>(PluginInfo plugin) : IPluginRpcTarget where T : class
{
    public PluginInfo Plugin => plugin;

    public void Register(RpcSession session, IServiceProvider services) =>
        session.AddTarget(services.GetRequiredService<T>(), plugin);
}

internal static class PluginRpcRoute
{
    // 两端使用同样的命名前缀区分插件和内置方法。前缀不能证明请求来源。
    internal static Func<string, string> Transform<T>(PluginInfo? plugin) => plugin is null
        ? static method => method
        : CommonMethodNameTransforms.Prepend($"plugins/{plugin.Manifest.Id}/{typeof(T).FullName}/");
}
