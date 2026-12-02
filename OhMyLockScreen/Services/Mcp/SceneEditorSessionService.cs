using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.ViewModels;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Services.Mcp;

internal sealed class SceneEditorSessionService(IPrimaryDisplayService? primaryDisplay = null)
    : ISceneEditorSessionService
{
    public const int MinScreenshotDimension = 64;
    public const int MaxScreenshotDimension = 5120;
    public const int MaxScreenshotOutputEdge = 1920;

    private readonly object _sync = new();
    private readonly List<DesktopWindowEntry> _windows = [];
    private readonly List<ISceneEditorSessionHandle> _editors = [];

    /// <summary>仅供无窗口单元测试直跑脚本逻辑；桌面生产环境保持 false。</summary>
    internal bool AllowDirectExecutionWithoutDispatcher { get; set; }

    public SceneEditorViewModel? ActiveEditorViewModel
    {
        get
        {
            lock (_sync)
            {
                return _editors.Count > 0 ? _editors[^1].ViewModel : null;
            }
        }
    }

    public SceneSettings? CurrentScene => ActiveEditorViewModel?.Scene;

    public INode? CurrentSelectedNode => ActiveEditorViewModel?.SelectedModel as INode;

    public bool HasDesktopDispatcher => GetDispatchTarget() is not null;

    public IDisposable RegisterDesktopWindow(Window window, Frame rootFrame)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(rootFrame);
        var entry = new DesktopWindowEntry(window, rootFrame, window.Dispatcher);
        lock (_sync)
        {
            _windows.RemoveAll(existing => ReferenceEquals(existing.Window, window));
            _windows.Add(entry);
        }

        return new Registration(() =>
        {
            lock (_sync)
            {
                _windows.Remove(entry);
            }
        });
    }

    public IDisposable RegisterEditor(ISceneEditorSessionHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        lock (_sync)
        {
            _editors.RemoveAll(existing => ReferenceEquals(existing, handle));
            _editors.Add(handle);
        }

        return new Registration(() =>
        {
            lock (_sync)
            {
                _editors.Remove(handle);
            }
        });
    }

    public SceneCanvasResolutionInfo GetCurrentLogicalResolution()
    {
        ISceneEditorSessionHandle? editor;
        lock (_sync)
        {
            editor = _editors.Count > 0 ? _editors[^1] : null;
        }

        if (editor != null)
        {
            return editor.GetCurrentLogicalResolution();
        }

        var (width, height) = QueryPrimaryResolution();
        return new SceneCanvasResolutionInfo(width, height, "screen");
    }

    public Task<T> RunOnDesktopUiAsync<T>(Func<T> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return RunOnDesktopUiAsync(() => Task.FromResult(action()), cancellationToken);
    }

    public async Task<T> RunOnDesktopUiAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        cancellationToken.ThrowIfCancellationRequested();

        var dispatcher = GetDispatchTarget();
        if (dispatcher == null)
        {
            if (AllowDirectExecutionWithoutDispatcher)
            {
                return await action().ConfigureAwait(false);
            }

            throw new InvalidOperationException("当前没有可用的桌面窗口，请先打开桌面主窗口后再调用。");
        }

        if (dispatcher.HasThreadAccess)
        {
            return await action().ConfigureAwait(false);
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));

        await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            _ = ExecuteAsync();
        });

        return await completion.Task.ConfigureAwait(false);

        async Task ExecuteAsync()
        {
            if (cancellationToken.IsCancellationRequested)
            {
                completion.TrySetCanceled(cancellationToken);
                return;
            }

            try
            {
                var result = await action().ConfigureAwait(false);
                completion.TrySetResult(result);
            }
            catch (OperationCanceledException canceled)
            {
                completion.TrySetCanceled(canceled.CancellationToken);
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        }
    }

    public OpenSceneResult OpenSceneOnUiThread(Guid sceneId, ISceneService scenes)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        _ = scenes.GetSceneDirectory(sceneId);

        ISceneEditorSessionHandle? editor;
        DesktopWindowEntry? windowEntry;
        lock (_sync)
        {
            editor = _editors.Count > 0 ? _editors[^1] : null;
            windowEntry = _windows.Count > 0 ? _windows[^1] : null;
        }

        if (editor != null)
        {
            editor.ViewModel.Open(sceneId);
            return new OpenSceneResult(true, false, sceneId, editor.ViewModel.Scene);
        }

        if (windowEntry == null)
        {
            throw new InvalidOperationException("当前没有可用的桌面编辑器窗口。");
        }

        if (!windowEntry.Frame.Navigate(typeof(SceneEditorPage), sceneId))
        {
            throw new InvalidOperationException($"无法导航到场景编辑器以打开场景 {sceneId:D}。");
        }

        lock (_sync)
        {
            editor = _editors.Count > 0 ? _editors[^1] : null;
        }

        var opened = editor?.ViewModel.Scene?.SceneId == sceneId;
        return new OpenSceneResult(opened, !opened, sceneId, opened ? editor?.ViewModel.Scene : null);
    }

    public async Task<SceneScreenshotData> CaptureScreenshotAsync(
        Guid? sceneId,
        int? logicalWidth,
        int? logicalHeight,
        CancellationToken cancellationToken = default)
    {
        if (logicalWidth.HasValue != logicalHeight.HasValue)
        {
            throw new ArgumentException("自定义逻辑分辨率必须同时指定 width 和 height。");
        }

        if (logicalWidth.HasValue && logicalHeight.HasValue)
        {
            ValidateLogicalDimensions(logicalWidth.Value, logicalHeight.Value);
        }

        return await RunOnDesktopUiAsync(async () =>
        {
            ISceneEditorSessionHandle? editor;
            lock (_sync)
            {
                editor = _editors.Count > 0 ? _editors[^1] : null;
            }

            if (editor == null)
            {
                throw new InvalidOperationException(
                    "当前未打开场景编辑器（缺少渲染宿主）。请先在桌面打开场景编辑器或通过 run_script 调用 omls.sceneService.open(sceneId)。");
            }

            return await editor.CaptureScreenshotAsync(sceneId, logicalWidth, logicalHeight, cancellationToken)
                .ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    internal static void ValidateLogicalDimensions(int width, int height)
    {
        if (width < MinScreenshotDimension || width > MaxScreenshotDimension)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                width,
                $"截图逻辑宽度必须在 {MinScreenshotDimension} 到 {MaxScreenshotDimension} 之间。");
        }

        if (height < MinScreenshotDimension || height > MaxScreenshotDimension)
        {
            throw new ArgumentOutOfRangeException(
                nameof(height),
                height,
                $"截图逻辑高度必须在 {MinScreenshotDimension} 到 {MaxScreenshotDimension} 之间。");
        }
    }

    internal static (int OutputWidth, int OutputHeight) ComputeScreenshotOutputDimensions(int logicalWidth, int logicalHeight)
    {
        ValidateLogicalDimensions(logicalWidth, logicalHeight);
        var maxEdge = Math.Max(logicalWidth, logicalHeight);
        if (maxEdge <= MaxScreenshotOutputEdge)
        {
            return (logicalWidth, logicalHeight);
        }

        var scale = (double)MaxScreenshotOutputEdge / maxEdge;
        var outputWidth = Math.Max(1, (int)Math.Round(logicalWidth * scale, MidpointRounding.AwayFromZero));
        var outputHeight = Math.Max(1, (int)Math.Round(logicalHeight * scale, MidpointRounding.AwayFromZero));
        return (outputWidth, outputHeight);
    }

    internal (int Width, int Height) QueryPrimaryResolution()
    {
        try
        {
            if (primaryDisplay != null)
            {
                var (width, height) = primaryDisplay.GetPrimaryLogicalResolution();
                if (width > 0 && height > 0)
                {
                    return (
                        Math.Clamp(width, MinScreenshotDimension, MaxScreenshotDimension),
                        Math.Clamp(height, MinScreenshotDimension, MaxScreenshotDimension));
                }
            }
        }
        catch
        {
        }

        return (EditorCanvasViewport.DefaultPrimaryWidth, EditorCanvasViewport.DefaultPrimaryHeight);
    }

    private CoreDispatcher? GetDispatchTarget()
    {
        lock (_sync)
        {
            if (_editors.Count > 0)
            {
                return _editors[^1].Dispatcher;
            }

            return _windows.Count > 0 ? _windows[^1].Dispatcher : null;
        }
    }

    private sealed record DesktopWindowEntry(Window Window, Frame Frame, CoreDispatcher Dispatcher);

    private sealed class Registration(Action onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;

        public void Dispose()
        {
            Interlocked.Exchange(ref _onDispose, null)?.Invoke();
        }
    }
}
