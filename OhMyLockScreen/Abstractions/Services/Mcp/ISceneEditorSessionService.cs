using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.ViewModels;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Abstractions.Services.Mcp;

public readonly record struct SceneCanvasResolutionInfo(int Width, int Height, string Mode);

public sealed record SceneScreenshotData(
    Guid SceneId,
    byte[] PngBytes,
    int LogicalWidth,
    int LogicalHeight,
    int PixelWidth,
    int PixelHeight);

public sealed record OpenSceneResult(
    bool Opened,
    bool Navigating,
    Guid SceneId,
    SceneSettings? Scene);

internal interface ISceneEditorSessionHandle
{
    SceneEditorViewModel ViewModel { get; }

    CoreDispatcher Dispatcher { get; }

    SceneCanvasResolutionInfo GetCurrentLogicalResolution();

    Task<SceneScreenshotData> CaptureScreenshotAsync(
        Guid? sceneId,
        int? logicalWidth,
        int? logicalHeight,
        CancellationToken cancellationToken);
}

internal interface ISceneEditorSessionService
{
    SceneEditorViewModel? ActiveEditorViewModel { get; }

    SceneSettings? CurrentScene { get; }

    INode? CurrentSelectedNode { get; }

    bool HasDesktopDispatcher { get; }

    IDisposable RegisterDesktopWindow(Window window, Frame rootFrame);

    IDisposable RegisterEditor(ISceneEditorSessionHandle handle);

    SceneCanvasResolutionInfo GetCurrentLogicalResolution();

    Task<T> RunOnDesktopUiAsync<T>(Func<T> action, CancellationToken cancellationToken = default);

    Task<T> RunOnDesktopUiAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default);

    OpenSceneResult OpenSceneOnUiThread(Guid sceneId, ISceneService scenes);

    Task<SceneScreenshotData> CaptureScreenshotAsync(
        Guid? sceneId,
        int? logicalWidth,
        int? logicalHeight,
        CancellationToken cancellationToken = default);
}
