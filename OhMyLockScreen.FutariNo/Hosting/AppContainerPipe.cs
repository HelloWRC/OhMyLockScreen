using OhMyLockScreen.FutariNo.Helpers.Security;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using OhMyLockScreen.Core.Models.Rpc;
using Windows.ApplicationModel;
using Windows.Storage;

namespace OhMyLockScreen.FutariNo.Hosting;

internal sealed partial class AppContainerPipe(ILogger<AppContainerPipe> logger)
{
    private readonly string _packageSid = AppContainerIdentity.DeriveAppContainerSid(Package.Current.Id.FamilyName);
    private int _serverProcessId;

    internal async Task<(FutariNoStartup Startup, NamedPipeClientStream Stream)?> AcceptStartupAsync(
        CancellationToken token, bool includeDesktop = false)
    {
        var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, FutariNoStartup.DirectoryName);
        var files = new DirectoryInfo(directory).EnumerateFiles()
            .Where(file => file.Extension == FutariNoStartup.RequestExtension ||
                           includeDesktop && file.Extension == FutariNoStartup.DesktopRequestExtension)
            .OrderByDescending(file => file.LastWriteTimeUtc);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out var id))
            {
                continue;
            }

            try
            {
                var modified = file.LastWriteTimeUtc;
                if (modified > DateTime.UtcNow || DateTime.UtcNow - modified > FutariNoStartup.Timeout)
                {
                    file.Delete();
                    continue;
                }

                var pipeName = FutariNoStartup.PipeName(id);
                if (FindName(pipeName) is null)
                {
                    continue;
                }

                // 并发启动的进程中只有一个能领取仍有管道监听的请求。
                await using var claim = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                    FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                if (claim.Length > 1024)
                {
                    continue;
                }

                var startup = await JsonSerializer.DeserializeAsync<FutariNoStartup>(claim, cancellationToken: token);
                if (startup is not { ProcessId: > 0, Proof.Length: 64 } || startup.SessionId != id)
                {
                    continue;
                }

                _serverProcessId = startup.ProcessId;
                return (startup, await ConnectAsync(pipeName, PipeDirection.InOut, token));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                logger.LogDebug(error, "无法领取或连接应用会话，继续检查其他启动请求");
            }
        }

        return null;
    }

    internal async Task<NamedPipeClientStream> ConnectAsync(string pipeName, PipeDirection direction, CancellationToken token)
    {
        var path = FindName(pipeName) ?? throw new IOException("应用管道不属于当前包或已关闭。");
        var pipe = new NamedPipeClientStream(".", path, direction,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(token);
            if (_serverProcessId <= 0 || GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) == 0 ||
                pid != _serverProcessId)
            {
                throw new UnauthorizedAccessException("管道服务进程与应用会话不匹配。");
            }

            return pipe;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    private string? FindName(string pipeName)
    {
        using var process = Process.GetCurrentProcess();
        const string root = @"\\.\pipe\";
        var session = process.SessionId;
        return Directory.EnumerateFiles(root)
            .Select(path => path[root.Length..])
            .FirstOrDefault(path => AppContainerIdentity.IsPackagePipe(path, session, _packageSid, pipeName));
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
}
