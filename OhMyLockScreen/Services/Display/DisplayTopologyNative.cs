using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OhMyLockScreen.Models.Display;
using OhMyLockScreen.Services.LockScreenProvider;
using Windows.Win32;
using Windows.Win32.Graphics.Gdi;

namespace OhMyLockScreen.Services.Display;

/// <summary>通过 Win32 EnumDisplayMonitors 与 CCD (QueryDisplayConfig) 采集稳定显示器标识与拓扑。</summary>
internal static unsafe partial class DisplayTopologyNative
{
    private const uint MONITORINFOF_PRIMARY = 0x00000001;
    private const int MDT_EFFECTIVE_DPI = 0;

    private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    private const int ERROR_SUCCESS = 0;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    private const uint DISPLAYCONFIG_TARGET_EDID_IDS_VALID = 0x00000004;

    private const uint EDD_GET_DEVICE_INTERFACE_NAME = 0x00000001;
    private const uint DISPLAY_DEVICE_ACTIVE = 0x00000001;

    private sealed record CcdTargetMetadata(
        string DevicePath,
        string FriendlyName,
        ushort EdidManufacturerId,
        ushort EdidProductCodeId,
        string ConnectorSignature);

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFOEXW
    {
        public uint CbSize;
        public RECT RcMonitor;
        public RECT RcWork;
        public uint DwFlags;
        public fixed char SzDevice[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public DISPLAYCONFIG_RATIONAL RefreshRate;
        public uint ScanLineOrdering;
        public int TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO SourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO TargetInfo;
        public uint Flags;
    }

    // 64 bytes on both x86 and x64 (16-byte header + 48-byte union).
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint InfoType;
        public uint Id;
        public LUID AdapterId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint Type;
        public uint Size;
        public LUID AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER Header;
        public fixed char ViewGdiDeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufactureId;
        public ushort EdidProductCodeId;
        public uint ConnectorInstance;
        public fixed char MonitorFriendlyDeviceName[64];
        public fixed char MonitorDevicePath[128];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAY_DEVICEW
    {
        public uint Cb;
        public fixed char DeviceName[32];
        public fixed char DeviceString[128];
        public uint StateFlags;
        public fixed char DeviceID[128];
        public fixed char DeviceKey[128];
    }

    private sealed record RawMonitor(
        nint Handle,
        string DeviceName,
        bool IsPrimary,
        int Left,
        int Top,
        int Right,
        int Bottom,
        uint DpiX,
        uint DpiY);

    internal static double GetWindowRefreshRate(nint hwnd)
    {
        if (hwnd == 0)
        {
            hwnd = SecondaryLockScreenNative.GetCoreWindowHandle(Windows.UI.Xaml.Window.Current?.CoreWindow);
        }

        var monitor = SecondaryLockScreenNative.GetMonitorHandleForWindow(hwnd);
        MONITORINFOEXW info = default;
        info.CbSize = (uint)sizeof(MONITORINFOEXW);
        if (monitor == 0 || GetMonitorInfoW(monitor, &info) == 0)
        {
            return 0;
        }

        DEVMODEW mode = default;
        mode.dmSize = (ushort)sizeof(DEVMODEW);
        return PInvoke.EnumDisplaySettings(info.SzDevice, ENUM_DISPLAY_SETTINGS_MODE.ENUM_CURRENT_SETTINGS, &mode)
            && mode.dmDisplayFrequency > 1 ? mode.dmDisplayFrequency : 0;
    }

    internal static List<DisplayMonitorInfo> EnumerateMonitors(
        Func<string, string?>? resolveCachedSerial = null)
    {
        var rawMonitors = EnumerateRawMonitors();
        if (rawMonitors.Count == 0)
        {
            return [];
        }

        var ccdByGdiName = QueryCcdMetadataByGdiDeviceName();
        var usedIndices = new HashSet<int>();
        var parsedIndices = new int[rawMonitors.Count];

        for (var i = 0; i < rawMonitors.Count; i++)
        {
            if (TryParseGdiDisplayIndex(rawMonitors[i].DeviceName, out var parsed) && usedIndices.Add(parsed))
            {
                parsedIndices[i] = parsed;
            }
        }

        var nextFallbackIndex = 1;
        for (var i = 0; i < rawMonitors.Count; i++)
        {
            if (parsedIndices[i] > 0)
            {
                continue;
            }

            while (!usedIndices.Add(nextFallbackIndex))
            {
                nextFallbackIndex++;
            }

            parsedIndices[i] = nextFallbackIndex;
        }

        var result = new List<DisplayMonitorInfo>(rawMonitors.Count);
        for (var i = 0; i < rawMonitors.Count; i++)
        {
            var raw = rawMonitors[i];
            var displayIndex = parsedIndices[i];
            var width = Math.Max(0, raw.Right - raw.Left);
            var height = Math.Max(0, raw.Bottom - raw.Top);

            string devicePath = string.Empty;
            string friendlyName = string.Empty;
            ushort manufacturerId = 0;
            ushort productCodeId = 0;
            string? connectorSignature = null;

            if (ccdByGdiName.TryGetValue(raw.DeviceName, out var ccd))
            {
                devicePath = ccd.DevicePath;
                friendlyName = ccd.FriendlyName;
                manufacturerId = ccd.EdidManufacturerId;
                productCodeId = ccd.EdidProductCodeId;
                connectorSignature = ccd.ConnectorSignature;
            }
            else if (TryQueryEnumDisplayDeviceMetadata(raw.DeviceName, out var fallbackPath, out var fallbackName))
            {
                devicePath = fallbackPath;
                friendlyName = fallbackName;
            }

            var normalizedPath = MonitorIdentity.NormalizeDevicePath(devicePath);
            var edidSerial = !string.IsNullOrEmpty(normalizedPath)
                ? MonitorIdentity.NormalizeSerial(resolveCachedSerial?.Invoke(normalizedPath))
                : null;

            var identity = new MonitorIdentity
            {
                DevicePath = normalizedPath,
                EdidManufacturerId = manufacturerId,
                EdidProductCodeId = productCodeId,
                EdidSerialNumber = edidSerial,
                FriendlyName = friendlyName,
                ConnectorSignature = connectorSignature,
                FallbackDeviceName = raw.DeviceName,
                LastKnownWidth = width,
                LastKnownHeight = height
            };

            result.Add(new DisplayMonitorInfo(
                raw.Handle,
                raw.DeviceName,
                displayIndex,
                friendlyName,
                raw.IsPrimary,
                raw.Left,
                raw.Top,
                raw.Right,
                raw.Bottom,
                raw.DpiX,
                raw.DpiY,
                identity));
        }

        result.Sort(static (a, b) =>
        {
            var indexCompare = a.DisplayIndex.CompareTo(b.DisplayIndex);
            if (indexCompare != 0)
            {
                return indexCompare;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(a.DeviceName, b.DeviceName);
        });

        return result;
    }

    private static List<RawMonitor> EnumerateRawMonitors()
    {
        var list = new List<RawMonitor>();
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
            var list = (List<RawMonitor>)GCHandle.FromIntPtr(dwData).Target!;
            MONITORINFOEXW info = default;
            info.CbSize = (uint)sizeof(MONITORINFOEXW);
            if (GetMonitorInfoW(hMonitor, &info) != 0)
            {
                var deviceName = new string(info.SzDevice);
                uint dpiX = 96;
                uint dpiY = 96;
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

                list.Add(new RawMonitor(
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

    private static Dictionary<string, CcdTargetMetadata> QueryCcdMetadataByGdiDeviceName()
    {
        var map = new Dictionary<string, CcdTargetMetadata>(StringComparer.OrdinalIgnoreCase);

        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                uint pathCount = 0;
                uint modeCount = 0;
                var sizeStatus = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &pathCount, &modeCount);
                if (sizeStatus != ERROR_SUCCESS || pathCount == 0)
                {
                    return map;
                }

                var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
                var modes = new DISPLAYCONFIG_MODE_INFO[Math.Max(modeCount, 1u)];

                int queryStatus;
                fixed (DISPLAYCONFIG_PATH_INFO* pPaths = paths)
                fixed (DISPLAYCONFIG_MODE_INFO* pModes = modes)
                {
                    queryStatus = QueryDisplayConfig(
                        QDC_ONLY_ACTIVE_PATHS,
                        &pathCount,
                        pPaths,
                        &modeCount,
                        pModes,
                        null);
                }

                if (queryStatus == ERROR_INSUFFICIENT_BUFFER)
                {
                    continue;
                }

                if (queryStatus != ERROR_SUCCESS)
                {
                    return map;
                }

                for (var i = 0; i < pathCount; i++)
                {
                    var path = paths[i];
                    var sourceName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                    {
                        Header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                        {
                            Type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                            Size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME),
                            AdapterId = path.SourceInfo.AdapterId,
                            Id = path.SourceInfo.Id
                        }
                    };

                    if (DisplayConfigGetDeviceInfo(&sourceName.Header) != ERROR_SUCCESS)
                    {
                        continue;
                    }

                    var gdiName = new string(sourceName.ViewGdiDeviceName);
                    if (string.IsNullOrWhiteSpace(gdiName) || map.ContainsKey(gdiName))
                    {
                        continue;
                    }

                    var targetName = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                    {
                        Header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                        {
                            Type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                            Size = (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME),
                            AdapterId = path.TargetInfo.AdapterId,
                            Id = path.TargetInfo.Id
                        }
                    };

                    if (DisplayConfigGetDeviceInfo(&targetName.Header) != ERROR_SUCCESS)
                    {
                        continue;
                    }

                    var devicePath = new string(targetName.MonitorDevicePath).Trim();
                    var friendlyName = new string(targetName.MonitorFriendlyDeviceName).Trim();
                    var edidValid = (targetName.Flags & DISPLAYCONFIG_TARGET_EDID_IDS_VALID) != 0;
                    var manufacturerId = edidValid ? targetName.EdidManufactureId : (ushort)0;
                    var productCodeId = edidValid ? targetName.EdidProductCodeId : (ushort)0;
                    var connectorSignature = $"{targetName.OutputTechnology}:{targetName.ConnectorInstance}";

                    map[gdiName] = new CcdTargetMetadata(
                        devicePath,
                        friendlyName,
                        manufacturerId,
                        productCodeId,
                        connectorSignature);
                }

                return map;
            }
        }
        catch
        {
            // Fall back to EnumDisplayDevicesW / GDI name if CCD APIs are unavailable.
        }

        return map;
    }

    private static bool TryQueryEnumDisplayDeviceMetadata(
        string gdiDeviceName,
        out string devicePath,
        out string friendlyName)
    {
        devicePath = string.Empty;
        friendlyName = string.Empty;

        try
        {
            fixed (char* devicePtr = gdiDeviceName)
            {
                for (uint index = 0; index < 8; index++)
                {
                    DISPLAY_DEVICEW monitorDevice = default;
                    monitorDevice.Cb = (uint)sizeof(DISPLAY_DEVICEW);
                    if (EnumDisplayDevicesW(devicePtr, index, &monitorDevice, EDD_GET_DEVICE_INTERFACE_NAME) == 0)
                    {
                        break;
                    }

                    if ((monitorDevice.StateFlags & DISPLAY_DEVICE_ACTIVE) == 0 && index > 0)
                    {
                        continue;
                    }

                    var id = new string(monitorDevice.DeviceID).Trim();
                    var name = new string(monitorDevice.DeviceString).Trim();
                    if (!string.IsNullOrEmpty(id) || !string.IsNullOrEmpty(name))
                    {
                        devicePath = id;
                        friendlyName = name;
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Best-effort fallback.
        }

        return false;
    }

    private static bool TryParseGdiDisplayIndex(string deviceName, out int index)
    {
        index = 0;
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return false;
        }

        var end = deviceName.Length - 1;
        while (end >= 0 && !char.IsAsciiDigit(deviceName[end]))
        {
            end--;
        }

        if (end < 0)
        {
            return false;
        }

        var start = end;
        while (start > 0 && char.IsAsciiDigit(deviceName[start - 1]))
        {
            start--;
        }

        return int.TryParse(deviceName.AsSpan(start, end - start + 1), out index) && index > 0;
    }

    [LibraryImport("user32.dll")]
    private static partial int EnumDisplayMonitors(
        nint hdc,
        nint lprcClip,
        delegate* unmanaged[Stdcall]<nint, nint, RECT*, nint, int> lpfnEnum,
        nint dwData);

    [LibraryImport("user32.dll")]
    private static partial int GetMonitorInfoW(nint hMonitor, MONITORINFOEXW* lpmi);

    [LibraryImport("user32.dll")]
    private static partial int EnumDisplayDevicesW(
        char* lpDevice,
        uint iDevNum,
        DISPLAY_DEVICEW* lpDisplayDevice,
        uint dwFlags);

    [LibraryImport("user32.dll")]
    private static partial int GetDisplayConfigBufferSizes(
        uint flags,
        uint* numPathArrayElements,
        uint* numModeInfoArrayElements);

    [LibraryImport("user32.dll")]
    private static partial int QueryDisplayConfig(
        uint flags,
        uint* numPathArrayElements,
        DISPLAYCONFIG_PATH_INFO* pathArray,
        uint* numModeInfoArrayElements,
        DISPLAYCONFIG_MODE_INFO* modeInfoArray,
        uint* currentTopologyId);

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigGetDeviceInfo(DISPLAYCONFIG_DEVICE_INFO_HEADER* requestPacket);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint hmonitor, int dpiType, uint* dpiX, uint* dpiY);
}
