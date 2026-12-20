using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OhMyLockScreen.Core.Abstractions.Services.Audio;
using OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;
using OhMyLockScreen.Core.Abstractions.Services.Mcp;
using OhMyLockScreen.Core.Abstractions.Services.Plugins;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using OhMyLockScreen.Core.Abstractions.Services.WallpaperEngine;
using OhMyLockScreen.Core.Extensions.Rpc;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.FutariNo.Services.Audio;
using OhMyLockScreen.FutariNo.Services.LockScreenProvider;
using OhMyLockScreen.FutariNo.Services.Mcp;
using OhMyLockScreen.FutariNo.Services.WallpaperEngine;
using OhMyLockScreen.Services.Audio;

namespace OhMyLockScreen.FutariNo;

internal static partial class Program
{
    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddRpcService<IApplicationSessionRpc>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IAudioSpectrumSource, WasapiSpectrumSource>();
        services.AddSingleton<AudioSpectrumService>();
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<AudioSpectrumService>());
        services.AddSingleton<ILockScreenProviderRpc, LockScreenProviderService>();
        services.AddSingleton<ILockScreenUnlockRpc, LockScreenUnlockService>();
        services.AddSingleton<IAudioSpectrumRpc, AudioSpectrumHost>();
        services.AddSingleton<IMcpHttpQueueRpc, McpHttpQueueHost>();
        services.AddSingleton<IWallpaperEngineLibraryRpc, WallpaperEngineLibraryHost>();
    }

    private static void RegisterTargets(RpcSession session, IServiceProvider services)
    {
        session.AddTarget(services.GetRequiredService<ILockScreenProviderRpc>());
        session.AddTarget(services.GetRequiredService<ILockScreenUnlockRpc>());
        session.AddTarget(services.GetRequiredService<IAudioSpectrumRpc>());
        session.AddTarget(services.GetRequiredService<IMcpHttpQueueRpc>());
        session.AddTarget(services.GetRequiredService<IWallpaperEngineLibraryRpc>());
        session.AddTarget(services.GetRequiredService<IFutariNoPluginRpc>());
        session.AddPluginTargets(services);
    }
}
