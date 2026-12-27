using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.System;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml.Hosting;
using OhMyLockScreen.Views;
using WinRT;

namespace OhMyLockScreen.Desktop;

internal sealed partial class SceneWindow : IDisposable
{
    private const string ClassName = "OhMyLockScreen.SceneWindow";
    private const string DefaultTitle = "预览场景";
    private const int UseDefault = int.MinValue;
    private const nint AppIconResourceId = 32512;
    private const uint ImageIcon = 1;
    private const uint LoadDefaultSize = 0x00000040, LoadShared = 0x00008000;
    private const int SmCxIcon = 11, SmCyIcon = 12, SmCxSmIcon = 49, SmCySmIcon = 50;
    private const nint IconSmall = 0, IconBig = 1;
    private const uint WmSize = 5, WmClose = 16, WmShowWindow = 24, WmSettingChange = 0x001A, WmSetIcon = 0x0080, WmDpiChanged = 0x02E0;
    private const uint DwmwaUseImmersiveDarkModeBefore20H1 = 19, DwmwaUseImmersiveDarkMode = 20;
    private const uint SwpFrameChangedNoMoveResize = 0x0037;
    private static readonly Dictionary<nint, SceneWindow> Windows = [];
    private static readonly WindowProcedure Procedure = OnMessage;
    private static readonly nint Module = GetModuleHandleW(null);
    private static ushort _atom;

    private readonly DesktopWindowXamlSource _island = new();
    private readonly DesktopSceneHost _view = new();
    private readonly UISettings _uiSettings = new();
    private readonly DispatcherQueue? _queue = DispatcherQueue.GetForCurrentThread();
    private nint _hwnd;
    private nint _native;
    private nint _child;
    private nint _bigIcon;
    private nint _smallIcon;
    private bool? _isDarkTitleBar;
    private bool _disposed;

    internal Guid? SceneId => _view.SceneId;
    internal event Action? Closed;

