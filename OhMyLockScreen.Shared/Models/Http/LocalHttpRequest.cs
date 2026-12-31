using System.Net;

namespace OhMyLockScreen.Shared.Models.Http;

public sealed class LocalHttpRequest
{
    public ulong Id { get; init; }

    public ulong ConnectionId { get; init; }

    public string Method { get; init; } = string.Empty;

    public string Protocol { get; init; } = "HTTP/1.1";

    public string RawTarget { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public string QueryString { get; init; } = string.Empty;

    public LocalHttpHeaders Headers { get; init; } = new();

    public Stream Body { get; init; } = Stream.Null;

    public bool HasBody { get; init; }

    public IPAddress? LocalIpAddress { get; init; }

    public int LocalPort { get; init; }

    public IPAddress? RemoteIpAddress { get; init; }

    public int RemotePort { get; init; }
}
