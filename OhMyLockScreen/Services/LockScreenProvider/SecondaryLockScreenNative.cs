using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Windows.UI.Core;
using Windows.UI.Xaml;
using WinRT;

namespace OhMyLockScreen.Services.LockScreenProvider;

internal sealed record MonitorSnapshot(
    nint Handle,
    string DeviceName,
    bool IsPrimary,
    int Left,
    int Top,
    int Right,
    int Bottom,
    uint DpiX,
    uint DpiY)
{
    internal int Width => Right - Left;
    internal int Height => Bottom - Top;
}

internal static unsafe partial class SecondaryLockScreenNative
{
    internal const uint ZBID_LOCK = 17;

    internal const uint WS_POPUP = 0x80000000;
    internal const uint WS_CLIPCHILDREN = 0x02000000;
    internal const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;

    internal const uint SWP_NOZORDER = 0x0004;
    internal const uint SWP_NOACTIVATE = 0x0010;
    internal const uint SWP_SHOWWINDOW = 0x0040;

    internal const int SW_SHOWNOACTIVATE = 4;

    internal const uint WM_SIZE = 0x0005;
    internal const uint WM_ACTIVATE = 0x0006;
    internal const uint WM_SETFOCUS = 0x0007;
    internal const uint WM_DISPLAYCHANGE = 0x007E;
    internal const uint WM_DPICHANGED = 0x02E0;

    internal const int WA_INACTIVE = 0;
    internal const uint MONITORINFOF_PRIMARY = 0x00000001;
    internal const int MDT_EFFECTIVE_DPI = 0;

    private static readonly Guid IID_ICoreWindowInterop = new("45D64A29-A63E-4CB6-B498-5781D298CB4F");

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WNDCLASSW
    {
        public uint Style;
        public nint LpfnWndProc;
        public int CbClsExtra;
        public int CbWndExtra;
        public nint HInstance;
        public nint HIcon;
        public nint HCursor;
        public nint HbrBackground;
        public char* LpszMenuName;
        public char* LpszClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MONITORINFOEXW
    {
        public uint CbSize;
        public RECT RcMonitor;
        public RECT RcWork;
        public uint DwFlags;
        public fixed char SzDevice[32];
    }

    internal static string FormatHr(int hr) => $"0x{unchecked((uint)hr):X8}";

    internal static nint GetCoreWindowHandle(CoreWindow? coreWindow)
    {
        if (coreWindow is null)
        {
            return 0;
        }

        try
        {
            var ptr = ((IWinRTObject)coreWindow).NativeObject.ThisPtr;
            var iid = IID_ICoreWindowInterop;
            if (Marshal.QueryInterface(ptr, in iid, out var interop) < 0 || interop == 0)
            {
                return 0;
            }

            try
            {
                // ICoreWindowInterop::get_WindowHandle is vtable slot 3.
                var getHandle = (delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)interop)[3];
                nint hwnd = 0;
                return getHandle(interop, &hwnd) >= 0 ? hwnd : 0;
            }
            finally
            {
                Marshal.Release(interop);
            }
        }
        catch
        {
            return 0;
        }
    }

    internal static (bool Ok, uint Band) QueryBand(nint hwnd)
    {
        if (hwnd == 0)
        {
            return (false, 0);
        }

        uint band = 0;
        var ok = GetWindowBand(hwnd, &band) != 0;
        return (ok, band);
    }

    internal static bool TryGetClientRect(nint hwnd, out RECT rect)
    {
        RECT r = default;
        var ok = hwnd != 0 && GetClientRect(hwnd, &r) != 0;
        rect = r;
        return ok;
    }

