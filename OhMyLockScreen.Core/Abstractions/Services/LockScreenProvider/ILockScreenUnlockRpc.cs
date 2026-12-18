using OhMyLockScreen.Core.Models.LockScreenProvider;
using PolyType;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface ILockScreenUnlockRpc
{
    Task<LockScreenProviderResponse> RequestUnlockAsync(
        string requestId,
        long startTimestamp,
        CancellationToken cancellationToken);
}
