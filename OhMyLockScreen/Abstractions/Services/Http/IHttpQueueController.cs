namespace OhMyLockScreen.Abstractions.Services.Http;

public interface IHttpQueueController
{
    Task<IHttpQueueLease> OpenAsync(string urlPrefix, CancellationToken cancellationToken);
}
