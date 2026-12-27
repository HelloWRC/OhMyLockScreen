using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using OhMyLockScreen.Core.Models.Rpc;

namespace OhMyLockScreen.FutariNo.Helpers.Security;

internal static unsafe partial class PackageProcess
{
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public uint Size;
        public nint Reserved, Desktop, Title;
        public uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public ushort ShowWindow, ReservedSize;
        public nint ReservedBytes, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityCapabilities
    {
        public byte* AppContainerSid;
        public nint Capabilities;
        public uint Count, Reserved;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int UpdateProcThreadAttribute(nint list, int flags, nuint key, void* value, nuint size, nint old, nint returned);
    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(nint list);
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CreateProcessW(string application, nint command, nint processSecurity, nint threadSecurity,
        int inherit, uint flags, nint environment, string directory, ref StartupInfoEx startup, out ProcessInfo info);

    internal static uint Start(Process source, string family, string expectedCapabilities) =>
        WithCapabilities(source, family, (ptr, count) =>
        {
            var package = AppContainerIdentity.DeriveAppContainerSid(family);
            // Windows 会自动添加本包对应的能力 SID，重复提交会使 CreateProcessW 返回 ERROR_INVALID_PARAMETER。
            var implicitSid = "S-1-15-3-" + package["S-1-15-2-".Length..];
            var sourceEntries = (SidAndAttributes*)ptr;
            var selected = stackalloc SidAndAttributes[checked((int)count)];
            uint length = 0;
            for (uint i = 0; i < count; i++)
            {
                var id = new SecurityIdentifier(sourceEntries[i].Sid).Value;
                if (id != implicitSid) selected[length++] = sourceEntries[i];
            }
            using var process = StartRestricted(family, (nint)selected, length, expectedCapabilities, out var pid);
            return pid;
        });

    internal static SafeProcessHandle StartScreenSaver(string family, nint previewParent)
    {
        var sids = ScreenSaverSids.Value;
        var bytes = new byte[sids.Sum(sid => sid.BinaryLength)];
        fixed (byte* buffer = bytes)
        {
            var entries = stackalloc SidAndAttributes[sids.Length];
            var offset = 0;
            for (var i = 0; i < sids.Length; i++)
            {
                sids[i].GetBinaryForm(bytes, offset);
                entries[i] = new() { Sid = (nint)(buffer + offset), Attributes = 4 };
                offset += sids[i].BinaryLength;
            }
            return StartRestricted(family, (nint)entries, (uint)sids.Length, $"--screensaver {previewParent}", out _);
        }
    }

    internal static void StartServiceHost()
    {
        // 服务可能比屏保存活更久，后续编辑器预览和对话框必须留在用户桌面。
        var directory = AppContext.BaseDirectory;
        var executable = Path.Combine(directory, "OhMyLockScreen.FutariNo.exe");
        fixed (char* desktop = @"WinSta0\Default")
        fixed (char* command = $"\"{executable}\" {FutariNoStartup.Argument}\0".ToCharArray())
        {
            var startup = new StartupInfoEx { Size = (uint)(sizeof(StartupInfoEx) - IntPtr.Size), Desktop = (nint)desktop };
            Check(CreateProcessW(executable, (nint)command, 0, 0, 0, 0, 0, directory, ref startup, out var child));
            CloseHandle(child.Thread);
            CloseHandle(child.Process);
        }
    }

    private static SafeProcessHandle StartRestricted(string family, nint allowed, uint count, string arguments, out uint pid)
    {
        const nuint SecurityAttribute = 0x20009;
        const uint ExtendedStartupInfoPresent = 0x80000;
        var sid = new SecurityIdentifier(AppContainerIdentity.DeriveAppContainerSid(family));
        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        nuint size = 0;
        InitializeProcThreadAttributeList(0, 1, 0, ref size);
        if (size == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var list = Marshal.AllocHGlobal((nint)size);
        try
        {
            Check(InitializeProcThreadAttributeList(list, 1, 0, ref size));
            try
            {
                fixed (byte* rawSid = bytes)
                {
                    var capabilities = new SecurityCapabilities { AppContainerSid = rawSid, Capabilities = allowed, Count = count };
                    Check(UpdateProcThreadAttribute(list, 0, SecurityAttribute, &capabilities, (nuint)sizeof(SecurityCapabilities), 0, 0));
                    var startup = new StartupInfoEx { Size = (uint)sizeof(StartupInfoEx), Attributes = list };
                    var directory = AppContext.BaseDirectory;
                    var executable = Path.Combine(directory, "OhMyLockScreen.Desktop.exe");
                    fixed (char* command = $"\"{executable}\" {arguments}\0".ToCharArray())
                    {
                        Check(CreateProcessW(executable, (nint)command, 0, 0, 0, ExtendedStartupInfoPresent,
                            0, directory, ref startup, out var child));
                        CloseHandle(child.Thread);
                        pid = child.ProcessId;
                        return new SafeProcessHandle(child.Process, ownsHandle: true);
                    }
                }
            }
            finally { DeleteProcThreadAttributeList(list); }
        }
        finally { Marshal.FreeHGlobal(list); }
    }

}
