using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.UI.Popups;
using WinRT.Interop;

namespace OhMyLockScreen.FutariNo.Services.EditorWindow;

internal static partial class EditorWindowRecovery
{
    private const string DialogTitle = "OhMyLockScreen 场景编辑器";
    private const string DialogHeader = "需要重启资源管理器";
    private const string ErrorDialogHeader = "恢复场景编辑器失败";
    private const string DialogOwnerClassName = "OhMyLockScreen.EditorWindowRecovery.DialogHost";
    private const uint ErrorIcon = 0x00000010;
    private const uint SetForeground = 0x00010000;
    private const uint Topmost = 0x00040000;
    private const uint WsPopup = 0x80000000;
    private const uint WsExTopmost = 0x00000008;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WmDestroy = 0x0002;
    private const uint WmDialogCompleted = 0x8001;
    private const uint MonitorDefaultToPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const int ErrorClassAlreadyExists = 1410;
    private static readonly nint DpiAwarenessContextPerMonitorAwareV2 = -4;

    private static async Task<bool> ConfirmRestartAsync()
    {
        var selectedIndex = await ShowMessageDialogAsync(
            "受 Windows 系统特性影响，需要重启 Windows 资源管理器（explorer.exe）才能正常显示场景编辑器。重启可能导致当前文件的打开状态丢失。\n\n是否现在重启资源管理器并重新打开应用？",
            DialogHeader,
            ["是", "否"],
            defaultCommandIndex: 0,
            cancelCommandIndex: 1);
        return selectedIndex == 0;
    }

    private static async Task ShowErrorAsync(string message)
    {
        var hasMessage = !string.IsNullOrWhiteSpace(message);
        try
        {
            await ShowMessageDialogAsync(
                hasMessage ? message : $"{ErrorDialogHeader}。",
                ErrorDialogHeader,
                ["确定"],
                defaultCommandIndex: 0,
                cancelCommandIndex: 0);
        }
        catch (Exception exception)
        {
            Debug.WriteLine(exception);
            var fallbackMessage = hasMessage ? $"{ErrorDialogHeader}。\n\n{message}" : $"{ErrorDialogHeader}。";
            MessageBoxW(0, fallbackMessage, DialogTitle, ErrorIcon | SetForeground | Topmost);
        }
    }