    internal static List<MonitorSnapshot> EnumerateMonitors()
    {
        var list = new List<MonitorSnapshot>();
        var handle = GCHandle.Alloc(list);
        try
        {
            EnumDisplayMonitors(0, 0, &OnEnumMonitor, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return list;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnEnumMonitor(nint hMonitor, nint hdcMonitor, RECT* lprcMonitor, nint dwData)
    {
        try
        {
            var list = (List<MonitorSnapshot>)GCHandle.FromIntPtr(dwData).Target!;
            MONITORINFOEXW info = default;
            info.CbSize = (uint)sizeof(MONITORINFOEXW);
            if (GetMonitorInfoW(hMonitor, &info) != 0)
            {
                var deviceName = new string(info.SzDevice);
                uint dpiX = 96, dpiY = 96;
                try
                {
                    if (GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, &dpiX, &dpiY) < 0 || dpiX == 0)
                    {
                        dpiX = 96;
                        dpiY = 96;
                    }
                }
                catch
                {
                    dpiX = 96;
                    dpiY = 96;
                }

                list.Add(new MonitorSnapshot(
                    hMonitor,
                    deviceName,
                    (info.DwFlags & MONITORINFOF_PRIMARY) != 0,
                    info.RcMonitor.Left,
                    info.RcMonitor.Top,
                    info.RcMonitor.Right,
                    info.RcMonitor.Bottom,
                    dpiX,
                    dpiY));
            }
        }
        catch
        {
            // Keep enumerating remaining monitors.
        }

        return 1;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial ushort RegisterClassW(WNDCLASSW* lpWndClass);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial nint CreateWindowExW(
        uint dwExStyle,
        char* lpClassName,
        char* lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int DestroyWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    internal static partial nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [LibraryImport("user32.dll")]
    internal static partial int ShowWindow(nint hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    internal static partial nint SetFocus(nint hWnd);

    [LibraryImport("user32.dll")]
    internal static partial int GetClientRect(nint hWnd, RECT* lpRect);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int GetWindowBand(nint hWnd, uint* pdwBand);

    [LibraryImport("user32.dll")]
    internal static partial int EnumDisplayMonitors(
        nint hdc,
        nint lprcClip,
        delegate* unmanaged[Stdcall]<nint, nint, RECT*, nint, int> lpfnEnum,
        nint dwData);

    [LibraryImport("user32.dll")]
    internal static partial int GetMonitorInfoW(nint hMonitor, MONITORINFOEXW* lpmi);

    [LibraryImport("user32.dll")]
    internal static partial nint LoadCursorW(nint hInstance, nint lpCursorName);

    [LibraryImport("shcore.dll")]
    internal static partial int GetDpiForMonitor(nint hmonitor, int dpiType, uint* dpiX, uint* dpiY);

    [LibraryImport("kernel32.dll")]
    internal static partial nint GetModuleHandleW(char* lpModuleName);

    [LibraryImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
    internal static partial int WindowsCreateString(char* sourceString, uint length, nint* hstring);

    [LibraryImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
    internal static partial int WindowsDeleteString(nint hstring);

    [LibraryImport("api-ms-win-core-winrt-l1-1-0.dll")]
    internal static partial int RoActivateInstance(nint activatableClassId, nint* instance);
}

/// <summary>在锁屏 UWP 进程内通过私有的 CXamlIslandRoot + DesktopWindowContentBridge 托管副屏 XAML 树。</summary>
internal sealed unsafe class PrivateXamlIslandHost : IDisposable
{
    private const string BridgeRuntimeClass = "Windows.UI.Core.Private.DesktopWindowContentBridge";
    private const string HostClassName = "OhMyLockScreen.SecondaryLockIslandHost";
    private const int ErrorNotSupportedHr = unchecked((int)0x80070032);

    // Private Windows.UI.Xaml / Windows.UI.Core.Private COM interfaces verified on Windows 10/11.
    private static readonly Guid IID_IFrameworkApplicationPrivate = new("b3ab45d8-6a4e-4e76-a00d-32d4643a9f1a");
    private static readonly Guid IID_IDesktopWindowContentBridgeInterop = new("37642806-f421-4fd0-9f82-23ae7c776182");
    private static readonly Guid IID_IDesktopWindowContentBridge = new("092d08d2-537a-5d86-bad5-e8c8147d2ab3");
    private static readonly Guid IID_IXamlIsland = new("412b49d7-b8b7-416a-b49b-57f9edbef991");
    private static readonly Guid IID_ICompositor = new("b403ca50-7f8c-4e83-985f-cc45060036d8");
    private static readonly Guid IID_IUIElement = new("676d0be9-b65c-41c6-ba40-58cf87f201c1");
    private static readonly Guid IID_IClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

    private static readonly nint ModuleHandle = SecondaryLockScreenNative.GetModuleHandleW(null);
    private static readonly Dictionary<nint, PrivateXamlIslandHost> Instances = [];
    private static ushort _hostClassAtom;

    private readonly Action? _onDisplayChange;
    private readonly ILogger? _logger;

    private nint _hostHwnd;
    private nint _bridgeHwnd;
    private nint _bridgeInspectable;
    private nint _bridgeInterop;
    private nint _bridgeTyped;
    private nint _frameworkAppPrivate;
    private nint _xamlIsland;
    private nint _appContent;
    private bool _tornDown;

    internal PrivateXamlIslandHost(Action? onDisplayChange = null, ILogger? logger = null)
    {
        _onDisplayChange = onDisplayChange;
        _logger = logger;
    }

    internal bool Create(nint coreHwnd, MonitorSnapshot monitor, UIElement rootUiElement)
    {
        EnsureClassRegistered();

        // WS_EX_NOREDIRECTIONBITMAP prevents GDI flash and enables alpha compositing during unlock fade.
        // Owning the popup by the band-17 lock CoreWindow causes both hostHwnd and bridgeHwnd to inherit band 17.
        Marshal.SetLastPInvokeError(0);
        fixed (char* className = HostClassName)
        fixed (char* title = $"OhMyLockScreen Secondary Lock ({monitor.DeviceName})")
        {
            _hostHwnd = SecondaryLockScreenNative.CreateWindowExW(
                SecondaryLockScreenNative.WS_EX_NOREDIRECTIONBITMAP,
                className,
                title,
                SecondaryLockScreenNative.WS_POPUP | SecondaryLockScreenNative.WS_CLIPCHILDREN,
                monitor.Left,
                monitor.Top,
                monitor.Width,
                monitor.Height,
                coreHwnd,
                0,
                ModuleHandle,
                0);
        }

        if (_hostHwnd == 0)
        {
            _logger?.LogWarning("副屏宿主窗口创建失败 ({DeviceName}, Win32=0x{Error:X8})", monitor.DeviceName, Marshal.GetLastPInvokeError());
            return false;
        }

        Instances[_hostHwnd] = this;

        if (!InitializeIslandAndBridge(monitor, rootUiElement))
        {
            Teardown();
            return false;
        }

        return true;
    }

    private bool InitializeIslandAndBridge(MonitorSnapshot monitor, UIElement rootUiElement)
    {
        nint hstr = 0;
        int hrStr;
        fixed (char* classPtr = BridgeRuntimeClass)
        {
            hrStr = SecondaryLockScreenNative.WindowsCreateString(classPtr, (uint)BridgeRuntimeClass.Length, &hstr);
        }

        if (hrStr < 0 || hstr == 0)
        {
            return FailStep(monitor.DeviceName, "WindowsCreateString(DesktopWindowContentBridge)", hrStr);
        }

        int hrActivate;
        nint bridgeInspectable = 0;
        try
        {
            hrActivate = SecondaryLockScreenNative.RoActivateInstance(hstr, &bridgeInspectable);
        }
        finally
        {
            SecondaryLockScreenNative.WindowsDeleteString(hstr);
        }

        _bridgeInspectable = bridgeInspectable;
        if (hrActivate < 0 || _bridgeInspectable == 0)
        {
            return FailStep(monitor.DeviceName, "RoActivateInstance(DesktopWindowContentBridge)", hrActivate);
        }

        var appPtr = ((IWinRTObject)Application.Current).NativeObject.ThisPtr;
        var iidFap = IID_IFrameworkApplicationPrivate;
        var hrFap = Marshal.QueryInterface(appPtr, in iidFap, out _frameworkAppPrivate);
        if (hrFap < 0 || _frameworkAppPrivate == 0)
        {
            return FailStep(monitor.DeviceName, "QI(IFrameworkApplicationPrivate)", hrFap);
        }

        // IFrameworkApplicationPrivate::CreateIslandWithContentBridge is vtable slot 9.
        // Passing the bridge itself as owner is required; fall back to null only on E_INVALIDARG.
        var createIsland = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)(*(nint**)_frameworkAppPrivate)[9];
        nint islandRaw = 0;
        var hrCreateIsland = createIsland(_frameworkAppPrivate, _bridgeInspectable, _bridgeInspectable, &islandRaw);
        if (hrCreateIsland == unchecked((int)0x80070057))
        {
            hrCreateIsland = createIsland(_frameworkAppPrivate, 0, _bridgeInspectable, &islandRaw);
        }

        if (hrCreateIsland < 0 || islandRaw == 0)
        {
            return FailStep(monitor.DeviceName, "CreateIslandWithContentBridge", hrCreateIsland);
        }

        var iidIsland = IID_IXamlIsland;
        var hrQiIsland = Marshal.QueryInterface(islandRaw, in iidIsland, out _xamlIsland);
        Marshal.Release(islandRaw);
        if (hrQiIsland < 0 || _xamlIsland == 0)
        {
            return FailStep(monitor.DeviceName, "QI(IXamlIsland)", hrQiIsland);
        }

        var iidInterop = IID_IDesktopWindowContentBridgeInterop;
        var hrInterop = Marshal.QueryInterface(_bridgeInspectable, in iidInterop, out _bridgeInterop);
        if (hrInterop < 0 || _bridgeInterop == 0)
        {
            return FailStep(monitor.DeviceName, "QI(IDesktopWindowContentBridgeInterop)", hrInterop);
        }

        var compRaw = ((IWinRTObject)Window.Current.Compositor).NativeObject.ThisPtr;
        var iidComp = IID_ICompositor;
        var hrComp = Marshal.QueryInterface(compRaw, in iidComp, out var compositorPtr);
        if (hrComp < 0 || compositorPtr == 0)
        {
            return FailStep(monitor.DeviceName, "QI(ICompositor)", hrComp);
        }

        int hrInit;
        try
        {
            // IDesktopWindowContentBridgeInterop::Initialize is vtable slot 3.
            var initFn = (delegate* unmanaged[Stdcall]<nint, nint, nint, int>)(*(nint**)_bridgeInterop)[3];
            hrInit = initFn(_bridgeInterop, compositorPtr, _hostHwnd);
        }
        finally
        {
            Marshal.Release(compositorPtr);
        }

        if (hrInit < 0)
        {
            return FailStep(monitor.DeviceName, "IDesktopWindowContentBridgeInterop::Initialize", hrInit);
        }

        // IDesktopWindowContentBridgeInterop::get_HWnd is vtable slot 4.
        nint bHwnd = 0;
        var getHwndFn = (delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)_bridgeInterop)[4];
        var hrGetHwnd = getHwndFn(_bridgeInterop, &bHwnd);
        _bridgeHwnd = bHwnd;
        if (hrGetHwnd < 0 || _bridgeHwnd == 0)
        {
            return FailStep(monitor.DeviceName, "IDesktopWindowContentBridgeInterop::get_HWnd", hrGetHwnd);
        }

        // IXamlIsland::get_AppContent is vtable slot 6.
        var getAppContentFn = (delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)_xamlIsland)[6];
        nint appContent = 0;
        var hrAppContent = getAppContentFn(_xamlIsland, &appContent);
        _appContent = appContent;
        if (hrAppContent < 0 || _appContent == 0)
        {
            return FailStep(monitor.DeviceName, "IXamlIsland::get_AppContent", hrAppContent);
        }

        var iidBridge = IID_IDesktopWindowContentBridge;
        var hrBridgeQi = Marshal.QueryInterface(_bridgeInspectable, in iidBridge, out _bridgeTyped);
        if (hrBridgeQi < 0 || _bridgeTyped == 0)
        {
            return FailStep(monitor.DeviceName, "QI(IDesktopWindowContentBridge)", hrBridgeQi);
        }

        // IDesktopWindowContentBridge::Connect is vtable slot 9.
        var connectFn = (delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)_bridgeTyped)[9];
        var hrConnect = connectFn(_bridgeTyped, _appContent);
        if (hrConnect < 0)
        {
            return FailStep(monitor.DeviceName, "IDesktopWindowContentBridge::Connect", hrConnect);
        }

        // Apply target monitor DPI before put_Content so frame 1 mounts at native secondary scale.
        // Under PMv2 the bridge auto-tracks monitor DPI and returns ERROR_NOT_SUPPORTED (0x80070032), which is expected.
        var hrScale = TrySetScaleFactor(Math.Max(monitor.DpiX, 96u) / 96.0f);
        if (hrScale < 0 && hrScale != ErrorNotSupportedHr)
        {
            _logger?.LogWarning(
                "副屏 XAML Island 设置缩放失败 ({DeviceName}, HR={Hr})",
                monitor.DeviceName,
                SecondaryLockScreenNative.FormatHr(hrScale));
        }

        SecondaryLockScreenNative.SetWindowPos(
            _bridgeHwnd,
            0,
            0,
            0,
            monitor.Width,
            monitor.Height,
            SecondaryLockScreenNative.SWP_NOZORDER | SecondaryLockScreenNative.SWP_NOACTIVATE | SecondaryLockScreenNative.SWP_SHOWWINDOW);
        SecondaryLockScreenNative.ShowWindow(_hostHwnd, SecondaryLockScreenNative.SW_SHOWNOACTIVATE);

        var uiRaw = ((IWinRTObject)rootUiElement).NativeObject.ThisPtr;
        var iidUi = IID_IUIElement;
        var hrUiQi = Marshal.QueryInterface(uiRaw, in iidUi, out var uiElementPtr);
        if (hrUiQi < 0 || uiElementPtr == 0)
        {
            return FailStep(monitor.DeviceName, "QI(IUIElement)", hrUiQi);
        }

        int hrPutContent;
        try
        {
            // IXamlIsland::put_Content is vtable slot 8.
            var putContentFn = (delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)_xamlIsland)[8];
            hrPutContent = putContentFn(_xamlIsland, uiElementPtr);
        }
        finally
        {
            Marshal.Release(uiElementPtr);
        }

        if (hrPutContent < 0)
        {
            return FailStep(monitor.DeviceName, "IXamlIsland::put_Content", hrPutContent);
        }

        return true;
    }

    internal int TrySetScaleFactor(float scale)
    {
        if (_bridgeTyped == 0)
        {
            return unchecked((int)0x80004005);
        }

        // IDesktopWindowContentBridge::put_ScaleFactor is vtable slot 8.
        var putFn = (delegate* unmanaged[Stdcall]<nint, float, int>)(*(nint**)_bridgeTyped)[8];
        return putFn(_bridgeTyped, scale);
    }

    internal void UpdateBoundsAndDpi(MonitorSnapshot monitor)
    {
        if (_tornDown || _hostHwnd == 0)
        {
            return;
        }

        SecondaryLockScreenNative.SetWindowPos(
            _hostHwnd,
            0,
            monitor.Left,
            monitor.Top,
            monitor.Width,
            monitor.Height,
            SecondaryLockScreenNative.SWP_NOZORDER | SecondaryLockScreenNative.SWP_NOACTIVATE);

        if (_bridgeHwnd != 0)
        {
            SecondaryLockScreenNative.SetWindowPos(
                _bridgeHwnd,
                0,
                0,
                0,
                monitor.Width,
                monitor.Height,
                SecondaryLockScreenNative.SWP_NOZORDER | SecondaryLockScreenNative.SWP_NOACTIVATE);
        }

        TrySetScaleFactor(Math.Max(monitor.DpiX, 96u) / 96.0f);
    }

    internal void EnsureFocus()
    {
        if (_tornDown)
        {
            return;
        }

        if (_bridgeHwnd != 0)
        {
            SecondaryLockScreenNative.SetFocus(_bridgeHwnd);
        }

        if (_xamlIsland != 0)
        {
            // IXamlIsland::SetFocus is vtable slot 13.
            var setFocusFn = (delegate* unmanaged[Stdcall]<nint, int>)(*(nint**)_xamlIsland)[13];
            _ = setFocusFn(_xamlIsland);
        }
    }

    internal void Teardown()
    {
        if (_tornDown)
        {
            return;
        }

        _tornDown = true;

        // 1. put_Content(null) triggers Unloaded across the hosted ScenePresenter tree before bridge/window teardown.
        if (_xamlIsland != 0)
        {
            var putContentFn = (delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)_xamlIsland)[8];
            var hrPutNull = putContentFn(_xamlIsland, 0);
            if (hrPutNull < 0)
            {
                _logger?.LogWarning("副屏 XAML Island 清理内容失败 (HR={Hr})", SecondaryLockScreenNative.FormatHr(hrPutNull));
            }
        }

        // 2. IClosable::Close on DesktopWindowContentBridge (vtable slot 6).
        if (_bridgeInspectable != 0)
        {
            var iidClosable = IID_IClosable;
            if (Marshal.QueryInterface(_bridgeInspectable, in iidClosable, out var closablePtr) >= 0 && closablePtr != 0)
            {
                try
                {
                    var closeFn = (delegate* unmanaged[Stdcall]<nint, int>)(*(nint**)closablePtr)[6];
                    var hrClose = closeFn(closablePtr);
                    if (hrClose < 0)
                    {
                        _logger?.LogWarning("副屏 ContentBridge 关闭失败 (HR={Hr})", SecondaryLockScreenNative.FormatHr(hrClose));
                    }
                }
                finally
                {
                    Marshal.Release(closablePtr);
                }
            }
        }

        // 3. IFrameworkApplicationPrivate::RemoveIsland (vtable slot 10).
        if (_frameworkAppPrivate != 0 && _xamlIsland != 0)
        {
            var removeFn = (delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)_frameworkAppPrivate)[10];
            var hrRemove = removeFn(_frameworkAppPrivate, _xamlIsland);
            if (hrRemove < 0)
            {
                _logger?.LogWarning("副屏 XAML Island 移除失败 (HR={Hr})", SecondaryLockScreenNative.FormatHr(hrRemove));
            }
        }

        // 4. Release COM pointers.
        ReleaseCom(ref _appContent);
        ReleaseCom(ref _bridgeTyped);
        ReleaseCom(ref _bridgeInterop);
        ReleaseCom(ref _bridgeInspectable);
        ReleaseCom(ref _xamlIsland);
        ReleaseCom(ref _frameworkAppPrivate);

        // 5. Destroy host HWND.
        if (_hostHwnd != 0)
        {
            Instances.Remove(_hostHwnd);
            SecondaryLockScreenNative.DestroyWindow(_hostHwnd);
            _hostHwnd = 0;
        }

        _bridgeHwnd = 0;
    }

