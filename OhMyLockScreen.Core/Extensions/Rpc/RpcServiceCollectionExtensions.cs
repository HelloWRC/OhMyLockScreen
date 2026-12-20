using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.Core.Services.Rpc;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Extensions.Rpc;

public static class RpcServiceCollectionExtensions
{
    /// <summary>注册可直接注入的远程服务。连接由宿主在启动时建立。</summary>
    public static IServiceCollection AddRpcService<TService>(this IServiceCollection services)
        where TService : class
    {
        Validate<TService>(services);
        services.TryAddSingleton(provider => new RpcConnection(
            provider.GetServices<IRpcRegistration>(), provider.GetService<ILogger<RpcSession>>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRpcRegistration, RpcRegistration<TService>>());
        services.TryAddSingleton(provider =>
            RpcForwarder<TService>.Create(provider.GetRequiredService<RpcConnection>()));
        return services;
    }

    /// <summary>通过依赖注入调用当前插件在对端声明的 RPC 服务。</summary>
    public static IServiceCollection AddPluginRpcService<TContract>(
        this IServiceCollection services, HostBuilderContext context) where TContract : class
    {
        var plugin = ValidatePluginContract<TContract>(services, context);
        services.AddSingleton<IRpcRegistration>(new RpcRegistration<TContract> { Plugin = plugin });
        services.AddSingleton(provider =>
            RpcForwarder<TContract>.Create(provider.GetRequiredService<RpcConnection>()));
        return services;
    }

    /// <summary>只公开指定接口的方法。服务实例随宿主存活，重连时重新发布。</summary>
    public static IServiceCollection AddPluginRpcTarget<TContract, TImplementation>(
        this IServiceCollection services, HostBuilderContext context)
        where TContract : class
        where TImplementation : class, TContract
    {
        var plugin = ValidatePluginContract<TContract>(services, context);
        services.AddSingleton<TContract, TImplementation>();
        services.AddSingleton<IPluginRpcTarget>(new PluginRpcTarget<TContract>(plugin));
        return services;
    }

    private static PluginInfo ValidatePluginContract<T>(IServiceCollection services, HostBuilderContext context)
        where T : class
    {
        Validate<T>(services);
        var type = typeof(T);
        if (type.Assembly == typeof(RpcConnection).Assembly || type.IsGenericType ||
            services.Any(descriptor => descriptor.ServiceType == type))
        {
            throw new ArgumentException($"插件 RPC 接口 {type.FullName} 无效或已经注册。");
        }

        return context.GetPluginInfo();
    }

    private static void Validate<TService>(IServiceCollection services) where TService : class
    {
        ArgumentNullException.ThrowIfNull(services);
        var contract = typeof(TService);
        if (!contract.IsInterface || !contract.IsDefined(typeof(JsonRpcContractAttribute), false))
        {
            throw new ArgumentException($"{contract.FullName} 必须是声明了 JsonRpcContract 的接口。");
        }

        RpcForwarder<TService>.Validate();
    }
}
