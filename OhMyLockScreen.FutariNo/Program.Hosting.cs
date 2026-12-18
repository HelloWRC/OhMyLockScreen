using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using OhMyLockScreen.Core.Models.Rpc;
using OhMyLockScreen.Core.Services.Logging;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.FutariNo.Hosting;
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
        ILogger? logger = null;
        try
        {
            host = new HostBuilder()
                .ConfigureLogging(ConfigureLogging)
                .ConfigureServices(ConfigureServices)
                .Build();
            using var timeout = new CancellationTokenSource(FutariNoStartup.Timeout);
            var services = host.Services;
            logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Program));
            logger.LogInformation("FutariNo {Version} 启动，进程 ID {ProcessId}", IAppHost.AppVersionLong, Environment.ProcessId);
            var pipes = services.GetRequiredService<AppContainerPipe>();
            var (startup, stream) = await pipes.AcceptStartupAsync(timeout.Token);
            await using var pipe = stream;
            await host.StartAsync(timeout.Token);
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
            logger?.LogError(error, "FutariNo 服务运行失败");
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
        }
    }
}
