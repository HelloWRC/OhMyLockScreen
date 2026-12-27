using System.Diagnostics;
using System.IO.Pipes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Abstractions.Services.Audio;
using OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;
using OhMyLockScreen.Core.Abstractions.Services.Mcp;
using OhMyLockScreen.Core.Abstractions.Services.Plugins;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using OhMyLockScreen.Core.Abstractions.Services.WallpaperEngine;
using OhMyLockScreen.Core.Models.Rpc;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.FutariNo.Helpers.Security;
using OhMyLockScreen.FutariNo.Services.Audio;
using OhMyLockScreen.Services.Audio;
using Windows.ApplicationModel;
using Windows.Storage;

namespace OhMyLockScreen.FutariNo.Hosting;

internal sealed class ClientSessions(IServiceProvider services, ILogger logger) : IDisposable
{
    private readonly RpcConnection _connection = services.GetRequiredService<RpcConnection>();
    private readonly DesktopCoordinator _desktop = services.GetRequiredService<DesktopCoordinator>();
    internal enum Role
    {
        Editor,
        Desktop,
        ScreenSaver
    }

    private readonly Dictionary<(Role Role, int ProcessId), Client> _clients = [];

    private sealed record Client(Process Process, IServiceScope Scope, RpcSession Session, AudioSpectrumHost Audio)
        : IDisposable
    {
        public void Dispose()
        {
            Session.Dispose();
            Audio.Dispose();
            Scope.Dispose();
            Process.Dispose();
        }
    }

    internal static Process VerifyClient(int pid, out Role role)
    {
        var process = Process.GetProcessById(pid);
        try
        {
            using var self = Process.GetCurrentProcess();
            var image = process.MainModule?.FileName;
            bool IsImage(string name) => string.Equals(image, Path.Combine(AppContext.BaseDirectory, name),
                StringComparison.OrdinalIgnoreCase);
            var desktop = IsImage("OhMyLockScreen.Desktop.exe");
            if (process.SessionId != self.SessionId || (!desktop && !IsImage("OhMyLockScreen.Uwp.exe")))
                throw new UnauthorizedAccessException("应用进程身份不匹配。");
            var capabilities = PackageProcess.Verify(process);
            role = desktop ? Role.Desktop : Role.Editor;
            if (desktop && capabilities == PackageProcess.ScreenSaverCapabilities(Package.Current.Id.FamilyName))
                role = Role.ScreenSaver;
            return process;
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    internal async Task AttachAsync(AppContainerPipe pipes, FutariNoStartup startup,
        NamedPipeClientStream stream, CancellationToken token)
    {
        var process = VerifyClient(startup.ProcessId, out var role);
        var client = new Client(process, services.CreateScope(), _connection.CreateClientSession(stream),
            new AudioSpectrumHost(services.GetRequiredService<AudioSpectrumService>(), pipes));
        try
        {
            RetireClosed();
            // 屏保预览与全屏的权限相同，按核验过的进程隔离连接，其他角色仍只允许一个客户端。
            var key = (role, role == Role.ScreenSaver ? process.Id : 0);
            if (_clients.ContainsKey(key))
                throw new InvalidOperationException("该客户端仍有活动会话。");

            var session = client.Session;
            if (role == Role.Editor)
            {
                session.AddTarget(services.GetRequiredService<ILockScreenProviderRpc>());
                session.AddTarget(services.GetRequiredService<ILockScreenUnlockRpc>());
                session.AddTarget(client.Scope.ServiceProvider.GetRequiredService<IMcpHttpQueueRpc>());
                session.AddTarget(services.GetRequiredService<IWallpaperEngineLibraryRpc>());
                session.AddTarget(services.GetRequiredService<IFutariNoPluginRpc>());
                session.AddTarget(_desktop.ForEditor(process));
            }
            session.AddTarget<IAudioSpectrumRpc>(client.Audio);
            session.AddPluginTargets(services);
            session.StartListening();
            var application = session.GetProxy<IApplicationSessionRpc>();
            if (!await application.ConfirmSessionAsync(startup.SessionId, startup.Proof, token).WaitAsync(token))
                throw new UnauthorizedAccessException("客户端拒绝了会话。");

            if (role == Role.Desktop) _desktop.Attach(process, session);
            if (role == Role.Editor) _connection.SetPrimaryClient(session);
            _clients.Add(key, client);
            logger.LogInformation("{Role} 会话已就绪，进程 {Pid}", role, process.Id);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal async Task RunAsync()
    {
        var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, FutariNoStartup.DirectoryName);
        using var signal = new SemaphoreSlim(0);
        using var watcher = new FileSystemWatcher(directory);
        watcher.Filters.Add("*" + FutariNoStartup.RequestExtension);
        watcher.Filters.Add("*" + FutariNoStartup.DesktopRequestExtension);
        watcher.Created += (_, _) => signal.Release();
        watcher.Renamed += (_, _) => signal.Release();
        watcher.EnableRaisingEvents = true;
        do
        {
            RetireClosed();
            if (watcher.Filters.Any(filter => Directory.EnumerateFiles(directory, filter).Any()))
            {
                var pipes = new AppContainerPipe(services.GetRequiredService<ILogger<AppContainerPipe>>());
                using var timeout = new CancellationTokenSource(FutariNoStartup.Timeout);
                try
                {
                    if (await pipes.AcceptStartupAsync(timeout.Token, includeDesktop: true) is { } incoming)
                    {
                        try
                        {
                            await AttachAsync(pipes, incoming.Startup, incoming.Stream, timeout.Token);
                        }
                        catch
                        {
                            incoming.Stream.Dispose();
                            throw;
                        }
                        continue;
                    }
                }
                catch (Exception error)
                {
                    logger.LogWarning("拒绝客户端连接，{Reason}", error.GetType().Name);
                }
            }

            if (_clients.Count == 0 && !_desktop.IsRunning) return;
            using var wait = new CancellationTokenSource();
            var wake = signal.WaitAsync(TimeSpan.FromSeconds(2), wait.Token);
            await Task.WhenAny(_clients.Values.Select(c => c.Session.Completion).Append(wake));
            await wait.CancelAsync();
        } while (true);
    }

    private void RetireClosed()
    {
        foreach (var (key, client) in _clients.ToArray())
        {
            if (!client.Session.Completion.IsCompleted && !client.Process.HasExited) continue;
            _clients.Remove(key);
            if (key.Role == Role.Desktop) _desktop.Detach(client.Session);
            if (key.Role == Role.Editor) _connection.SetPrimaryClient(null);
            logger.LogInformation("{Role} 会话已结束，进程 {Pid}", key.Role, client.Process.Id);
            client.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (var client in _clients.Values) client.Dispose();
    }
}
