using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace OhMyLockScreen.NativeHost;

internal sealed partial class HttpSysQueueController : IDisposable
{
    private const uint HttpInitializeServer = 0x00000001;
    private const uint HttpCreateRequestQueueFlagController = 0x00000002;
    private const int HttpServerBindingProperty = 7;
    private const uint SddlRevision1 = 1;
    private const int ErrorAlreadyExists = 183;

    private nint _queueHandle;
    private ulong _serverSessionId;
    private ulong _urlGroupId;
    private bool _httpInitialized;
    private bool _disposed;

    private HttpSysQueueController(
        nint queueHandle,
        ulong serverSessionId,
        ulong urlGroupId,
        bool httpInitialized)
    {
        _queueHandle = queueHandle;
        _serverSessionId = serverSessionId;
        _urlGroupId = urlGroupId;
        _httpInitialized = httpInitialized;
    }

    internal static string BuildQueueSddl(string userSid, string? packageAppContainerSid)
    {
        if (!IsValidSidText(userSid))
        {
            throw new ArgumentException("无效的用户 SID。", nameof(userSid));
        }

        if (packageAppContainerSid is not null && !IsValidSidText(packageAppContainerSid))
        {
            throw new ArgumentException("无效的应用容器 SID。", nameof(packageAppContainerSid));
        }

        return packageAppContainerSid is null
            ? $"D:(A;;GA;;;{userSid})S:(ML;;NW;;;LW)"
            : $"D:(A;;GA;;;{userSid})(A;;GA;;;{packageAppContainerSid})S:(ML;;NW;;;LW)";
    }

    internal static string DeriveAppContainerSid(string packageFamilyName)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("仅支持 Windows 平台。");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(packageFamilyName);
        var hr = DeriveAppContainerSidFromAppContainerName(packageFamilyName, out var sidPointer);
        Marshal.ThrowExceptionForHR(hr);
        if (sidPointer != nint.Zero)
        {
            try
            {
                return new SecurityIdentifier(sidPointer).Value;
            }
            finally
            {
                _ = FreeSid(sidPointer);
            }
        }

