using OhMyLockScreen.Core.Models.Http;
using OhMyLockScreen.Core.Services.Rpc;
using PolyType;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Abstractions.Services.Http;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IHttpQueueRpc
{
    Task<OpenHttpQueueResult> OpenHttpQueueAsync(OpenHttpQueueRequest request, CancellationToken cancellationToken);

    [RpcConnectedOnly]
    Task CloseHttpQueueAsync(string requestId, CancellationToken cancellationToken);
}
