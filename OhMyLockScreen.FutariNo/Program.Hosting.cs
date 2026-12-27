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
        using var owner = new Mutex(false, $@"Local\{Package.Current.Id.FamilyName}.ServiceHost", out var created);
        if (!created) return 0;
        var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, FutariNoStartup.DirectoryName);
        Directory.CreateDirectory(directory);
        using var lease = File.Open(Path.Combine(directory, FutariNoStartup.HostLease),
            FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read);

        IHost? host = null;
        PluginAuthorizationService? plugins = null;
        using var logging = LoggerFactory.Create(ConfigureLogging);
        var logger = logging.CreateLogger(typeof(Program));
        try
        {
            using var timeout = new CancellationTokenSource(FutariNoStartup.Timeout);
            logger.LogInformation("FutariNo {Version} 启动，进程 ID {ProcessId}", IAppHost.AppVersionLong, Environment.ProcessId);
            var pipes = new AppContainerPipe(logging.CreateLogger<AppContainerPipe>());
            // 屏保启动器同时创建 Desktop 和服务宿主，请求可能稍后才到达。
            var incoming = await pipes.AcceptStartupAsync(timeout.Token);
            while (incoming == null)
            {
                await Task.Delay(100, timeout.Token);
                incoming = await pipes.AcceptStartupAsync(timeout.Token);
            }
            var (startup, stream) = incoming.Value;
            await using var pipe = stream;
            using var origin = ClientSessions.VerifyClient(startup.ProcessId, out var role);
            if (role == ClientSessions.Role.Desktop) throw new UnauthorizedAccessException("桌面预览不能启动服务宿主。");
            using var existing = role == ClientSessions.Role.Editor ? DesktopCoordinator.FindExisting(origin) : null;
            var started = origin.StartTime.ToUniversalTime().Ticks;
            if (existing != null) started = Math.Min(started, existing.StartTime.ToUniversalTime().Ticks);
            plugins = PreparePlugins(started, logging, timeout.Token);
            host = new HostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton(logging);

                    services.AddSingleton<IFutariNoPluginRpc>(plugins);
                    ConfigureServices(services);
                })
                .ConfigureServices(plugins.RegisterPlugins)
                .Build();
            var services = host.Services;
            if (existing != null) services.GetRequiredService<DesktopCoordinator>().Adopt(existing);
            try
            {
                using var clients = new ClientSessions(services, logger);
                await clients.AttachAsync(pipes, startup, pipe, timeout.Token);
                plugins.ConfirmSession();
                await host.StartAsync(timeout.Token).WaitAsync(timeout.Token);
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                await clients.RunAsync();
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

    private static PluginAuthorizationService PreparePlugins(long started, ILoggerFactory logging, CancellationToken token)
    {
        var logger = logging.CreateLogger<PluginAuthorizationService>();
        var catalog = new PluginCatalog(ApplicationData.Current.LocalFolder.Path, logging.CreateLogger<PluginCatalog>());
        var dialog = new PluginAuthorizationDialog();
        PluginAuthorizationService? plugins = null;
        try
        {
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
            plugins = new PluginAuthorizationService(catalog, new PluginAuthorizationStore(path), started, dialog, logger, TimeProvider.System);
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