    internal static Task<int?> ShowMessageDialogAsync(
        string content,
        string title,
        IReadOnlyList<string> buttonLabels,
        uint defaultCommandIndex,
        uint cancelCommandIndex,
        CancellationToken cancellationToken = default)
    {
        var completion = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        // FutariNo keeps Program.Main as MTA for ApplicationActivation; run WinRT UI on its own STA message loop.
        var thread = new Thread(() =>
        {
            try
            {
                var result = ShowMessageDialogOnCurrentStaThread(
                    content,
                    title,
                    buttonLabels,
                    defaultCommandIndex,
                    cancelCommandIndex,
                    cancellationToken);
                completion.TrySetResult(result);
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        })
        {
            Name = "FutariNoDialog"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static unsafe int? ShowMessageDialogOnCurrentStaThread(
        string content,
        string title,
        IReadOnlyList<string> buttonLabels,
        uint defaultCommandIndex,
        uint cancelCommandIndex,
        CancellationToken cancellationToken)
    {
        _ = SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);

        var moduleHandle = GetModuleHandleW(null);
        ushort classAtom = 0;
        nint ownerWindow = 0;
        var gate = new object();
        nint targetWindow = 0;
        var isCompleted = false;
        IUICommand? selectedCommand = null;
        Exception? dialogError = null;
        IAsyncOperation<IUICommand>? operation = null;

        try
        {
            classAtom = RegisterDialogHostClass(moduleHandle);
            var (x, y, width, height) = GetTargetMonitorWorkArea();
            // Position the invisible owner across the target work area so Shell_Dialog centers cleanly on screen.
            ownerWindow = CreateWindowExW(
                WsExToolWindow | WsExTopmost,
                DialogOwnerClassName,
                string.Empty,
                WsPopup,
                x,
                y,
                width,
                height,
                0,
                0,
                moduleHandle,
                0);
            if (ownerWindow == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            targetWindow = ownerWindow;

            var dialog = new MessageDialog(content, title);
            var selectedIndex = -1;
            var commands = new UICommand[buttonLabels.Count];
            for (var index = 0; index < buttonLabels.Count; index++)
            {
                var commandIndex = index;
                var command = new UICommand(buttonLabels[index], _ => Volatile.Write(ref selectedIndex, commandIndex));
                commands[index] = command;
                dialog.Commands.Add(command);
            }

            dialog.DefaultCommandIndex = defaultCommandIndex;
            dialog.CancelCommandIndex = cancelCommandIndex;
            InitializeWithWindow.Initialize(dialog, ownerWindow);

            cancellationToken.ThrowIfCancellationRequested();
            using var cancellation = cancellationToken.Register(() =>
                PostMessageW(ownerWindow, WmDialogCompleted, 0, 0));
            operation = dialog.ShowAsync();
            operation.Completed = (asyncOperation, status) =>
            {
                nint windowToNotify;
                lock (gate)
                {
                    if (status == AsyncStatus.Completed)
                    {
                        try
                        {
                            selectedCommand = asyncOperation.GetResults();
                        }
                        catch (Exception exception)
                        {
                            dialogError = exception;
                        }
                    }
                    else if (status == AsyncStatus.Error)
                    {
                        dialogError = asyncOperation.ErrorCode ?? new COMException("显示对话框失败。");
                    }

                    isCompleted = true;
                    windowToNotify = targetWindow;
                }

                if (windowToNotify != 0)
                {
                    _ = PostMessageW(windowToNotify, WmDialogCompleted, 0, 0);
                }
            };

            while (true)
            {
                lock (gate)
                {
                    if (isCompleted)
                    {
                        break;
                    }
                }

                if (GetMessageW(out var message, 0, 0, 0) <= 0)
                {
                    break;
                }

                _ = TranslateMessage(in message);
                _ = DispatchMessageW(in message);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (dialogError is not null)
            {
                ExceptionDispatchInfo.Capture(dialogError).Throw();
            }

            var invokedIndex = Volatile.Read(ref selectedIndex);
            if (invokedIndex >= 0)
            {
                return invokedIndex;
            }

            if (selectedCommand is not null)
            {
                for (var index = 0; index < commands.Length; index++)
                {
                    if (Equals(selectedCommand, commands[index]))
                    {
                        return index;
                    }
                }
            }

            return null;
        }
        finally
        {
            bool shouldCancel;
            lock (gate)
            {
                shouldCancel = !isCompleted;
                targetWindow = 0;
            }

            if (shouldCancel)
            {
                try
                {
                    operation?.Cancel();
                }
                catch (Exception exception)
                {
                    Debug.WriteLine(exception);
                }
            }

            if (ownerWindow != 0 && IsWindow(ownerWindow) != 0)
            {
                _ = DestroyWindow(ownerWindow);
            }

            if (classAtom != 0)
            {
                _ = UnregisterClassW(DialogOwnerClassName, moduleHandle);
            }
        }
    }

    private static unsafe ushort RegisterDialogHostClass(nint moduleHandle)
    {
        fixed (char* classNamePointer = DialogOwnerClassName)
        {
            var windowClass = new WndClassExW
            {
                Size = (uint)sizeof(WndClassExW),
                WindowProc = &DialogHostWindowProc,
                Instance = moduleHandle,
                ClassName = classNamePointer
            };
            var classAtom = RegisterClassExW(in windowClass);
            if (classAtom == 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error != ErrorClassAlreadyExists)
                {
                    throw new Win32Exception(error);
                }
            }

            return classAtom;
        }
    }

    private static (int X, int Y, int Width, int Height) GetTargetMonitorWorkArea()
    {
        var monitor = GetCursorPos(out var cursor) != 0
            ? MonitorFromPoint(cursor, MonitorDefaultToNearest)
            : 0;
        if (monitor == 0)
        {
            monitor = MonitorFromPoint(default, MonitorDefaultToPrimary);
        }

        if (monitor != 0)
        {
            var monitorInfo = new MonitorInfo { Size = (uint)Unsafe.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(monitor, ref monitorInfo) != 0)
            {
                var width = monitorInfo.Work.Right - monitorInfo.Work.Left;
                var height = monitorInfo.Work.Bottom - monitorInfo.Work.Top;
                if (width > 0 && height > 0)
                {
                    return (monitorInfo.Work.Left, monitorInfo.Work.Top, width, height);
                }
            }
        }

        var screenWidth = Math.Max(GetSystemMetrics(SmCxScreen), 1);
        var screenHeight = Math.Max(GetSystemMetrics(SmCyScreen), 1);
        return (0, 0, screenWidth, screenHeight);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint DialogHostWindowProc(nint windowHandle, uint message, nuint wParam, nint lParam)
    {
        if (message is WmDialogCompleted or WmDestroy)
        {
            PostQuitMessage(0);
            return 0;
        }

        return DefWindowProcW(windowHandle, message, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WndClassExW
    {
        public uint Size;
        public uint Style;
        public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint> WindowProc;
        public int ClassExtraBytes;
        public int WindowExtraBytes;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint BackgroundBrush;
        public char* MenuName;
        public char* ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Message
    {
        public nint WindowHandle;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public NativePoint Point;
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint windowHandle, string text, string caption, uint type);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int SetProcessDpiAwarenessContext(nint value);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial nint GetModuleHandleW(char* moduleName);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(in WndClassExW windowClass);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int UnregisterClassW(string className, nint instance);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        nint parentWindow,
        nint menu,
        nint instance,
        nint parameter);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int DestroyWindow(nint windowHandle);

    [LibraryImport("user32.dll")]
    private static partial int IsWindow(nint windowHandle);

    [LibraryImport("user32.dll")]
    private static partial int GetCursorPos(out NativePoint point);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(NativePoint point, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int GetMonitorInfoW(nint monitor, ref MonitorInfo monitorInfo);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out Win32Message message, nint windowHandle, uint messageFilterMin, uint messageFilterMax);

    [LibraryImport("user32.dll")]
    private static partial int TranslateMessage(in Win32Message message);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(in Win32Message message);

    [LibraryImport("user32.dll")]
    private static partial int PostMessageW(nint windowHandle, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int exitCode);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint windowHandle, uint message, nuint wParam, nint lParam);
}
