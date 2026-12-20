using System.Runtime.InteropServices;
using WinRT;
using static NativeStackProbe.StackInspector;

namespace NativeStackProbe;

internal static unsafe class ErrorProbe
{
    private const nint CurrentProcess = -1;
    private const nint CurrentThread = -2;
    private static readonly Guid RestrictedId = new("82BA7092-4C88-427D-A7BC-16DD93FEB67E");
    private static readonly Guid ErrorId = new("1CF2B120-547D-101B-8E65-08002B2BD119");
    private static readonly Guid LanguageId = new("04A2DBF3-DF83-116C-0946-0812ABF6E07D");
    private static readonly Guid StackId = new("CBE53FB5-F967-4258-8D34-42F5E25833DE");

    internal static void Inspect(Exception exception, List<string> report, bool firstChance)
    {
        Trace thread = FromThread(CurrentProcess, CurrentThread);
        nint saved = 0;
        int get = GetErrorInfo(0, &saved);
        try
        {
            if (firstChance)
            {
                nint* observed = stackalloc nint[MaxFrames];
                int code;
                uint size = TakeObservation(&code, observed, MaxFrames);
                if (code == exception.HResult && size > 0)
                    Describe("first chance (candidate)", new(0, new ReadOnlySpan<nint>(observed, (int)size).ToArray()), report);
                else
                    report.Add($"first chance: no match (last=0x{code:X8})");
            }
            Describe("TEB (unverified)", thread, report);
            if (exception.Data["__RestrictedErrorObjectReference"] is IObjectReference reference)
            {
                InspectObject("CsWinRT", reference.ThisPtr, exception.HResult, report);
                GC.KeepAlive(reference);
            }
            else
            {
                report.Add("CsWinRT: no retained reference");
            }

            if (saved != 0)
            {
                InspectObject("thread", saved, exception.HResult, report);
                CompareMatchingInfo(saved, exception.HResult, report);
            }

            nint* frames = stackalloc nint[MaxFrames];
            int count = RtlCaptureStackBackTrace(0, MaxFrames, frames, null);
            Describe("current (not origin)", new(0, new ReadOnlySpan<nint>(frames, count).ToArray()), report);
        }
        finally
        {
            // Preserve even a non-WinRT IErrorInfo that GetRestrictedErrorInfo would discard.
            if (get >= 0 && SetErrorInfo(0, saved) < 0)
                report.Add("ERROR: failed to restore IErrorInfo");
            if (saved != 0)
                Marshal.Release(saved);
        }
    }

    private static void CompareMatchingInfo(nint saved, int expected, List<string> report)
    {
        if (SetErrorInfo(0, saved) < 0)
            return;

        nint matched = 0;
        int hr = RoGetMatchingRestrictedErrorInfo(expected, &matched);
        bool same = false;
        if (matched != 0)
        {
            if (Marshal.QueryInterface(matched, in ErrorId, out nint error) >= 0)
            {
                same = error == saved;
                Marshal.Release(error);
            }
            Marshal.Release(matched);
        }
        report.Add($"RoGetMatchingRestrictedErrorInfo: 0x{hr:X8} returned={matched != 0} sameIErrorInfo={same}");
    }

    private static void InspectObject(string source, nint pointer, int expected, List<string> report)
    {
        if (Marshal.QueryInterface(pointer, in RestrictedId, out nint restricted) < 0)
        {
            report.Add($"{source}: no IRestrictedErrorInfo");
            return;
        }

        try
        {
            var getDetails = (delegate* unmanaged[Stdcall]<nint, nint*, int*, nint*, nint*, int>)(*(nint**)restricted)[3];
            nint description = 0, detail = 0, sid = 0;
            int actual = 0;
            int hr = getDetails(restricted, &description, &actual, &detail, &sid);
            Marshal.FreeBSTR(description);
            Marshal.FreeBSTR(detail);
            Marshal.FreeBSTR(sid);
            if (hr != 0 || actual != expected)
            {
                report.Add($"{source}: rejected 0x{actual:X8}, GetErrorDetails=0x{hr:X8}");
                return;
            }

            Describe($"{source}/IRestrictedErrorInfo", FromObject(CurrentProcess, restricted), report);
            if (Marshal.QueryInterface(restricted, in ErrorId, out nint error) >= 0)
            {
                try
                {
                    Describe($"{source}/IErrorInfo", FromObject(CurrentProcess, error), report);
                }
                finally
                {
                    Marshal.Release(error);
                }
            }

            InspectLanguageException(source, restricted, report);
        }
        finally
        {
            Marshal.Release(restricted);
        }
    }

