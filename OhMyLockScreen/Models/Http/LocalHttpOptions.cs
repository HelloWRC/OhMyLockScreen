using OhMyLockScreen.Core.Models.Http;

namespace OhMyLockScreen.Models.Http;

public sealed class LocalHttpOptions
{
    public static string DefaultBaseUrl => $"http://{HttpQueueProtocol.DefaultHost}:{HttpQueueProtocol.DefaultPort}";

    public string Host => HttpQueueProtocol.DefaultHost;

    public int Port { get; init; } = HttpQueueProtocol.DefaultPort;

    public string BaseUrl => $"http://{Host}:{Port}";

    public string UrlPrefix => HttpQueueProtocol.BuildUrlPrefix(Port);
}
