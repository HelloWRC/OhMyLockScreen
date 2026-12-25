using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Models.Display;
using Windows.Devices.Display;
using Windows.Devices.Enumeration;

namespace OhMyLockScreen.Services.Display;

/// <summary>基于 Win32 CCD 与 UWP DisplayMonitor 热插拔监听的实时显示器拓扑服务。</summary>
public sealed class WindowsDisplayTopologyService : IDisplayTopologyService, IDisposable
{
    private const int DebounceMs = 250;

    private readonly object _sync = new();
    private readonly ILogger<WindowsDisplayTopologyService>? _logger;
    private readonly ConcurrentDictionary<string, string?> _edidSerialCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _edidQueryInFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _debounceTimer;

    private DeviceWatcher? _watcher;
    private IReadOnlyList<DisplayMonitorInfo> _lastSnapshot = [];
    private string _lastSignature = string.Empty;
    private bool _disposed;

    public event EventHandler? TopologyChanged;

    public WindowsDisplayTopologyService(ILogger<WindowsDisplayTopologyService>? logger = null)
    {
        _logger = logger;
        _debounceTimer = new Timer(_ => Refresh(), null, Timeout.Infinite, Timeout.Infinite);
        StartWatcher();
    }

    public IReadOnlyList<DisplayMonitorInfo> GetMonitors()
    {
        var monitors = DisplayTopologyNative.EnumerateMonitors(ResolveCachedSerial);
        var signature = BuildTopologySignature(monitors);
        lock (_sync)
        {
            _lastSnapshot = monitors;
            _lastSignature = signature;
        }

        QueueMissingEdidSerialReads(monitors);
        return monitors;
    }

    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        var monitors = DisplayTopologyNative.EnumerateMonitors(ResolveCachedSerial);
        var signature = BuildTopologySignature(monitors);
        var changed = false;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            if (!string.Equals(_lastSignature, signature, StringComparison.Ordinal))
            {
                _lastSnapshot = monitors;
                _lastSignature = signature;
                changed = true;
            }
        }

        QueueMissingEdidSerialReads(monitors);

        if (changed)
        {
            TopologyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _debounceTimer.Dispose();
        if (_watcher != null)
        {
            try
            {
                _watcher.Added -= OnWatcherChanged;
                _watcher.Removed -= OnWatcherRemoved;
                _watcher.Updated -= OnWatcherUpdated;
                if (_watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                {
                    _watcher.Stop();
                }
            }
            catch
            {
                // Ignore watcher teardown errors on shutdown.
            }

            _watcher = null;
        }
    }

    private void StartWatcher()
    {
        try
        {
            var selector = DisplayMonitor.GetDeviceSelector();
            var watcher = DeviceInformation.CreateWatcher(selector);
            watcher.Added += OnWatcherChanged;
            watcher.Removed += OnWatcherRemoved;
            watcher.Updated += OnWatcherUpdated;
            watcher.Start();
            _watcher = watcher;
        }
        catch (Exception exception)
        {
            _logger?.LogDebug(exception, "启动显示器热插拔监听器失败，将改由窗口激活与系统消息刷新拓扑。");
        }
    }

    private void OnWatcherChanged(DeviceWatcher sender, DeviceInformation args) => ScheduleDebouncedRefresh();
    private void OnWatcherRemoved(DeviceWatcher sender, DeviceInformationUpdate args) => ScheduleDebouncedRefresh();
    private void OnWatcherUpdated(DeviceWatcher sender, DeviceInformationUpdate args) => ScheduleDebouncedRefresh();

    private void ScheduleDebouncedRefresh()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _debounceTimer.Change(DebounceMs, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private string? ResolveCachedSerial(string normalizedDevicePath) =>
        _edidSerialCache.TryGetValue(normalizedDevicePath, out var serial) ? serial : null;

    private void QueueMissingEdidSerialReads(IReadOnlyList<DisplayMonitorInfo> monitors)
    {
        if (_disposed)
        {
            return;
        }

        foreach (var monitor in monitors)
        {
            var path = monitor.Identity.DevicePath;
            if (string.IsNullOrEmpty(path)
                || _edidSerialCache.ContainsKey(path)
                || !_edidQueryInFlight.TryAdd(path, 0))
            {
                continue;
            }

            _ = ReadEdidSerialAsync(path);
        }
    }

    private async Task ReadEdidSerialAsync(string normalizedDevicePath)
    {
        try
        {
            var displayMonitor = await DisplayMonitor.FromInterfaceIdAsync(normalizedDevicePath);
            string? serial = null;
            if (displayMonitor != null)
            {
                var edid = displayMonitor.GetDescriptor(DisplayMonitorDescriptorKind.Edid);
                if (edid is { Length: >= 128 })
                {
                    serial = MonitorIdentityMatcher.ParseEdidSerialNumber(edid);
                }
            }

            _edidSerialCache[normalizedDevicePath] = serial;
            if (!string.IsNullOrEmpty(serial) && !_disposed)
            {
                Refresh();
            }
        }
        catch (Exception exception)
        {
            // Cache null so we don't repeatedly query unsupported/virtual displays.
            _edidSerialCache[normalizedDevicePath] = null;
            _logger?.LogDebug(exception, "读取显示器 EDID 序列号失败 ({DevicePath})", normalizedDevicePath);
        }
        finally
        {
            _edidQueryInFlight.TryRemove(normalizedDevicePath, out _);
        }
    }

    private static string BuildTopologySignature(IReadOnlyList<DisplayMonitorInfo> monitors)
    {
        if (monitors.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(
            "|",
            monitors.Select(static m =>
                $"{m.DisplayIndex}:{m.DeviceName}:{m.IsPrimary}:{m.Left},{m.Top},{m.Right},{m.Bottom}:{m.DpiX}x{m.DpiY}:{m.Identity.DevicePath}:{m.Identity.EdidSerialNumber}:{m.FriendlyName}"));
    }
}
