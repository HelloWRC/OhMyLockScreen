using System.Text;
using OhMyLockScreen.Shared.Models.Http;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Networking.HttpServer;

namespace OhMyLockScreen.Services.Http;

internal sealed class HttpQueueResponse : ILocalHttpResponse
{
    private static readonly string[] KnownHeaderNames =
    [
        .. HttpQueueRequestReader.CommonHeaderNames, "Accept-Ranges", "Age", "ETag", "Location",
        "Proxy-Authenticate", "Retry-After", "Server", "Set-Cookie", "Vary", "WWW-Authenticate"
    ];

    private const uint MoreData = 2;
    private const uint Disconnect = 1;
    private readonly HANDLE _queue;
    private readonly ulong _requestId;
    private bool _closeDelimited;
    private bool _finished;

    public HttpQueueResponse(HANDLE queue, ulong requestId)
    {
        _queue = queue;
        _requestId = requestId;
        Body = new ResponseStream(this);
    }

    public int StatusCode { get; set; } = 200;

    public string? ReasonPhrase { get; set; }

    public LocalHttpHeaders Headers { get; } = new();

    public Stream Body { get; }

    public bool HasStarted { get; private set; }

    public void Start()
    {
        if (HasStarted)
        {
            return;
        }

        // For a streaming HTTP/1.1 response, EOF delimits the body and each SSE flush is visible immediately.
        _closeDelimited = Headers.ContentLength is null && StatusCode is not (204 or 304);
        if (_closeDelimited)
        {
            Headers.Set("Connection", "close");
        }

        SendHeaders();
        HasStarted = true;
    }

    public ValueTask WriteBytesAsync(
        int statusCode,
        string? contentType,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StatusCode = statusCode;
        if (!string.IsNullOrEmpty(contentType))
        {
            Headers.ContentType = contentType;
        }

        Headers.ContentLength = payload.Length;
        Start();
        if (!payload.IsEmpty)
        {
            SendBody(payload.Span, MoreData);
        }

        return ValueTask.CompletedTask;
    }

    public void Complete()
    {
        if (_finished)
        {
            return;
        }

        Start();
        SendBody([], _closeDelimited ? Disconnect : 0);
        _finished = true;
    }

    private static string GetReasonPhrase(int statusCode) => statusCode switch
    {
        200 => "OK",
        202 => "Accepted",
        204 => "No Content",
        304 => "Not Modified",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        406 => "Not Acceptable",
        413 => "Content Too Large",
        415 => "Unsupported Media Type",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => string.Empty
    };

    private unsafe void SendHeaders()
    {
        var reason = ReasonPhrase ?? GetReasonPhrase(StatusCode);
        var headerBytes = new List<byte>();
        void Append(string text) => headerBytes.AddRange(Encoding.Latin1.GetBytes(text));
        Append(reason);
        var reasonLength = checked((ushort)headerBytes.Count);
        var encoded = new List<(int Index, int NameOffset, ushort NameLength, int ValueOffset, ushort ValueLength)>();
        foreach (var (name, values) in Headers)
        {
            if (name.Any(ch => !char.IsAsciiLetterOrDigit(ch) && !"!#$%&'*+-.^_`|~".Contains(ch)))
            {
                throw new InvalidOperationException("HTTP 响应头名称无效。");
            }

            var known = Array.FindIndex(KnownHeaderNames, key => key.Equals(name, StringComparison.OrdinalIgnoreCase));
            foreach (var value in values)
            {
                if (value.Any(ch => ch is > '\u00ff' or '\u007f' || ch < ' ' && ch != '\t'))
                {
                    throw new InvalidOperationException("HTTP 响应头值无效。");
                }

                var nameOffset = headerBytes.Count;
                Append(name);
                var valueOffset = headerBytes.Count;
                Append(value);
                encoded.Add((known, nameOffset, checked((ushort)(valueOffset - nameOffset)), valueOffset,
                    checked((ushort)(headerBytes.Count - valueOffset))));
                known = -1;
            }
        }

        // Keep header pointers valid even for an empty final value.
        headerBytes.Add(0);
        var response = new HTTP_RESPONSE_V2();
        response.Base.Version.MajorVersion = 1;
        response.Base.Version.MinorVersion = 1;
        response.Base.StatusCode = checked((ushort)StatusCode);
        fixed (byte* data = headerBytes.ToArray())
        fixed (HTTP_UNKNOWN_HEADER* unknown = new HTTP_UNKNOWN_HEADER[encoded.Count])
        {
            response.Base.pReason = (PCSTR)data;
            response.Base.ReasonLength = reasonLength;
            response.Base.Headers.pUnknownHeaders = unknown;
            var known = response.Base.Headers.KnownHeaders.AsSpan();
            foreach (var entry in encoded)
            {
                var value = (PCSTR)(data + entry.ValueOffset);
                if (entry.Index >= 0)
                {
                    known[entry.Index] = new HTTP_KNOWN_HEADER { pRawValue = value, RawValueLength = entry.ValueLength };
                }
                else
                {
                    unknown[response.Base.Headers.UnknownHeaderCount++] = new HTTP_UNKNOWN_HEADER
                    {
                        pName = (PCSTR)(data + entry.NameOffset),
                        NameLength = entry.NameLength,
                        pRawValue = value,
                        RawValueLength = entry.ValueLength
                    };
                }
            }

            HttpQueueServer.Check(PInvoke.HttpSendHttpResponse(_queue, _requestId, MoreData, &response,
                null, null, null, 0, null, null));
        }
    }

    private unsafe void SendBody(ReadOnlySpan<byte> data, uint flags)
    {
        var chunk = new HTTP_DATA_CHUNK();
        fixed (byte* buffer = data)
        {
            chunk.FromMemory.pBuffer = buffer;
            chunk.FromMemory.BufferLength = (uint)data.Length;
            HttpQueueServer.Check(PInvoke.HttpSendResponseEntityBody(_queue, _requestId, flags,
                data.IsEmpty ? (ushort)0 : (ushort)1, data.IsEmpty ? null : &chunk, null, null, 0, null, null));
        }
    }

    private sealed class ResponseStream(HttpQueueResponse owner) : Stream
    {
        public override void Flush() => owner.Start();

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            owner.Start();
            return Task.CompletedTask;
        }

        public override void Write(byte[] buffer, int offset, int count) =>
            Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            owner.Start();
            if (!buffer.IsEmpty)
            {
                owner.SendBody(buffer, MoreData);
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            owner.Start();
            if (!buffer.IsEmpty)
            {
                owner.SendBody(buffer.Span, MoreData);
            }

            return ValueTask.CompletedTask;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
