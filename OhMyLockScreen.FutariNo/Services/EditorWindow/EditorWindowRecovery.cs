using Microsoft.Extensions.Logging;
using OhMyLockScreen.FutariNo.Helpers.Interop;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using OhMyLockScreen.Core.Models.EditorWindow;
using OhMyLockScreen.FutariNo.Services.LockScreenProvider;
using Windows.ApplicationModel;
using Windows.Storage;

namespace OhMyLockScreen.FutariNo.Services.EditorWindow;

internal static partial class EditorWindowRecovery
{
    private static readonly TimeSpan RequestLifetime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProcessExitTimeout = TimeSpan.FromSeconds(3);

    internal static async Task<int> RunAsync(ILogger logger)
    {
        try
        {
            var package = Package.Current;
            using var dialogInstance = new Mutex(false, $@"Local\{package.Id.FamilyName}.EditorWindowRecovery", out var created);
            if (!created)
            {
                return 0;
            }

            var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, EditorWindowRecoveryProtocol.DirectoryName);
            if (!Directory.Exists(directory))
            {
                return 0;
            }

            var requests = new DirectoryInfo(directory)
                .EnumerateFiles("*" + EditorWindowRecoveryProtocol.RequestExtension)
                .OrderByDescending(request => request.LastWriteTimeUtc);
            foreach (var request in requests)
            {
                var requestedAt = request.LastWriteTimeUtc;
                request.Delete();
                if (DateTime.UtcNow - requestedAt > RequestLifetime || GetRequestProcessId(request.Name) is not { } processId)
                {
                    continue;
                }

                logger.LogInformation("开始恢复编辑器窗口，原进程 ID {ProcessId}", processId);
                var result = await RecoverAsync(directory, processId, requestedAt, package.Id.FamilyName + "!App", logger);
                logger.LogInformation("编辑器窗口恢复流程结束，退出代码 {ExitCode}", result);
                return result;
            }

            return 0;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "恢复编辑器窗口失败");
            await ShowErrorAsync(exception.Message);
            return 1;
        }
    }

    private static int? GetRequestProcessId(string request)
    {
        var name = Path.GetFileNameWithoutExtension(request.AsSpan());
        var separator = name.IndexOf('-');
        if (separator < 1 || !int.TryParse(name[..separator], out var id) || id <= 0 ||
            !Guid.TryParseExact(name[(separator + 1)..], "N", out _))
        {
            return null;
        }

        return id;
    }

    private static void TerminateRequestProcess(int processId, DateTime requestedAt)
    {
        Process app;
        try
        {
            app = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return;
        }

        using (app)
        {
            try
            {
                // Hold the process handle across identity checks and termination.
                _ = app.SafeHandle;
                using var helper = Process.GetCurrentProcess();
                if (app.HasExited || app.SessionId != helper.SessionId ||
                    app.StartTime.ToUniversalTime() > requestedAt ||
                    !string.Equals(app.MainModule?.FileName, Path.Combine(AppContext.BaseDirectory, "OhMyLockScreen.Uwp.exe"), StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                app.Kill();
                if (!app.WaitForExit(ProcessExitTimeout))
                {
                    throw new TimeoutException("等待残留应用进程结束超时。");
                }
            }
            catch (Exception exception) when ((exception is InvalidOperationException or Win32Exception) && app.HasExited)
            {
            }
        }
    }

    private static Task<int> RecoverAsync(string directory, int processId, DateTime requestedAt, string appUserModelId, ILogger logger) =>
        ShellExperienceDispatcherRecovery.ExecuteRecoveryWorkflowAsync(
            tryRecoverActivation: () =>
            {
                var result = ShellExperienceDispatcherRecovery.TryRecover(appUserModelId);
                if (!result.Succeeded)
                {
                    logger.LogWarning("自动修复 Shell 激活路由失败，HRESULT 0x{HResult:X8}，{Message}",
                        result.HResult, result.Message);
                }

                return result.Succeeded;
            },
            terminateRequestProcess: () => TerminateRequestProcess(processId, requestedAt),
            relaunchAsync: () => RelaunchAsync(directory, appUserModelId, logger),
            confirmRestartAsync: ConfirmRestartAsync,
            restartExplorer: LockScreenProcessRefresher.RestartExplorer);

    private static async Task RelaunchAsync(string directory, string appUserModelId, ILogger logger)
    {
        var request = Path.Combine(directory, EditorWindowRecoveryProtocol.LaunchRequestName);
        var ready = Path.Combine(directory, EditorWindowRecoveryProtocol.LaunchReadyName);
        File.Delete(ready);
        File.WriteAllText(request, string.Empty);
        uint launchedProcessId = 0;
        try
        {
            try
            {
                launchedProcessId = ApplicationActivation.Launch(appUserModelId);
                if (await WaitForEditorAsync(ready, TimeSpan.FromSeconds(4)))
                {
                    return;
                }
            }
            catch (Exception exception) when (exception is COMException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "直接激活编辑器失败，将通过 Shell 重试");
            }

            if (!File.Exists(ready))
            {
                ApplicationActivation.LaunchFromShell(appUserModelId);
            }

            if (!await WaitForEditorAsync(ready, TimeSpan.FromSeconds(8)))
            {
                if (launchedProcessId != 0 && launchedProcessId <= int.MaxValue)
                {
                    try
                    {
                        TerminateRequestProcess((int)launchedProcessId, DateTime.UtcNow);
                    }
                    catch (Exception exception)
                    {
                        logger.LogWarning(exception, "无法结束未就绪的编辑器进程");
                    }
                }

                throw new TimeoutException("已请求重新打开应用，但场景编辑器窗口未就绪。");
            }
        }
        finally
        {
            File.Delete(request);
            File.Delete(ready);
        }
    }

    private static async Task<bool> WaitForEditorAsync(string ready, TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        while (!File.Exists(ready) && elapsed.Elapsed < timeout)
        {
            await Task.Delay(100);
        }

        return File.Exists(ready);
    }
}
