using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using Sentry;
using Sentry.Protocol;

namespace OhMyLockScreen.Services.Diagnostics;

internal sealed record SentryNativeStack(string Source, SentryStackTrace Stack, List<DebugImage> Images)
{
    internal const string RestrictedReferenceKey = "__RestrictedErrorObjectReference";
    private const string HintKey = "OhMyLockScreen.NativeStack";

    internal SentryHint CreateHint() => new() { Items = { [HintKey] = this } };

    internal string? FormatForReport()
    {
        var text = new StringBuilder();
        // Show the most recent frame first, without exposing absolute process addresses.
        for (int i = Stack.Frames.Count - 1; i >= 0; --i)
        {
            var frame = Stack.Frames[i];
            if (frame.InstructionAddress is not long pc || frame.ImageAddress is not long image ||
                pc < image || string.IsNullOrEmpty(frame.Package))
                continue;

            if (text.Length == 0)
                text.Append(Source == "winrt_origin" ? "WinRT 原始堆栈 (winrt_origin)" : "XAML 分发堆栈 (xaml_dispatch)");
            text.AppendLine().Append(Path.GetFileName(frame.Package)).Append($"+0x{pc - image:X}");
        }
        return text.Length == 0 ? null : text.ToString();
    }

    internal static void Attach(SentryEvent evt, SentryHint hint)
    {
        // The SDK orders nested exceptions innermost first. Only augment the outer exception.
        if (!hint.Items.TryGetValue(HintKey, out var value) || value is not SentryNativeStack native ||
            evt.SentryExceptions?.LastOrDefault() is not { } outer ||
            outer.Stacktrace?.Frames.Count > 0 || !string.IsNullOrEmpty(evt.Exception?.StackTrace))
        {
            return;
        }

        evt.DebugImages ??= [];
        foreach (var image in native.Images)
        {
            if (!evt.DebugImages.Any(existing => existing.Type == "pe" && existing.ImageAddress == image.ImageAddress))
                evt.DebugImages.Add(image);
        }

        outer.Stacktrace = native.Stack;
        evt.SetTag("native_stack_source", native.Source);
    }

    internal static unsafe SentryNativeStack? FromAddresses(string source, ReadOnlySpan<nint> addresses)
    {
        var images = new Dictionary<nint, DebugImage>();
        var stack = new SentryStackTrace { AddressAdjustment = InstructionAddressAdjustment.All };

        // WinRT returns the most recent frame first. Sentry expects the opposite order.
        for (int i = addresses.Length - 1; i >= 0; --i)
        {
            nint pc = addresses[i];
            const int FromAddress = 4;
            nint module;
            if (pc == 0 || GetModuleHandleExW(FromAddress, pc, &module) == 0)
                continue;

            try
            {
                if (!images.TryGetValue(module, out var image))
                {
                    image = ReadImage(module);
                    if (image == null)
                        continue;
                    images.Add(module, image);
                }

                stack.Frames.Add(new SentryStackFrame
                {
                    Platform = "native",
                    Package = image.CodeFile,
                    ImageAddress = image.ImageAddress,
                    InstructionAddress = (long)(nuint)pc
                });
            }
            finally
            {
                FreeLibrary(module);
            }
        }

        return stack.Frames.Count == 0 ? null : new(source, stack, [.. images.Values]);
    }

    private static unsafe DebugImage? ReadImage(nint module)
    {
        char* path = stackalloc char[1024];
        uint length = GetModuleFileNameW(module, path, 1024);
        if (length is 0 or >= 1024)
            return null;

        string file = new(path, 0, (int)length);
        var image = new DebugImage
        {
            Type = "pe",
            ImageAddress = (long)(nuint)module,
            CodeFile = Path.GetFileName(file)
        };
        try
        {
            using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(stream);
            if (pe.PEHeaders.PEHeader is { } header)
            {
                image.ImageSize = header.SizeOfImage;
                image.CodeId = $"{pe.PEHeaders.CoffHeader.TimeDateStamp:x8}{header.SizeOfImage:x}";
            }
            foreach (var entry in pe.ReadDebugDirectory())
            {
                if (entry.Type != DebugDirectoryEntryType.CodeView)
                    continue;

                var data = pe.ReadCodeViewDebugDirectoryData(entry);
                image.DebugFile = Path.GetFileName(data.Path);
                image.DebugId = $"{data.Guid:D}-{data.Age:x}";
                break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            // A module can remain loaded even when its file is no longer accessible.
        }
        return image;
    }

    [DllImport("kernel32.dll")]
    private static extern unsafe int GetModuleHandleExW(int flags, nint address, nint* module);

    [DllImport("kernel32.dll")]
    private static extern unsafe uint GetModuleFileNameW(nint module, char* path, uint size);

    [DllImport("kernel32.dll")]
    private static extern int FreeLibrary(nint module);
}
