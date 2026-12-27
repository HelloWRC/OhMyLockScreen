using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.FutariNo.Helpers.Security;
using OhMyLockScreen.FutariNo.Services.Plugins;
using Windows.ApplicationModel;

namespace OhMyLockScreen.FutariNo.Hosting;

internal sealed class DesktopCoordinator(ILogger<DesktopCoordinator> logger) : IDisposable
{
    private readonly ILogger _logger = logger;
    private readonly Lock _sync = new();
    private readonly SemaphoreSlim _commands = new(1, 1);
    private TaskCompletionSource<RpcSession> _ready = NewSignal();
    private Process? _desktop;
    private string? _expected;

    private static TaskCompletionSource<RpcSession> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static Process? FindExisting(Process editor)
    {
        var expected = PackageProcess.Verify(editor);
        foreach (var candidate in Process.GetProcessesByName("OhMyLockScreen.Desktop"))
        {
            using (candidate)
            {
                if (candidate.SessionId != editor.SessionId || candidate.HasExited) continue;
                if (!string.Equals(candidate.MainModule?.FileName, Path.Combine(AppContext.BaseDirectory,
                        "OhMyLockScreen.Desktop.exe"), StringComparison.OrdinalIgnoreCase)) continue;
                var capabilities = PackageProcess.Verify(candidate);
                if (capabilities == PackageProcess.ScreenSaverCapabilities(Package.Current.Id.FamilyName)) continue;
                if (capabilities != expected)
                    throw new UnauthorizedAccessException("现有桌面进程的权限与编辑器不符。");
                return Process.GetProcessById(candidate.Id);
            }
        }
        return null;
    }

    internal void Adopt(Process desktop)
    {
        _expected = PackageProcess.Verify(desktop);
        _desktop = Process.GetProcessById(desktop.Id);
    }

    internal bool IsRunning
    {
        get
        {
            lock (_sync) return _desktop is { HasExited: false };
        }
    }

    internal void Attach(Process desktop, RpcSession session)
    {
        lock (_sync)
        {
            if (_desktop is not { HasExited: false } || _desktop.Id != desktop.Id)
                throw new UnauthorizedAccessException("桌面进程不匹配。");
            var actual = PackageProcess.Verify(desktop);
            if (_expected != null && _expected != actual)
                throw new UnauthorizedAccessException("桌面进程权限不匹配。");

            if (_ready.Task.IsCompleted) _ready = NewSignal();
            _ready.SetResult(session);
        }
    }

    internal void Detach(RpcSession session)
    {
        lock (_sync)
        {
            if (_ready.Task.IsCompletedSuccessfully && _ready.Task.Result == session)
                _ready = NewSignal();
        }
    }

    private Task<RpcSession> GetDesktop(Process editor)
    {
        lock (_sync)
        {
            if (_desktop == null || _desktop.HasExited)
            {
                _desktop?.Dispose();
                _desktop = null;
                _ready = NewSignal();
                _expected = PackageProcess.Verify(editor);
                var pid = PackageProcess.Start(editor, Package.Current.Id.FamilyName, _expected);
                _desktop = Process.GetProcessById(checked((int)pid));
                _logger.LogInformation("已启动桌面进程 {ProcessId}", pid);
            }
            return _ready.Task;
        }
    }

    internal IDesktopHostRpc ForEditor(Process editor) => new Commands(this, editor);

    private sealed class Commands(DesktopCoordinator owner, Process editor) : IDesktopHostRpc
    {
        public Task<string?> InstallScreenSaverAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!new PluginAuthorizationDialog().IsDesktopUnlocked)
                return Task.FromResult<string?>("请解锁后再设置屏幕保护程序。");
            return Task.FromResult(ScreenSaver.Install());
        }

        public async Task<string?> OpenDesktopAsync(Guid sceneId, CancellationToken cancellationToken)
        {
            if (sceneId == Guid.Empty) throw new ArgumentException("场景标识为空。");
            if (!new PluginAuthorizationDialog().IsDesktopUnlocked) return "请解锁后再打开桌面窗口。";
            await owner._commands.WaitAsync(cancellationToken);
            try
            {
                var session = await owner.GetDesktop(editor).WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
                return await session.GetProxy<IDesktopClientRpc>().ShowPreviewAsync(sceneId, cancellationToken);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                owner._logger.LogError(error, "无法打开桌面预览");
                return "请检查桌面进程的启动和权限状态后重试。";
            }
            finally
            {
                owner._commands.Release();
            }
        }

        public async Task<Guid?> PrepareDesktopRestartAsync(CancellationToken cancellationToken)
        {
            if (!new PluginAuthorizationDialog().IsDesktopUnlocked)
                throw new InvalidOperationException("请解锁后再重启应用。");
            await owner._commands.WaitAsync(cancellationToken);
            try
            {
                if (!owner.IsRunning) return null;
                Task<RpcSession> ready;
                int processId;
                lock (owner._sync)
                {
                    ready = owner._ready.Task;
                    processId = owner._desktop!.Id;
                }
                using var process = Process.GetProcessById(processId);
                var session = await ready.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                var desktop = session.GetProxy<IDesktopClientRpc>();
                var scene = await desktop.GetPreviewSceneAsync(cancellationToken);
                try
                {
                    await desktop.ClosePreviewHostAsync(cancellationToken);
                }
                catch (Exception) when (session.Completion.IsCompleted || process.HasExited)
                {
                    // 最后一个窗口关闭时，进程可能在 RPC 应答写回前退出。
                }
                await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(8), cancellationToken);
                return scene;
            }
            finally
            {
                owner._commands.Release();
            }
        }
    }

    public void Dispose()
    {
        _desktop?.Dispose();
        _commands.Dispose();
    }
}
