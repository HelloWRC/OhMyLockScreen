using System.Runtime.InteropServices;
using UnhandledExceptionEventArgs = Windows.UI.Xaml.UnhandledExceptionEventArgs;
using WinRT;

namespace OhMyLockScreen.Services.Diagnostics;

internal static unsafe class NativeStackCapture
{
    private const string DispatchLibrary = "OhMyLockScreen.NativeStack.dll";
    private const int Capacity = 64;
    private static readonly Guid EventArgsId = new("7230269C-054E-4CF3-86C5-BE90EB6863D5");
    private static readonly Guid RestrictedId = new("82BA7092-4C88-427D-A7BC-16DD93FEB67E");

    internal static bool TryStartDispatch()
    {
        try
        {
            return StartDispatch() == 0;
        }
        catch (Exception)
        {
            // A missing native helper must not prevent startup or WinRT origin capture.
            return false;
        }
    }

    internal static SentryNativeStack? Capture(Exception exception, UnhandledExceptionEventArgs? args)
    {
        try
        {
            if (!string.IsNullOrEmpty(exception.StackTrace))
                return null;

            Span<nint> frames = stackalloc nint[Capacity];
            if (exception.Data[SentryNativeStack.RestrictedReferenceKey] is IObjectReference reference)
            {
                try
                {
                    int count = ReadOrigin(reference, exception.HResult, frames);
                    if (count > 0 && SentryNativeStack.FromAddresses("winrt_origin", frames[..count]) is { } origin)
                        return origin;
                }
                catch (Exception)
                {
                    // CsWinRT's retained reference and the desktop inspection API are optional.
                }
            }

            if (args == null)
                return null;

            using var identity = ((IWinRTObject)args).NativeObject.As(EventArgsId);
            fixed (nint* buffer = frames)
            {
                int count = TakeDispatch(identity.ThisPtr, buffer, Capacity);
                return count > 0 ? SentryNativeStack.FromAddresses("xaml_dispatch", frames[..count]) : null;
            }
        }
        catch (Exception)
        {
            // Preserve the original unhandled exception even if enrichment fails.
            return null;
        }
    }

    private static int ReadOrigin(IObjectReference reference, int expected, Span<nint> frames)
    {
        using var restricted = reference.As(RestrictedId);
        nint error = restricted.ThisPtr;
        // IRestrictedErrorInfo::GetErrorDetails follows the three IUnknown slots.
        var getDetails = (delegate* unmanaged[Stdcall]<nint, nint*, int*, nint*, nint*, int>)(*(nint**)error)[3];
        nint description = 0, detail = 0, sid = 0;
        int actual = 0;
        int hr = getDetails(error, &description, &actual, &detail, &sid);
        Marshal.FreeBSTR(description);
        Marshal.FreeBSTR(detail);
        Marshal.FreeBSTR(sid);
        if (hr != 0 || actual != expected)
            return 0;

        ushort machine = (ushort)(Environment.Is64BitProcess ? 0x8664 : 0x014c);
        uint count;
        nint address;
        hr = RoInspectCapturedStackBackTrace(error, machine, &ReadMemory, 0, &count, &address);
        if (hr != 0 || count == 0 || address == 0)
            return 0;

        int size = (int)Math.Min(count, (uint)frames.Length);
        fixed (nint* buffer = frames)
            return Copy(address, (uint)(size * sizeof(nint)), buffer) ? size : 0;
    }

    [UnmanagedCallersOnly]
    private static int ReadMemory(nint context, nint address, uint length, void* buffer) =>
        Copy(address, length, buffer) ? 0 : unchecked((int)0x80004003);

    private static bool Copy(nint address, uint length, void* buffer)
    {
        // Validate each read against the current process instead of dereferencing an opaque pointer.
        nuint bytes;
        return length <= 65536 && ReadProcessMemory(-1, address, buffer, length, &bytes) != 0 && bytes == length;
    }

    [DllImport(DispatchLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int StartDispatch();

    [DllImport(DispatchLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int TakeDispatch(nint args, nint* frames, uint capacity);

    [DllImport("kernel32.dll")]
    private static extern int ReadProcessMemory(nint process, nint address, void* buffer, nuint length, nuint* read);

    [DllImport("combase.dll")]
    private static extern int RoInspectCapturedStackBackTrace(nint error, ushort machine,
        delegate* unmanaged<nint, nint, uint, void*, int> read, nint context, uint* count, nint* frames);
}
