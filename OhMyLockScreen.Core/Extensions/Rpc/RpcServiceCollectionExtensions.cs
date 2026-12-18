using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OhMyLockScreen.Core.Services.Rpc;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Extensions.Rpc;

public static class RpcServiceCollectionExtensions
{
    /// <summary>注册可直接注入的远程服务。连接由宿主在启动时建立。</summary>
    public static IServiceCollection AddRpcService<TService>(this IServiceCollection services)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(services);
        var contract = typeof(TService);
        if (!contract.IsInterface || !contract.IsDefined(typeof(JsonRpcContractAttribute), false))
        {
            throw new ArgumentException($"{contract.FullName} 必须是声明了 JsonRpcContract 的接口。");
        }

        RpcForwarder<TService>.Validate();
        services.TryAddSingleton(provider => new RpcConnection(provider.GetServices<IRpcRegistration>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRpcRegistration, RpcRegistration<TService>>());
        services.TryAddSingleton(provider =>
            RpcForwarder<TService>.Create(provider.GetRequiredService<RpcConnection>()));
        return services;
    }
}
