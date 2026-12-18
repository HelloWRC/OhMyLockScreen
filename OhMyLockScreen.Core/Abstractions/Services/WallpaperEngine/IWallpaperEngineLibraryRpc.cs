using OhMyLockScreen.Core.Models.WallpaperEngine;
using PolyType;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Abstractions.Services.WallpaperEngine;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IWallpaperEngineLibraryRpc
{
    Task<WallpaperEngineLibraryResponse> ReadWallpaperEngineLibraryAsync(
        WallpaperEngineLibraryRequest request, CancellationToken cancellationToken);
}
