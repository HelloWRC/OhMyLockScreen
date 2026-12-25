using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using Windows.System;

namespace OhMyLockScreen.Desktop;

internal sealed class DesktopWindows : IDesktopClientRpc, IDisposable
{
    private const string Preview = "preview";
    private readonly DispatcherQueue _queue;
    private readonly Dictionary<string, SceneWindow> _windows = [];
    private readonly SemaphoreSlim _commands = new(1, 1);
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _startup = new(TimeSpan.FromSeconds(30));

    internal DesktopWindows(DispatcherQueue queue)
    {
        _queue = queue;
        _startup.Token.Register(() => _queue.TryEnqueue(() =>
        {
            if (_windows.Count == 0) _finished.TrySetResult();
        }));
    }

    internal Task Completion => _finished.Task;

    public Task<string?> ShowPreviewAsync(Guid sceneId, CancellationToken cancellationToken) =>
        ShowAsync(Preview, sceneId, cancellationToken);

    internal Task<string?> ShowAsync(string windowId, Guid sceneId, CancellationToken token) =>
        DispatchAsync<string?>(async () =>
        {
            var existing = _windows.TryGetValue(windowId, out var window);
            try
            {
                if (window == null)
                {
                    window = new SceneWindow();
                    _windows.Add(windowId, window);
                    window.Closed += () =>
                    {
                        _windows.Remove(windowId);
                        if (_windows.Count == 0) _finished.TrySetResult();
                    };
                }
                await window.ShowAsync(sceneId, token);
                return null;
            }
            catch (Exception error)
            {
                IAppHost.TryGetService<ILogger<DesktopWindows>>()?.LogError(error, "桌面场景加载失败");
                if (!existing && _windows.ContainsKey(windowId)) window?.Dispose();
                return "场景加载失败，请检查场景文件和背景资源。";
            }
        }, token);

    public Task<Guid?> GetPreviewSceneAsync(CancellationToken cancellationToken) =>
        DispatchAsync(() => Task.FromResult(_windows.GetValueOrDefault(Preview)?.SceneId), cancellationToken);

    public Task ClosePreviewHostAsync(CancellationToken cancellationToken) =>
        DispatchAsync(() =>
        {
            foreach (var window in _windows.Values.ToArray()) window.Dispose();
            _finished.TrySetResult();
            return Task.FromResult(true);
        }, cancellationToken);

    private async Task<T> DispatchAsync<T>(Func<Task<T>> operation, CancellationToken token)
    {
        await _commands.WaitAsync(token);
        try
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_queue.TryEnqueue(async () =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (Completion.IsCompleted) throw new ObjectDisposedException(nameof(DesktopWindows));
                    done.TrySetResult(await operation());
                }
                catch (Exception error)
                {
                    done.TrySetException(error);
                }
            })) throw new InvalidOperationException("桌面窗口正在关闭。");
            // 调用取消后仍须等 UI 清完候选场景，不能让下一次切换同时写入同一个槽位。
            return await done.Task;
        }
        finally
        {
            _commands.Release();
        }
    }

    public void Dispose()
    {
        _startup.Dispose();
        foreach (var window in _windows.Values.ToArray()) window.Dispose();
    }
}
