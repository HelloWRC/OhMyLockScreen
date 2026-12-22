using System;
using System.Runtime.InteropServices;

namespace NativeStackProbe;

public static unsafe class StackInspector
{
    public const int MaxFrames = 64;
    private const ushort MachineAmd64 = 0x8664;

    public sealed record Trace(int Result, nint[] Frames);

    public static Trace FromThread(nint process, nint thread)
    {
        // THREAD_BASIC_INFORMATION starts with ExitStatus, then the aligned TEB address.
        nint* info = stackalloc nint[6];
        int status = NtQueryInformationThread(thread, 0, info, 6 * sizeof(nint), null);
        if (status != 0)
            return new(status, []);

        nint error;
        int hr = RoInspectThreadErrorInfo(info[1], MachineAmd64, &Read, process, &error);
        return hr == 0 ? FromObject(process, error) : new(hr, []);
    }

    public static Trace FromObject(nint process, nint error)
    {
        if (error == 0)
            return new(1, []);

        uint count;
        nint address;
        int hr = RoInspectCapturedStackBackTrace(error, MachineAmd64, &Read, process, &count, &address);
        if (hr != 0 || count == 0)
            return new(hr, []);

        var frames = new nint[Math.Min(count, MaxFrames)];
        fixed (nint* buffer = frames)
        {
            hr = Copy(process, address, (uint)(frames.Length * sizeof(nint)), buffer);
            return new(hr, hr == 0 ? frames : []);
        }
    }

    [UnmanagedCallersOnly]
    private static int Read(nint process, nint address, uint length, void* buffer) =>
        Copy(process, address, length, buffer);

    private static int Copy(nint process, nint address, uint length, void* buffer)
    {
        // Fail closed on an unreadable or partial range, including in the current process.
        nuint bytes;
        return length <= 65536 && ReadProcessMemory(process, address, buffer, length, &bytes) != 0 && bytes == length
            ? 0 : unchecked((int)0x80004003);
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationThread(nint thread, int kind, void* info, int size, int* written);

    [DllImport("kernel32.dll")]
    private static extern int ReadProcessMemory(nint process, nint address, void* buffer, nuint length, nuint* read);

    [DllImport("combase.dll")]
    private static extern int RoInspectThreadErrorInfo(nint teb, ushort machine,
        delegate* unmanaged<nint, nint, uint, void*, int> read, nint context, nint* error);

    [DllImport("combase.dll")]
    private static extern int RoInspectCapturedStackBackTrace(nint error, ushort machine,
        delegate* unmanaged<nint, nint, uint, void*, int> read, nint context, uint* count, nint* frames);
}
