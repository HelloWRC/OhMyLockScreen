using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Abstractions.Services.Plugins;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using OhMyLockScreen.Core.Models.Rpc;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.Core.Services.Logging;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.FutariNo.Hosting;
using OhMyLockScreen.FutariNo.Services.Plugins;
using Windows.ApplicationModel;
using Windows.Storage;

namespace OhMyLockScreen.FutariNo;

internal static partial class Program
{
    private static void ConfigureLogging(ILoggingBuilder logging)
    {
        logging.AddFilter<FileLoggerProvider>(null, FileLoggerProvider.MinimumLevel);
        logging.Services.AddSingleton<ILoggerProvider>(services => new FileLoggerProvider(
            Path.Combine(ApplicationData.Current.LocalFolder.Path, FileLoggerProvider.DirectoryName),
            services.GetService<TimeProvider>() ?? TimeProvider.System, LogSource.FutariNo));
    }

    private static async Task<int> RunHostAsync()
    {
        IHost? host = null;
        PluginAuthorizationService? plugins = null;
        using var logging = LoggerFactory.Create(ConfigureLogging);
        var logger = logging.CreateLogger(typeof(Program));
        try
        {
            using var timeout = new CancellationTokenSource(FutariNoStartup.Timeout);
            logger.LogInformation("FutariNo {Version} 启动，进程 ID {ProcessId}", IAppHost.AppVersionLong, Environment.ProcessId);
            var pipes = new AppContainerPipe(logging.CreateLogger<AppContainerPipe>());
            var (startup, stream) = await pipes.AcceptStartupAsync(timeout.Token);
            await using var pipe = stream;
            plugins = PreparePlugins(startup.ProcessId, logging, timeout.Token);
            host = new HostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton(logging);
                    services.AddSingleton(pipes);
                    services.AddSingleton<IFutariNoPluginRpc>(plugins);
                    ConfigureServices(services);
                })
                .ConfigureServices(plugins.RegisterPlugins)
                .Build();
            var services = host.Services;
            try
            {
                var connection = services.GetRequiredService<RpcConnection>();
                using var session = connection.CreateSession(pipe);
                RegisterTargets(session, services);
                session.StartListening();
                connection.Attach(session);
                var application = services.GetRequiredService<IApplicationSessionRpc>();
                if (!await application.ConfirmSessionAsync(startup.SessionId, startup.Proof, timeout.Token)
                    .WaitAsync(timeout.Token))
                {
                    logger.LogWarning("主应用拒绝了 RPC 会话");
                    return 2;
                }

                logger.LogInformation("已连接主应用进程 {ProcessId}，RPC 服务就绪", startup.ProcessId);
                plugins.ConfirmSession();
                // 插件的后台服务启动时可能反向调用主应用，连接必须已可用。
                await host.StartAsync(timeout.Token).WaitAsync(timeout.Token);
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                // 等待断链取消传递到各服务，给暂存清理与采集释放留出时间。
                await session.Completion.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (session.Completion.Exception is { } failure)
                {
                    logger.LogWarning(failure, "RPC 连接异常断开");
                }

                await session.DispatchCompletion.WaitAsync(TimeSpan.FromSeconds(5));
                return 0;
            }
            finally
            {
                await host.StopAsync(TimeSpan.FromSeconds(5));
                logger.LogInformation("FutariNo 服务已停止");
            }
        }
        catch (Exception error)
        {
            logger.LogError(error, "FutariNo 服务运行失败");
            try
            {
                var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, FutariNoStartup.DirectoryName);
                Directory.CreateDirectory(directory);
                await File.WriteAllTextAsync(Path.Combine(directory, "last-error.txt"),
                    $"{DateTimeOffset.UtcNow:O} {error.GetType().Name}: {error.Message}");
            }
            catch
            {
                // A failed launch can also mean that the package data folder is unavailable.
            }

            return 1;
        }
        finally
        {
            host?.Dispose();
            plugins?.Dispose();
        }
    }

    private static PluginAuthorizationService PreparePlugins(int processId, ILoggerFactory logging, CancellationToken token)
    {
        var logger = logging.CreateLogger<PluginAuthorizationService>();
        var catalog = new PluginCatalog(ApplicationData.Current.LocalFolder.Path, logging.CreateLogger<PluginCatalog>());
        var dialog = new PluginAuthorizationDialog();
        PluginAuthorizationService? plugins = null;
        try
        {
            using var application = Process.GetProcessById(processId);
            var started = application.StartTime.ToUniversalTime().Ticks;
            // MSIX 可能将 AppData 写入重定向到同包 UWP 可访问的位置。
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!Path.IsPathFullyQualified(profile)) throw new DirectoryNotFoundException();
            var path = Path.Combine(profile, $".OhMyLockScreen.FutariNo-{Package.Current.Id.FamilyName}");
            PluginFiles.RejectLink(catalog.RootPath);
            if (!Directory.Exists(path) && (!Directory.Exists(catalog.RootPath) ||
                !Directory.EnumerateDirectories(catalog.RootPath).Any()))
            {
                return new PluginAuthorizationService(catalog, null, 0, dialog, logger);
            }
            plugins = new PluginAuthorizationService(catalog, new PluginAuthorizationStore(path), started, dialog, logger);
            plugins.PrepareStartup(token);
            return plugins;
        }
        catch (Exception exception)
        {
            plugins?.Dispose();
            logger.LogWarning("无法核验插件授权，本次仅运行内置服务，{ErrorType}", exception.GetType().Name);
            return new PluginAuthorizationService(catalog, null, 0, dialog, logger);
        }
    }
}
