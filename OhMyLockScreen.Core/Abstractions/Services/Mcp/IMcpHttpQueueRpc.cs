using OhMyLockScreen.Core.Models.Mcp;
using OhMyLockScreen.Core.Services.Rpc;
using PolyType;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Abstractions.Services.Mcp;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IMcpHttpQueueRpc
{
    Task<McpHttpQueueResponse> OpenMcpHttpQueueAsync(McpHttpQueueRequest request, CancellationToken cancellationToken);

    [RpcConnectedOnly]
    Task CloseMcpHttpQueueAsync(string requestId, CancellationToken cancellationToken);
}
