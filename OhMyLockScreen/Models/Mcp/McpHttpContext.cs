using OhMyLockScreen.Services.Mcp;

namespace OhMyLockScreen.Models.Mcp;

internal sealed class McpHttpContext(
    McpQueueRequest request,
    McpQueueResponse response,
    CancellationToken requestAborted = default,
    Action? abort = null)
{
    public McpQueueRequest Request { get; } = request;

    public McpQueueResponse Response { get; } = response;

    public CancellationToken RequestAborted { get; } = requestAborted;

    public void Abort() => abort?.Invoke();
}

internal sealed class McpHttpRequestException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
