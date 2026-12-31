using OhMyLockScreen.Models.Http;

namespace OhMyLockScreen.Abstractions.Services.Http;

public interface ILocalHttpServer
{
    LocalHttpServerState State { get; }

    string BaseUrl { get; }

    string? LastError { get; }

    event EventHandler? StateChanged;
}
