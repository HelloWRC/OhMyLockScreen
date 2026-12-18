using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace OhMyLockScreen.FutariNo.Helpers.Security;

internal static partial class AppContainerIdentity
{
    internal static bool IsPackagePipe(string path, int session, string packageSid, string name) =>
        !string.IsNullOrEmpty(name) && !name.Contains('\\') &&
        string.Equals(path, $@"Sessions\{session}\AppContainerNamedObjects\{packageSid}\{name}",
            StringComparison.OrdinalIgnoreCase);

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

    [LibraryImport("advapi32.dll")]
    private static partial nint FreeSid(nint sid);

    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DeriveAppContainerSidFromAppContainerName(
        string appContainerName,
        out nint sid);
}
