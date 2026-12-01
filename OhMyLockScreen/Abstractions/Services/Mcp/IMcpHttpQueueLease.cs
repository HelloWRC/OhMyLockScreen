namespace OhMyLockScreen.Abstractions.Services.Mcp;

public interface IMcpHttpQueueLease : IAsyncDisposable
{
    string QueueName { get; }

    string UrlPrefix { get; }
}