    private static void InspectLanguageException(string source, nint restricted, List<string> report)
    {
        int hr = Marshal.QueryInterface(restricted, in LanguageId, out nint provider);
        if (hr < 0)
        {
            report.Add($"{source}/ILanguageExceptionErrorInfo: 0x{hr:X8}");
            return;
        }

        nint language = 0, stack = 0;
        try
        {
            var getLanguage = (delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)provider)[3];
            hr = getLanguage(provider, &language);
            if (hr < 0 || language == 0)
            {
                report.Add($"{source}/GetLanguageException: 0x{hr:X8} empty");
                return;
            }

            hr = Marshal.QueryInterface(language, in StackId, out stack);
            if (hr < 0)
            {
                report.Add($"{source}/ILanguageExceptionStackBackTrace: 0x{hr:X8}");
                return;
            }

            var getStack = (delegate* unmanaged[Stdcall]<nint, uint, nint*, uint*, int>)(*(nint**)stack)[3];
            nint* frames = stackalloc nint[MaxFrames];
            uint count = 0;
            hr = getStack(stack, MaxFrames, frames, &count);
            Describe($"{source}/language", new(hr, hr == 0 && count <= MaxFrames
                ? new ReadOnlySpan<nint>(frames, (int)count).ToArray() : []), report);
        }
        finally
        {
            if (stack != 0)
                Marshal.Release(stack);
            if (language != 0)
                Marshal.Release(language);
            Marshal.Release(provider);
        }
    }

    private static void Describe(string method, Trace trace, List<string> report)
    {
        report.Add($"{method}: 0x{trace.Result:X8} frames={trace.Frames.Length}");
        foreach (nint pc in trace.Frames)
            report.Add($"  {FormatFrame(pc)}");
    }

    private static string FormatFrame(nint pc)
    {
        const int FromAddress = 4;
        nint module;
        if (GetModuleHandleExW(FromAddress, pc, &module) == 0)
            return "<unmapped or JIT>";

        try
        {
            char* path = stackalloc char[1024];
            uint length = GetModuleFileNameW(module, path, 1024);
            if (length == 0 || length >= 1024)
                return "<unknown module>";
            return $"{Path.GetFileName(new string(path, 0, (int)length))}+0x{pc - module:X}";
        }
        finally
        {
            FreeLibrary(module);
        }
    }

    [DllImport("oleaut32.dll")]
    private static extern int GetErrorInfo(uint reserved, nint* error);

    [DllImport("combase.dll")]
    private static extern int RoGetMatchingRestrictedErrorInfo(int hr, nint* error);

    [DllImport("FirstChance.dll")]
    private static extern uint TakeObservation(int* error, nint* frames, uint capacity);

    [DllImport("oleaut32.dll")]
    private static extern int SetErrorInfo(uint reserved, nint error);

    [DllImport("kernel32.dll")]
    private static extern ushort RtlCaptureStackBackTrace(uint skip, uint count, nint* frames, uint* hash);

    [DllImport("kernel32.dll")]
    private static extern int GetModuleHandleExW(int flags, nint address, nint* module);

    [DllImport("kernel32.dll")]
    private static extern uint GetModuleFileNameW(nint module, char* path, uint size);

    [DllImport("kernel32.dll")]
    private static extern int FreeLibrary(nint module);
}
