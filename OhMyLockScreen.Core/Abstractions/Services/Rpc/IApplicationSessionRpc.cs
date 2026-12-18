using PolyType;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Abstractions.Services.Rpc;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IApplicationSessionRpc
{
    Task<bool> ConfirmSessionAsync(Guid sessionId, string proof, CancellationToken cancellationToken);
}