        // Packaged Desktop Bridge processes can receive S_OK with a NULL PSID; fall back to Windows' SHA-256 SID derivation.
        return DeriveAppContainerSidFromNameHash(packageFamilyName);
    }

    internal static string DeriveAppContainerSidFromNameHash(string packageFamilyName)
    {
        if (string.IsNullOrWhiteSpace(packageFamilyName) ||
            packageFamilyName.Length > 255 ||
            packageFamilyName.Contains('\0'))
        {
            throw new ArgumentException("无效的包族名称或应用容器名称。", nameof(packageFamilyName));
        }

        var bytes = Encoding.Unicode.GetBytes(packageFamilyName.ToLowerInvariant());
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(bytes, hash);

        var r0 = BinaryPrimitives.ReadUInt32LittleEndian(hash[0..4]);
        var r1 = BinaryPrimitives.ReadUInt32LittleEndian(hash[4..8]);
        var r2 = BinaryPrimitives.ReadUInt32LittleEndian(hash[8..12]);
        var r3 = BinaryPrimitives.ReadUInt32LittleEndian(hash[12..16]);
        var r4 = BinaryPrimitives.ReadUInt32LittleEndian(hash[16..20]);
        var r5 = BinaryPrimitives.ReadUInt32LittleEndian(hash[20..24]);
        var r6 = BinaryPrimitives.ReadUInt32LittleEndian(hash[24..28]);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"S-1-15-2-{r0}-{r1}-{r2}-{r3}-{r4}-{r5}-{r6}");
    }

    internal static bool TryExtractPipeAppContainerSid(string? pipeName, out string sid)
    {
        sid = string.Empty;
        if (string.IsNullOrEmpty(pipeName))
        {
            return false;
        }

        const string sessionsPrefix = @"Sessions\";
        if (!pipeName.StartsWith(sessionsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = pipeName.AsSpan(sessionsPrefix.Length);
        var sessionSlash = rest.IndexOf('\\');
        if (sessionSlash <= 0)
        {
            return false;
        }

        var sessionSpan = rest[..sessionSlash];
        foreach (var ch in sessionSpan)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        rest = rest[(sessionSlash + 1)..];
        const string appContainerSegment = @"AppContainerNamedObjects\";
        if (!rest.StartsWith(appContainerSegment, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        rest = rest[appContainerSegment.Length..];
        var sidSlash = rest.IndexOf('\\');
        if (sidSlash <= 0 || sidSlash + 1 >= rest.Length)
        {
            return false;
        }

        var leaf = rest[(sidSlash + 1)..];
        if (leaf.IndexOf('\\') >= 0)
        {
            return false;
        }

        var candidate = rest[..sidSlash].ToString();
        if (!candidate.StartsWith("S-1-15-2-", StringComparison.Ordinal) || !IsValidSidText(candidate))
        {
            return false;
        }

        sid = candidate;
        return true;
    }

    internal static async Task<HttpSysQueueController> CreateAsync(
        string queueName,
        string urlPrefix,
        string sddl,
        CancellationToken cancellationToken = default,
        int maxAlreadyExistsRetries = 5)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentException.ThrowIfNullOrWhiteSpace(urlPrefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(sddl);

        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return CreateCore(queueName, urlPrefix, sddl);
            }
            catch (Win32Exception exception) when (
                exception.NativeErrorCode == ErrorAlreadyExists &&
                attempt < maxAlreadyExistsRetries)
            {
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static unsafe HttpSysQueueController CreateCore(string queueName, string urlPrefix, string sddl)
    {
        var version = new HttpApiVersion
        {
            Major = 2,
            Minor = 0
        };

        var httpInitialized = false;
        nint queueHandle = 0;
        ulong serverSessionId = 0;
        ulong urlGroupId = 0;
        nint securityDescriptor = 0;

        try
        {
            ThrowIfFailed(HttpInitialize(version, HttpInitializeServer, nint.Zero), "HttpInitialize");
            httpInitialized = true;

            if (ConvertStringSecurityDescriptorToSecurityDescriptorW(
                    sddl,
                    SddlRevision1,
                    out securityDescriptor,
                    out _) == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "ConvertStringSecurityDescriptorToSecurityDescriptorW 失败。");
            }

            var attributes = new SecurityAttributes
            {
                Length = (uint)sizeof(SecurityAttributes),
                SecurityDescriptor = securityDescriptor,
                InheritHandle = 0
            };

            ThrowIfFailed(
                HttpCreateRequestQueue(
                    version,
                    queueName,
                    &attributes,
                    HttpCreateRequestQueueFlagController,
                    out queueHandle),
                "HttpCreateRequestQueue");

            ThrowIfFailed(
                HttpCreateServerSession(version, out serverSessionId, 0),
                "HttpCreateServerSession");

            ThrowIfFailed(
                HttpCreateUrlGroup(serverSessionId, out urlGroupId, 0),
                "HttpCreateUrlGroup");

            var binding = new HttpBindingInfo
            {
                Flags = 1,
                RequestQueueHandle = queueHandle
            };

            ThrowIfFailed(
                HttpSetUrlGroupProperty(
                    urlGroupId,
                    HttpServerBindingProperty,
                    &binding,
                    (uint)sizeof(HttpBindingInfo)),
                "HttpSetUrlGroupProperty");

            ThrowIfFailed(
                HttpAddUrlToUrlGroup(urlGroupId, urlPrefix, 0, 0),
                "HttpAddUrlToUrlGroup");

            return new HttpSysQueueController(queueHandle, serverSessionId, urlGroupId, httpInitialized);
        }
        catch
        {
            CleanupHandles(ref urlGroupId, ref serverSessionId, ref queueHandle, ref httpInitialized);
            throw;
        }
        finally
        {
            if (securityDescriptor != nint.Zero)
            {
                _ = LocalFree(securityDescriptor);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CleanupHandles(ref _urlGroupId, ref _serverSessionId, ref _queueHandle, ref _httpInitialized);
    }

    private static void CleanupHandles(
        ref ulong urlGroupId,
        ref ulong serverSessionId,
        ref nint queueHandle,
        ref bool httpInitialized)
    {
        if (urlGroupId != 0)
        {
            _ = HttpCloseUrlGroup(urlGroupId);
            urlGroupId = 0;
        }

        if (serverSessionId != 0)
        {
            _ = HttpCloseServerSession(serverSessionId);
            serverSessionId = 0;
        }

        if (queueHandle != nint.Zero)
        {
            _ = HttpCloseRequestQueue(queueHandle);
            queueHandle = nint.Zero;
        }

        if (httpInitialized)
        {
            _ = HttpTerminate(HttpInitializeServer, nint.Zero);
            httpInitialized = false;
        }
    }

    private static void ThrowIfFailed(uint errorCode, string operation)
    {
        if (errorCode != 0)
        {
            throw new Win32Exception(unchecked((int)errorCode), $"{operation} 失败（Win32 错误 {errorCode}）。");
        }
    }

    private static bool IsValidSidText(string? sid)
    {
        if (string.IsNullOrEmpty(sid) || !sid.StartsWith("S-1-", StringComparison.Ordinal) || sid.Length < 5)
        {
            return false;
        }

        var previousWasDash = true;
        for (var i = 4; i < sid.Length; i++)
        {
            var ch = sid[i];
            if (ch == '-')
            {
                if (previousWasDash)
                {
                    return false;
                }

                previousWasDash = true;
                continue;
            }

            if (ch is < '0' or > '9')
            {
                return false;
            }

            previousWasDash = false;
        }

        return !previousWasDash;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HttpApiVersion
    {
        public ushort Major;
        public ushort Minor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HttpBindingInfo
    {
        public uint Flags;
        public nint RequestQueueHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public uint Length;
        public nint SecurityDescriptor;
        public int InheritHandle;
    }

    [LibraryImport("httpapi.dll")]
    private static partial uint HttpInitialize(
        HttpApiVersion version,
        uint flags,
        nint reserved);

    [LibraryImport("httpapi.dll")]
    private static partial uint HttpTerminate(
        uint flags,
        nint reserved);

    [LibraryImport("httpapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint HttpCreateRequestQueue(
        HttpApiVersion version,
        string name,
        SecurityAttributes* securityAttributes,
        uint flags,
        out nint requestQueueHandle);

    [LibraryImport("httpapi.dll")]
    private static partial uint HttpCloseRequestQueue(nint requestQueueHandle);

    [LibraryImport("httpapi.dll")]
    private static partial uint HttpCreateServerSession(
        HttpApiVersion version,
        out ulong serverSessionId,
        uint reserved);

    [LibraryImport("httpapi.dll")]
    private static partial uint HttpCloseServerSession(ulong serverSessionId);

    [LibraryImport("httpapi.dll")]
    private static partial uint HttpCreateUrlGroup(
        ulong serverSessionId,
        out ulong urlGroupId,
        uint reserved);

    [LibraryImport("httpapi.dll")]
    private static partial uint HttpCloseUrlGroup(ulong urlGroupId);

    [LibraryImport("httpapi.dll")]
    private static unsafe partial uint HttpSetUrlGroupProperty(
        ulong urlGroupId,
        int property,
        void* propertyInformation,
        uint propertyInformationLength);

    [LibraryImport("httpapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint HttpAddUrlToUrlGroup(
        ulong urlGroupId,
        string fullyQualifiedUrl,
        ulong urlContext,
        uint reserved);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSDRevision,
        out nint securityDescriptor,
        out uint securityDescriptorSize);

    [LibraryImport("advapi32.dll")]
    private static partial nint FreeSid(nint sid);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DeriveAppContainerSidFromAppContainerName(
        string appContainerName,
        out nint sid);
}