    public void Dispose() => Teardown();

    private bool FailStep(string deviceName, string step, int hr)
    {
        _logger?.LogWarning(
            "副屏 XAML Island 初始化失败 ({DeviceName}, Step={Step}, HR={Hr})；将回退至仅主屏显示。",
            deviceName,
            step,
            SecondaryLockScreenNative.FormatHr(hr));
        return false;
    }

    private static void ReleaseCom(ref nint ptr)
    {
        if (ptr != 0)
        {
            Marshal.Release(ptr);
            ptr = 0;
        }
    }

    private static void EnsureClassRegistered()
    {
        if (_hostClassAtom != 0)
        {
            return;
        }

        fixed (char* className = HostClassName)
        {
            var wc = new SecondaryLockScreenNative.WNDCLASSW
            {
                HInstance = ModuleHandle,
                LpfnWndProc = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint>)&OnHostWndProc,
                HCursor = SecondaryLockScreenNative.LoadCursorW(0, 32512),
                LpszClassName = className
            };
            _hostClassAtom = SecondaryLockScreenNative.RegisterClassW(&wc);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OnHostWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (Instances.TryGetValue(hwnd, out var self) && !self._tornDown)
            {
                switch (msg)
                {
                    case SecondaryLockScreenNative.WM_SIZE:
                        if (self._bridgeHwnd != 0
                            && SecondaryLockScreenNative.TryGetClientRect(hwnd, out var rc)
                            && rc.Right > 0 && rc.Bottom > 0)
                        {
                            SecondaryLockScreenNative.SetWindowPos(
                                self._bridgeHwnd,
                                0,
                                0,
                                0,
                                rc.Right,
                                rc.Bottom,
                                SecondaryLockScreenNative.SWP_NOZORDER | SecondaryLockScreenNative.SWP_NOACTIVATE);
                        }
                        break;

                    case SecondaryLockScreenNative.WM_DPICHANGED:
                    {
                        var newDpi = (uint)(((ulong)wParam >> 16) & 0xFFFF);
                        if (lParam != 0)
                        {
                            var suggested = *(SecondaryLockScreenNative.RECT*)lParam;
                            var width = suggested.Right - suggested.Left;
                            var height = suggested.Bottom - suggested.Top;
                            SecondaryLockScreenNative.SetWindowPos(
                                hwnd,
                                0,
                                suggested.Left,
                                suggested.Top,
                                width,
                                height,
                                SecondaryLockScreenNative.SWP_NOZORDER | SecondaryLockScreenNative.SWP_NOACTIVATE);

                            self.TrySetScaleFactor(Math.Max(newDpi, 96u) / 96.0f);
                            if (self._bridgeHwnd != 0 && width > 0 && height > 0)
                            {
                                SecondaryLockScreenNative.SetWindowPos(
                                    self._bridgeHwnd,
                                    0,
                                    0,
                                    0,
                                    width,
                                    height,
                                    SecondaryLockScreenNative.SWP_NOZORDER | SecondaryLockScreenNative.SWP_NOACTIVATE);
                            }
                        }

                        return 0;
                    }

                    case SecondaryLockScreenNative.WM_DISPLAYCHANGE:
                        self._onDisplayChange?.Invoke();
                        break;

                    case SecondaryLockScreenNative.WM_ACTIVATE:
                        if ((int)((ulong)wParam & 0xFFFF) != SecondaryLockScreenNative.WA_INACTIVE)
                        {
                            self.EnsureFocus();
                        }
                        break;

                    case SecondaryLockScreenNative.WM_SETFOCUS:
                        self.EnsureFocus();
                        break;
                }
            }

            return SecondaryLockScreenNative.DefWindowProcW(hwnd, msg, wParam, lParam);
        }
        catch
        {
            return 0;
        }
    }
}
