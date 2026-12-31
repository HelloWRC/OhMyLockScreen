using System.Net;
using System.Net.Sockets;
using System.Text;
using OhMyLockScreen.Shared.Models.Http;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Networking.HttpServer;
using Windows.Win32.Networking.WinSock;

namespace OhMyLockScreen.Services.Http;

internal sealed class LocalHttpRequestException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

internal static class HttpQueueRequestReader
{
    // HTTP_HEADER_ID indexes the fixed header table in http.h.
    internal static readonly string[] CommonHeaderNames =
    [
        "Cache-Control", "Connection", "Date", "Keep-Alive", "Pragma", "Trailer", "Transfer-Encoding",
        "Upgrade", "Via", "Warning", "Allow", "Content-Length", "Content-Type", "Content-Encoding",
        "Content-Language", "Content-Location", "Content-MD5", "Content-Range", "Expires", "Last-Modified"
    ];

    private static readonly string[] RequestHeaderNames =
    [
        .. CommonHeaderNames, "Accept", "Accept-Charset", "Accept-Encoding", "Accept-Language", "Authorization",
        "Cookie", "Expect", "From", "Host", "If-Match", "If-Modified-Since", "If-None-Match", "If-Range",
        "If-Unmodified-Since", "Max-Forwards", "Proxy-Authorization", "Referer", "Range", "TE",
        "Translate", "User-Agent"
    ];

    internal static unsafe LocalHttpRequest? Receive(HANDLE queue, ref byte[] buffer)
    {
        ulong requestId = 0;
        while (true)
        {
            uint required;
            fixed (byte* data = buffer)
            {
                var request = (HTTP_REQUEST_V2*)data;
                var error = PInvoke.HttpReceiveHttpRequest(queue, requestId, 0, request, (uint)buffer.Length, &required, null);
                if (error == 0)
                {
                    return FromNative(queue, ref request->Base);
                }

                if (requestId != 0 && error is 87 or 1229)
                {
                    return null;
                }

                if (error != 234)
                {
                    HttpQueueServer.Check(error);
                }

                requestId = request->Base.RequestId;
            }

            if (required > 128 * 1024)
            {
                HttpQueueServer.CancelRequest(queue, requestId);
                return null;
            }

            buffer = new byte[required];
        }
    }

    private static unsafe LocalHttpRequest FromNative(HANDLE queue, ref HTTP_REQUEST_V1 native)
    {
        var headers = new LocalHttpHeaders();
        var known = native.Headers.KnownHeaders.AsReadOnlySpan();
        for (var index = 0; index < known.Length; index++)
        {
            if (known[index].pRawValue.Value != null)
            {
                headers.Add(RequestHeaderNames[index], ReadString(known[index].pRawValue, known[index].RawValueLength));
            }
        }

        for (var index = 0; index < native.Headers.UnknownHeaderCount; index++)
        {
            ref var header = ref native.Headers.pUnknownHeaders[index];
            headers.Add(ReadString(header.pName, header.NameLength), ReadString(header.pRawValue, header.RawValueLength));
        }

        var hasBody = (native.Flags & 1) != 0;
        var local = GetEndpoint(native.Address.pLocalAddress);
        var remote = GetEndpoint(native.Address.pRemoteAddress);

        return new LocalHttpRequest
        {
            Id = native.RequestId,
            ConnectionId = native.ConnectionId,
            Method = native.Verb == HTTP_VERB.HttpVerbUnknown
                ? ReadString(native.pUnknownVerb, native.UnknownVerbLength)
                : native.Verb.ToString()["HttpVerb".Length..].ToUpperInvariant(),
            Protocol = $"HTTP/{native.Version.MajorVersion}.{native.Version.MinorVersion}",
            RawTarget = ReadString(native.pRawUrl, native.RawUrlLength),
            Path = new string(native.CookedUrl.pAbsPath.Value, 0, native.CookedUrl.AbsPathLength / sizeof(char)),
            QueryString = new string(native.CookedUrl.pQueryString.Value, 0, native.CookedUrl.QueryStringLength / sizeof(char)),
            Headers = headers,
            Body = hasBody ? new RequestBody(queue, native.RequestId, headers.ContentLength) : Stream.Null,
            HasBody = hasBody,
            LocalIpAddress = local.Address,
            LocalPort = local.Port,
            RemoteIpAddress = remote.Address,
            RemotePort = remote.Port
        };
    }

    private static unsafe string ReadString(PCSTR pointer, ushort length) =>
        Encoding.Latin1.GetString(new ReadOnlySpan<byte>(pointer.Value, length));

    private static unsafe IPEndPoint GetEndpoint(SOCKADDR* pointer)
    {
        var family = (AddressFamily)pointer->sa_family;
        var prototype = new IPEndPoint(family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        var address = prototype.Serialize();
        new ReadOnlySpan<byte>(pointer, address.Size).CopyTo(address.Buffer.Span);
        return (IPEndPoint)prototype.Create(address);
    }

    private sealed class RequestBody(HANDLE queue, ulong requestId, long? contentLength) : Stream
    {
        // Preserve the HTTP.sys default limit for both fixed-length and chunked input.
        private const int MaxBytes = 30_000_000;
        private long _received;

        public override unsafe int Read(Span<byte> destination)
        {
            if (destination.IsEmpty) return 0;
            if (contentLength > MaxBytes) throw BodyTooLarge();
            fixed (byte* data = destination)
            {
                uint count;
                var error = PInvoke.HttpReceiveRequestEntityBody(queue, requestId, 0, data, (uint)destination.Length, &count, null);
                if (error == 38) return 0; // ERROR_HANDLE_EOF
                HttpQueueServer.Check(error);
                _received += count;
                if (_received > MaxBytes) throw BodyTooLarge();
                return checked((int)count);
            }
        }

        private static LocalHttpRequestException BodyTooLarge() =>
            new(413, "HTTP 请求正文超过大小限制。");

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
