namespace OhMyLockScreen.Abstractions.Services.Mcp;

public interface IMcpHttpQueueController
{
    Task<IMcpHttpQueueLease> OpenAsync(string urlPrefix, CancellationToken cancellationToken);
}
