using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.UI.Xaml.Hosting;
using OhMyLockScreen.Views;
using WinRT;

namespace OhMyLockScreen.Desktop;

internal sealed unsafe partial class SceneWindow : IDisposable
{
    private const string ClassName = "OhMyLockScreen.SceneWindow";
    private const int UseDefault = int.MinValue;
    private const uint WmSize = 5, WmClose = 16, WmShowWindow = 24, WmDpiChanged = 0x2E0;
    private static readonly Dictionary<nint, SceneWindow> Windows = [];
    private static readonly WindowProcedure Procedure = OnMessage;
    private static readonly nint Module = GetModuleHandleW(null);
    private static ushort _atom;

    private readonly DesktopWindowXamlSource _island = new();
    private readonly DesktopSceneHost _view = new();
    private nint _hwnd;
    private nint _native;
    private nint _child;
    private bool _disposed;

    internal Guid? SceneId => _view.SceneId;
    internal event Action? Closed;

    internal SceneWindow()
    {
        try
        {
            if (_atom == 0)
            {
                var definition = new WindowClass
                {
                    Instance = Module,
                    WindowProc = Marshal.GetFunctionPointerForDelegate(Procedure),
                    Cursor = LoadCursorW(0, 32512),
                    Name = ClassName
                };
                _atom = RegisterClassW(ref definition);
                if (_atom == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            const uint style = 0x00CF0000 | 0x02000000; // WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN
            _hwnd = CreateWindowExW(0, ClassName, "场景预览 - OhMyLockScreen", style, UseDefault, UseDefault,
                UseDefault, UseDefault, 0, 0, Module, 0);
            if (_hwnd == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            Windows.Add(_hwnd, this);
            AttachIsland();
            _view.CloseRequested += RequestClose;
            _island.Content = _view;
            ResizeIsland();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void AttachIsland()
    {
        // IDesktopWindowXamlSourceNative2 包含 AttachToWindow、get_WindowHandle 和 PreTranslateMessage。
        var iid = new Guid("e3dcd8c7-3057-4692-99c3-7b7720afda31");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(((IWinRTObject)_island).NativeObject.ThisPtr, in iid, out _native));
        var table = *(nint**)_native;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, int>)table[3])(_native, _hwnd));
        nint child;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint*, int>)table[4])(_native, &child));
        _child = child;
    }

    internal Task ShowAsync(Guid sceneId, CancellationToken token)
    {
        if (IsIconic(_hwnd)) ShowWindow(_hwnd, 9);
        else if (!IsWindowVisible(_hwnd)) ShowWindow(_hwnd, 5);
        SetForegroundWindow(_hwnd);
        _view.SetVisible(true);
        return _view.ShowAsync(sceneId, token);
    }

    private void ResizeIsland()
    {
        if (_child != 0 && GetClientRect(_hwnd, out var area) && area.Right > 0 && area.Bottom > 0)
            SetWindowPos(_child, 0, 0, 0, area.Right, area.Bottom, 0x54);
    }

    private void RequestClose() => PostMessageW(_hwnd, WmClose, 0, 0);

    private static nint OnMessage(nint hwnd, uint message, nint wParam, nint lParam)
    {
        if (Windows.TryGetValue(hwnd, out var window))
        {
            switch (message)
            {
                case WmClose:
                    window.Dispose();
                    return 0;
                case WmSize:
                    window.ResizeIsland();
                    window._view.SetVisible(wParam != 1 && IsWindowVisible(hwnd));
                    break;
                case WmShowWindow:
                    window._view.SetVisible(wParam != 0 && !IsIconic(hwnd));
                    break;
                case WmDpiChanged:
                    var box = *(Rect*)lParam;
                    SetWindowPos(hwnd, 0, box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top, 0x14);
                    return 0;
            }
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    internal static void Pump()
    {
        Message message;
        while (GetMessageW(&message, 0, 0, 0) > 0)
        {
            var handled = 0;
            var root = GetAncestor(message.Handle, 2);
            if (Windows.TryGetValue(root, out var window) && window._native != 0)
            {
                var native = window._native;
                var translate = (delegate* unmanaged[Stdcall]<nint, Message*, int*, int>)(*(nint**)native)[5];
                translate(native, &message, &handled);
            }
            if (handled != 0) continue;
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _view.CloseRequested -= RequestClose;
        _view.Dispose();
        _island.Content = null;
        if (_native != 0) Marshal.Release(_native);
        _native = 0;
        _child = 0;
        _island.Dispose();
        if (_hwnd != 0)
        {
            Windows.Remove(_hwnd);
            DestroyWindow(_hwnd);
            _hwnd = 0;
        }
        Closed?.Invoke();
    }

    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public nint WindowProc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, Menu;
        public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Handle;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WindowClass definition);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint extended, string name, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32")]
    private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32")]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32")]
    private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")]
    private static extern nint LoadCursorW(nint module, nint cursor);
    [DllImport("user32")]
    private static extern bool IsIconic(nint hwnd);
    [DllImport("user32")]
    private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")]
    private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32")]
    private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")]
    private static extern bool GetClientRect(nint hwnd, out Rect area);
    [DllImport("user32")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32")]
    private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32")]
    private static extern int GetMessageW(Message* message, nint hwnd, uint min, uint max);
    [DllImport("user32")]
    private static extern bool TranslateMessage(Message* message);
    [DllImport("user32")]
    private static extern nint DispatchMessageW(Message* message);
    [DllImport("user32")]
    internal static extern void PostQuitMessage(int code);
}
