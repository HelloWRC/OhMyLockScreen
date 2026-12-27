using PolyType;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Abstractions.Services.Rpc;

/// <summary>只有编辑器能请求显示预览或协调完整重启。</summary>
[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IDesktopHostRpc
{
    Task<string?> InstallScreenSaverAsync(CancellationToken cancellationToken);
    Task<string?> OpenDesktopAsync(Guid sceneId, CancellationToken cancellationToken);
    Task<Guid?> PrepareDesktopRestartAsync(CancellationToken cancellationToken);
}

/// <summary>FutariNo 向已验证的桌面会话发出的请求。</summary>
[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IDesktopClientRpc
{
    Task<string?> ShowPreviewAsync(Guid sceneId, CancellationToken cancellationToken);
    Task<Guid?> GetPreviewSceneAsync(CancellationToken cancellationToken);
    Task ClosePreviewHostAsync(CancellationToken cancellationToken);
}
