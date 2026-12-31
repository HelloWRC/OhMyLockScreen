namespace OhMyLockScreen.Abstractions.Services.Http;

public interface IHttpQueueLease : IAsyncDisposable
{
    string QueueName { get; }

    string UrlPrefix { get; }
}
