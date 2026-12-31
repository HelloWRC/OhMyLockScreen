using System.Globalization;
using System.Net;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Models.Http;
using OhMyLockScreen.Shared.Models.Http;
using OhMyLockScreen.Core.Models.Http;

namespace OhMyLockScreen.Services.Http;

internal sealed class HttpLoopbackGuard(
    LocalHttpOptions options,
    ILogger<HttpLoopbackGuard> logger)
{
    internal bool TryValidate(LocalHttpContext context)
    {
        var request = context.Request;
        var remoteIp = request.RemoteIpAddress;
        var localIp = request.LocalIpAddress;
        var rawHost = request.Headers.GetFirstOrDefault("Host");

        if (!IsLoopbackAddress(remoteIp) || !IsLoopbackAddress(localIp))
        {
            logger.LogWarning(
                "已拦截非回环 HTTP 请求：RemoteIp={RemoteIp}, LocalIp={LocalIp}, Host={Host}",
                remoteIp,
                localIp,
                rawHost);
            Reject(context);
            return false;
        }

        if (!request.Headers.TryGetSingleValue("Host", out var singleHost) || !IsAllowedHost(singleHost, options))
        {
            logger.LogWarning(
                "已拦截非法 Host 的 HTTP 请求：Host={Host}, RemoteIp={RemoteIp}",
                rawHost,
                remoteIp);
            Reject(context);
            return false;
        }

        var originHeaders = request.Headers.GetValues("Origin");
        if (!IsAllowedOrigin(originHeaders))
        {
            logger.LogWarning(
                "已拦截非法 Origin 的 HTTP 请求：Origin={Origin}, RemoteIp={RemoteIp}",
                string.Join(", ", originHeaders),
                remoteIp);
            Reject(context);
            return false;
        }

        return true;
    }

    private static void Reject(LocalHttpContext context)
    {
        context.Response.StatusCode = 403;
        context.Response.Headers.ContentLength = 0;
    }

    internal static bool IsLoopbackAddress(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        var normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return IPAddress.IsLoopback(normalized);
    }

    internal static bool IsAllowedHost(string? rawHost, LocalHttpOptions options)
    {
        if (string.IsNullOrWhiteSpace(rawHost))
        {
            return false;
        }

        foreach (var ch in rawHost)
        {
            if (char.IsWhiteSpace(ch))
            {
                return false;
            }
        }

        string host;
        int? port = null;
        if (rawHost.StartsWith('['))
        {
            var closeBracket = rawHost.IndexOf(']');
            if (closeBracket <= 1)
            {
                return false;
            }

            host = rawHost[..(closeBracket + 1)];
            if (closeBracket + 1 < rawHost.Length)
            {
                if (rawHost[closeBracket + 1] != ':')
                {
                    return false;
                }

                if (!TryParsePort(rawHost[(closeBracket + 2)..], out var parsedPort))
                {
                    return false;
                }

                port = parsedPort;
            }
        }
        else
        {
            var colonIndex = rawHost.IndexOf(':');
            if (colonIndex < 0)
            {
                host = rawHost;
            }
            else
            {
                if (colonIndex == 0 || rawHost.IndexOf(':', colonIndex + 1) >= 0)
                {
                    return false;
                }

                host = rawHost[..colonIndex];
                if (!TryParsePort(rawHost[(colonIndex + 1)..], out var parsedPort))
                {
                    return false;
                }

                port = parsedPort;
            }
        }

        if (!string.Equals(host, options.Host, StringComparison.OrdinalIgnoreCase) && host != HttpQueueProtocol.IPv4Host)
        {
            return false;
        }

        return port == options.Port || (options.Port == 80 && port is null);
    }

    internal static bool IsAllowedOrigin(IReadOnlyList<string> originHeaders)
    {
        if (originHeaders.Count == 0)
        {
            return true;
        }

        foreach (var rawOrigin in originHeaders)
        {
            if (string.IsNullOrWhiteSpace(rawOrigin))
            {
                return false;
            }

            if (!Uri.TryCreate(rawOrigin.Trim(), UriKind.Absolute, out var originUri))
            {
                return false;
            }

            var isHttpScheme = string.Equals(originUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
            if (!isHttpScheme)
            {
                return false;
            }

            var originHost = originUri.DnsSafeHost;
            var isLocalhost = string.Equals(originHost, HttpQueueProtocol.DefaultHost, StringComparison.OrdinalIgnoreCase);
            var isLoopbackIp = IPAddress.TryParse(originHost, out var ip) && IsLoopbackAddress(ip);
            if (!isLocalhost && !isLoopbackIp)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParsePort(string text, out int port)
    {
        port = 0;
        if (string.IsNullOrEmpty(text) || text[0] == '0')
        {
            return false;
        }

        if (!ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed == 0)
        {
            return false;
        }

        port = parsed;
        return true;
    }
}
