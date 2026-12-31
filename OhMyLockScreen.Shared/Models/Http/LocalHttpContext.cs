namespace OhMyLockScreen.Shared.Models.Http;

/// <summary>上下文、流和服务作用域仅在当前路由处理期间有效。</summary>
public sealed class LocalHttpContext(
    LocalHttpRequest request,
    ILocalHttpResponse response,
    IServiceProvider requestServices,
    CancellationToken requestAborted,
    Action abort)
{
    public LocalHttpRequest Request { get; } = request;

    public ILocalHttpResponse Response { get; } = response;

    public IServiceProvider RequestServices { get; } = requestServices;

    public CancellationToken RequestAborted { get; } = requestAborted;

    public void Abort() => abort();
}

public interface ILocalHttpResponse
{
    int StatusCode { get; set; }

    LocalHttpHeaders Headers { get; }

    Stream Body { get; }

    bool HasStarted { get; }

    ValueTask WriteBytesAsync(
        int statusCode,
        string? contentType,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default);
}
