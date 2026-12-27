using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using Windows.ApplicationModel;

namespace OhMyLockScreen.FutariNo.Helpers.Security;

internal static unsafe partial class PackageProcess
{
    [LibraryImport("kernel32.dll")]
    private static partial int CloseHandle(nint handle);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int GetTokenInformation(nint token, int type, void* buffer, int size, out int needed);

    private static void Check(int result)
    {
        if (result == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public nint Sid;
        public uint Attributes;
    }

    private static T WithCapabilities<T>(Process source, string family, Func<nint, uint, T> use)
    {
        const int TokenIsAppContainer = 29;
        const int TokenCapabilities = 30;
        const int TokenAppContainerSid = 31;
        Check(OpenProcessToken(source.Handle, 8, out var token));
        try
        {
            int isolated;
            Check(GetTokenInformation(token, TokenIsAppContainer, &isolated, sizeof(int), out _));
            byte* identity = stackalloc byte[256];
            Check(GetTokenInformation(token, TokenAppContainerSid, identity, 256, out _));
            var actual = *(nint*)identity;
            if (isolated != 1 || actual == 0 || new SecurityIdentifier(actual).Value != AppContainerIdentity.DeriveAppContainerSid(family))
                throw new InvalidOperationException("应用容器身份不匹配。");
            GetTokenInformation(token, TokenCapabilities, null, 0, out int bytes);
            if (bytes < 4 || bytes > 1024 * 1024) throw new InvalidDataException();
            var buffer = (byte*)NativeMemory.Alloc((nuint)bytes);
            try
            {
                Check(GetTokenInformation(token, TokenCapabilities, buffer, bytes, out var length));
                uint count = *(uint*)buffer;
                if (count > 1024 || count > (length - IntPtr.Size) / sizeof(SidAndAttributes)) throw new InvalidDataException();
                var entries = (SidAndAttributes*)(buffer + IntPtr.Size);
                for (uint i = 0; i < count; i++)
                {
                    if (entries[i].Sid == 0 || (entries[i].Attributes & 0x14) != 4)
                        throw new InvalidDataException("应用能力属性无效。");
                }
                return use((nint)entries, count);
            }
            finally { NativeMemory.Free(buffer); }
        }
        finally { CloseHandle(token); }
    }

    internal static string[] ReadCapabilities(Process source, string family) =>
        WithCapabilities(source, family, (ptr, count) =>
        {
            var items = (SidAndAttributes*)ptr;
            var values = new string[count];
            for (int i = 0; i < count; i++)
                values[i] = $"{new SecurityIdentifier(items[i].Sid).Value} attributes={items[i].Attributes:X}";
            Array.Sort(values, StringComparer.Ordinal);
            return values;
        });

    [LibraryImport("kernel32.dll")]
    private static partial int GetPackageFullName(nint process, ref uint length, char* value);

    internal static string Verify(Process process)
    {
        var package = Package.Current.Id;
        char* name = stackalloc char[256];
        uint length = 256;
        if (GetPackageFullName(process.Handle, ref length, name) != 0 ||
            !string.Equals(new string(name), package.FullName, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("启动进程的包身份不匹配。");
        }

        return Fingerprint(ReadCapabilities(process, package.FamilyName));
    }

    private static string Fingerprint(string[] entries) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", entries))));

    // 屏保冷启动没有 UWP 令牌可复制，只使用清单中场景所需的能力。
    private static readonly Lazy<SecurityIdentifier[]> ScreenSaverSids = new(() =>
        new[] { "internetClient", "picturesLibrary", "globalMediaControl", "bluetooth" }
            .SelectMany(DeriveCapabilities).Distinct().ToArray());

    internal static string ScreenSaverCapabilities(string family)
    {
        var package = AppContainerIdentity.DeriveAppContainerSid(family);
        var entries = ScreenSaverSids.Value.Select(sid => $"{sid.Value} attributes=4")
            .Append($"S-1-15-3-{package["S-1-15-2-".Length..]} attributes=4").ToArray();
        Array.Sort(entries, StringComparer.Ordinal);
        return Fingerprint(entries);
    }

    private static SecurityIdentifier[] DeriveCapabilities(string name)
    {
        Check(DeriveCapabilitySidsFromName(name, out var groups, out var groupCount, out var sids, out var count));
        try
        {
            var result = new SecurityIdentifier[count];
            for (var i = 0; i < count; i++) result[i] = new SecurityIdentifier(sids[i]);
            return result;
        }
        finally
        {
            for (var i = 0; i < count; i++) LocalFree(sids[i]);
            for (var i = 0; i < groupCount; i++) LocalFree(groups[i]);
            LocalFree((nint)sids);
            LocalFree((nint)groups);
        }
    }

    [LibraryImport("kernelbase.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DeriveCapabilitySidsFromName(string name, out nint* groups, out uint groupCount,
        out nint* sids, out uint count);
    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