    internal SceneWindow()
    {
        try
        {
            if (_atom == 0)
            {
                var definition = new WindowClassEx
                {
                    Size = (uint)Marshal.SizeOf<WindowClassEx>(),
                    Instance = Module,
                    WindowProc = Marshal.GetFunctionPointerForDelegate(Procedure),
                    Icon = LoadImageW(Module, AppIconResourceId, ImageIcon, 0, 0, LoadDefaultSize | LoadShared),
                    SmallIcon = LoadImageW(Module, AppIconResourceId, ImageIcon, GetSystemMetrics(SmCxSmIcon), GetSystemMetrics(SmCySmIcon), LoadShared),
                    Cursor = LoadCursorW(0, 32512),
                    Name = ClassName
                };
                _atom = RegisterClassExW(ref definition);
                if (_atom == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            const uint style = 0x00CF0000 | 0x02000000; // WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN
            _hwnd = CreateWindowExW(0, ClassName, DefaultTitle, style, UseDefault, UseDefault,
                UseDefault, UseDefault, 0, 0, Module, 0);
            if (_hwnd == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            Windows.Add(_hwnd, this);
            ApplyWindowIcons();
            ApplyTitleBarTheme();
            _uiSettings.ColorValuesChanged += OnColorValuesChanged;
            AttachIsland();
            _view.FrameRateIndicator.HostWindow = _hwnd;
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

    internal static string FormatTitle(string? sceneName) =>
        string.IsNullOrWhiteSpace(sceneName) ? DefaultTitle : $"预览场景: {sceneName}";

    private unsafe void AttachIsland()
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

    internal async Task ShowAsync(Guid sceneId, CancellationToken token)
    {
        if (IsIconic(_hwnd)) ShowWindow(_hwnd, 9);
        else if (!IsWindowVisible(_hwnd)) ShowWindow(_hwnd, 5);
        SetForegroundWindow(_hwnd);
        _view.SetVisible(true);
        await _view.ShowAsync(sceneId, token);
        UpdateTitle();
    }

    private void UpdateTitle()
    {
        if (_hwnd == 0) return;
        SetWindowTextW(_hwnd, FormatTitle(_view.SceneName));
    }

    private void ApplyWindowIcons(uint dpi = 0)
    {
        if (_hwnd == 0) return;
        if (dpi == 0) dpi = GetDpiForWindow(_hwnd);
        if (dpi == 0) dpi = 96;

        var big = LoadImageW(Module, AppIconResourceId, ImageIcon,
            GetSystemMetricsForDpi(SmCxIcon, dpi), GetSystemMetricsForDpi(SmCyIcon, dpi), 0);
        if (big != 0)
        {
            SendMessageW(_hwnd, WmSetIcon, IconBig, big);
            ReplaceIcon(ref _bigIcon, big);
        }

        var small = LoadImageW(Module, AppIconResourceId, ImageIcon,
            GetSystemMetricsForDpi(SmCxSmIcon, dpi), GetSystemMetricsForDpi(SmCySmIcon, dpi), 0);
        if (small != 0)
        {
            SendMessageW(_hwnd, WmSetIcon, IconSmall, small);
            ReplaceIcon(ref _smallIcon, small);
        }
    }

    private void ApplyTitleBarTheme()
    {
        if (_hwnd == 0) return;
        var background = _uiSettings.GetColorValue(UIColorType.Background);
        var isDark = (5 * background.G + 2 * background.R + background.B) <= (8 * 128);
        if (_isDarkTitleBar == isDark) return;
        var hadTheme = _isDarkTitleBar.HasValue;
        _isDarkTitleBar = isDark;

        var useDark = isDark ? 1 : 0;
        if (DwmSetWindowAttribute(_hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int)) < 0)
            DwmSetWindowAttribute(_hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref useDark, sizeof(int));

        if (hadTheme && IsWindowVisible(_hwnd))
            SetWindowPos(_hwnd, 0, 0, 0, 0, 0, SwpFrameChangedNoMoveResize);
    }

    private void OnColorValuesChanged(UISettings sender, object args)
    {
        _queue?.TryEnqueue(() =>
        {
            if (!_disposed && _hwnd != 0) ApplyTitleBarTheme();
        });
    }

    private static void ReplaceIcon(ref nint slot, nint icon)
    {
        if (slot != 0) DestroyIcon(slot);
        slot = icon;
    }

    private void ResizeIsland()
    {
        if (_child != 0 && GetClientRect(_hwnd, out var area) && area.Right > 0 && area.Bottom > 0)
            SetWindowPos(_child, 0, 0, 0, area.Right, area.Bottom, 0x54);
    }

    private void RequestClose() => PostMessageW(_hwnd, WmClose, 0, 0);

    private static unsafe nint OnMessage(nint hwnd, uint message, nint wParam, nint lParam)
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
                case WmSettingChange:
                    if (lParam != 0 && string.Equals(Marshal.PtrToStringUni(lParam), "ImmersiveColorSet", StringComparison.Ordinal))
                        window.ApplyTitleBarTheme();
                    break;
                case WmDpiChanged:
                    var box = *(Rect*)lParam;
                    SetWindowPos(hwnd, 0, box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top, 0x14);
                    window.ApplyWindowIcons((uint)(wParam & 0xFFFF));
                    return 0;
            }
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    internal static unsafe void Pump()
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
        _uiSettings.ColorValuesChanged -= OnColorValuesChanged;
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
        ReplaceIcon(ref _bigIcon, 0);
        ReplaceIcon(ref _smallIcon, 0);
        Closed?.Invoke();
    }

    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClassEx
    {
        public uint Size;
        public uint Style;
        public nint WindowProc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, Menu;
        public string Name;
        public nint SmallIcon;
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
    private static extern ushort RegisterClassExW(ref WindowClassEx definition);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint extended, string name, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32")]
    private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32")]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32")]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern bool SetWindowTextW(nint hwnd, string text);
    [DllImport("user32")]
    private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")]
    private static extern nint LoadCursorW(nint module, nint cursor);
    [DllImport("user32", SetLastError = true)]
    private static extern nint LoadImageW(nint module, nint name, uint type, int width, int height, uint load);
    [DllImport("user32")]
    private static extern bool DestroyIcon(nint icon);
    [DllImport("user32")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32")]
    private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("dwmapi")]
    private static extern int DwmSetWindowAttribute(nint hwnd, uint attribute, ref int value, int size);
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
    private static extern unsafe int GetMessageW(Message* message, nint hwnd, uint min, uint max);
    [DllImport("user32")]
    private static extern unsafe bool TranslateMessage(Message* message);
    [DllImport("user32")]
    private static extern unsafe nint DispatchMessageW(Message* message);
    [DllImport("user32")]
    internal static extern void PostQuitMessage(int code);
}
