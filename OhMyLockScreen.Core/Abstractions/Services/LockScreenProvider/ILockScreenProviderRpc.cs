using OhMyLockScreen.Core.Models.LockScreenProvider;
using PolyType;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface ILockScreenProviderRpc
{
    Task<LockScreenProviderResponse> QueryLockScreenProviderAsync(
        string requestId,
        CancellationToken cancellationToken);

    Task<LockScreenProviderResponse> SetLockScreenProviderEnabledAsync(
        string requestId,
        bool enabled,
        CancellationToken cancellationToken);

    Task<LockScreenProviderResponse> RestartExplorerAsync(
        string requestId,
        CancellationToken cancellationToken);
}
