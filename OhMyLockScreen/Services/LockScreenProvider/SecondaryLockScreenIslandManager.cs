using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Models.Display;
using OhMyLockScreen.Services.Display;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Views;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Services.LockScreenProvider;

/// <summary>管理锁屏期间已绑定场景的副屏 CXamlIslandRoot 宿主、场景同步与协同解锁生命周期。</summary>
internal sealed class SecondaryLockScreenIslandManager : IDisposable
{
    private const int BandPollIntervalMs = 25;
    private const int BandPollTimeoutMs = 2000;

    private readonly Window _primaryWindow;
    private readonly CoreDispatcher _dispatcher;
    private readonly ISceneService? _scenes;
    private readonly IDisplayTopologyService? _displayTopology;
    private readonly IMonitorSceneBindingService? _monitorBindings;
    private readonly Action _requestPrimaryDismissal;
    private readonly bool _waitForLockBand;
    private readonly bool _useDesktopPreviewWindowStyle;
    private readonly ILogger<SecondaryLockScreenIslandManager>? _logger;
    private readonly Dictionary<string, IslandEntry> _islands = new(StringComparer.OrdinalIgnoreCase);

    private nint _coreWindowHwnd;
    private volatile HostState _state;
    private bool _reconcilePending;

    private enum HostState
    {
        Created,
        Starting,
        Ready,
        Dismissing,
        Disposed
    }

    private sealed class IslandEntry
    {
        public required DisplayMonitorInfo Monitor { get; set; }
        public required Guid SceneId { get; set; }
        public required PrivateXamlIslandHost Host { get; init; }
        public required SecondaryLockScreenView View { get; init; }
    }

    internal SecondaryLockScreenIslandManager(
        Window primaryWindow,
        ISceneService? scenes,
        IDisplayTopologyService? displayTopology,
        IMonitorSceneBindingService? monitorBindings,
        Action requestPrimaryDismissal,
        bool waitForLockBand = true,
        bool useDesktopPreviewWindowStyle = false)
    {
        _primaryWindow = primaryWindow;
        _dispatcher = primaryWindow.Dispatcher;
        _scenes = scenes;
        _displayTopology = displayTopology;
        _monitorBindings = monitorBindings;
        _requestPrimaryDismissal = requestPrimaryDismissal;
        _waitForLockBand = waitForLockBand;
        _useDesktopPreviewWindowStyle = useDesktopPreviewWindowStyle;
        _logger = IAppHost.TryGetService<ILogger<SecondaryLockScreenIslandManager>>();
        _primaryWindow.Closed += OnPrimaryWindowClosed;
    }

    internal static DisplayMonitorInfo? TryResolveHostMonitor(
        Window? window,
        IReadOnlyList<DisplayMonitorInfo> monitors)
    {
        if (monitors.Count == 0)
        {
            return null;
        }

        var hwnd = SecondaryLockScreenNative.GetCoreWindowHandle(window?.CoreWindow);
        var monitorHandle = SecondaryLockScreenNative.GetMonitorHandleForWindow(hwnd);
        if (monitorHandle != 0)
        {
            foreach (var monitor in monitors)
            {
                if (monitor.Handle == monitorHandle)
                {
                    return monitor;
                }
            }
        }

        return monitors.FirstOrDefault(static m => m.IsPrimary) ?? monitors[0];
    }

    internal async Task StartAsync()
    {
        if (_state != HostState.Created)
        {
            return;
        }

        _state = HostState.Starting;
        try
        {
            _coreWindowHwnd = SecondaryLockScreenNative.GetCoreWindowHandle(_primaryWindow.CoreWindow);
            if (_coreWindowHwnd == 0)
            {
                return;
            }

            if (_waitForLockBand)
            {
                // Lock CoreWindow asynchronously transitions from band 1 to ZBID_LOCK (17) during activation;
                // wait before creating owned popups so they inherit band 17.
                var (_, currentBand) = SecondaryLockScreenNative.QueryBand(_coreWindowHwnd);
                var waitStart = Stopwatch.GetTimestamp();
                while (_state == HostState.Starting
                    && currentBand != SecondaryLockScreenNative.ZBID_LOCK
                    && Stopwatch.GetElapsedTime(waitStart).TotalMilliseconds < BandPollTimeoutMs)
                {
                    await Task.Delay(BandPollIntervalMs).ConfigureAwait(false);
                    if (_state != HostState.Starting) return;
                    (_, currentBand) = SecondaryLockScreenNative.QueryBand(_coreWindowHwnd);
                }

                if (_state != HostState.Starting)
                {
                    return;
                }

                if (currentBand != SecondaryLockScreenNative.ZBID_LOCK)
                {
                    _logger?.LogWarning("锁屏主窗口在 {TimeoutMs}ms 内未稳定到 ZBID_LOCK(17)（当前={Band}），跳过副屏托管。", BandPollTimeoutMs, currentBand);
                    return;
                }
            }

            void Activate()
            {
                // 仅在主窗口进入锁屏窗口段后允许保存和拓扑回调创建副屏窗口。
                if (_state != HostState.Starting) return;
                _state = HostState.Ready;
                ReconcileMonitorsOnUiThread();
            }

            if (_dispatcher.HasThreadAccess)
            {
                Activate();
            }
            else
            {
                await _dispatcher.RunAsync(CoreDispatcherPriority.Normal, Activate);
            }
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "初始化副屏锁屏宿主失败，已降级为仅主屏显示。");
        }
    }

    internal void ReloadActiveScene()
    {
        if (_state != HostState.Ready || _scenes == null)
        {
            return;
        }

        ReconcileMonitorsOnUiThread(forceReloadBoundScenes: true);
    }

    internal void ReloadSceneIfBound(Guid sceneId)
    {
        if (_state != HostState.Ready || _scenes == null || sceneId == Guid.Empty)
        {
            return;
        }

        // 上次读取失败的屏幕没有窗口，修复后也要重新匹配绑定。
        ReconcileMonitorsOnUiThread(savedSceneId: sceneId);
    }

    internal void BeginDismissalFromPrimary()
    {
        if (_state is HostState.Dismissing or HostState.Disposed)
        {
            return;
        }

        _state = HostState.Dismissing;
        foreach (var entry in _islands.Values)
        {
            entry.View.BeginDismissalFromPrimary();
        }
    }

    public void Dispose()
    {
        if (_state == HostState.Disposed)
        {
            return;
        }

        _state = HostState.Disposed;
        try
        {
            _primaryWindow.Closed -= OnPrimaryWindowClosed;
        }
        catch
        {
            // Ignore if window is already closed.
        }

        foreach (var entry in _islands.Values)
        {
            TeardownEntry(entry);
        }

        _islands.Clear();
    }

    internal void RefreshMonitors(IReadOnlyList<DisplayMonitorInfo> monitors) => ReconcileMonitorsOnUiThread(monitors);

    private void ReconcileMonitorsOnUiThread(IReadOnlyList<DisplayMonitorInfo>? monitors = null,
        bool forceReloadBoundScenes = false, Guid? savedSceneId = null)
    {
        if (_state != HostState.Ready)
        {
            return;
        }

        monitors ??= _displayTopology?.GetMonitors() ?? DisplayTopologyNative.EnumerateMonitors();
        if (monitors.Count <= 1 || _monitorBindings == null)
        {
            foreach (var entry in _islands.Values)
            {
                TeardownEntry(entry);
            }

            _islands.Clear();
            return;
        }

        var resolvedScenes = _monitorBindings.ResolveAllMonitorScenes(monitors);
        var hostMonitor = _useDesktopPreviewWindowStyle
            ? TryResolveHostMonitor(_primaryWindow, monitors)
            : null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var monitor in monitors)
        {
            if (_useDesktopPreviewWindowStyle)
            {
                if (hostMonitor != null
                    && string.Equals(monitor.DeviceName, hostMonitor.DeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }
            else if (monitor.IsPrimary)
            {
                continue;
            }

            if (!resolvedScenes.TryGetValue(monitor.DeviceName, out var targetSceneId)
                || targetSceneId is not { } sceneId
                || sceneId == Guid.Empty)
            {
                // By default, unbound secondary monitors do not display any scene.
                continue;
            }

            seen.Add(monitor.DeviceName);
            if (_islands.TryGetValue(monitor.DeviceName, out var existing))
            {
                existing.Monitor = monitor;
                var changed = existing.SceneId != sceneId;
                if (forceReloadBoundScenes || changed || savedSceneId == sceneId)
                {
                    var loaded = TryLoadScene(existing, sceneId, prepareEntrance: false);
                    if (changed && !loaded)
                    {
                        // 绑定已改变时不能继续展示上一场景的内容。
                        _islands.Remove(monitor.DeviceName);
                        TeardownEntry(existing);
                        continue;
                    }
                }

                existing.Host.UpdateBoundsAndDpi(monitor);
                continue;
            }

            if (savedSceneId == null || savedSceneId == sceneId)
            {
                CreateIslandForMonitor(monitor, sceneId);
            }
        }

        var removedKeys = _islands.Keys.Where(k => !seen.Contains(k)).ToList();
        foreach (var key in removedKeys)
        {
            var removed = _islands[key];
            _islands.Remove(key);
            TeardownEntry(removed);
        }
    }

    private void CreateIslandForMonitor(DisplayMonitorInfo monitor, Guid sceneId)
    {
        PrivateXamlIslandHost? host = null;
        SecondaryLockScreenView? view = null;

        try
        {
            host = new PrivateXamlIslandHost(onDisplayChange: ScheduleReconcile, logger: _logger);
            view = new SecondaryLockScreenView(
                onSecondaryInitiatedDismissal: OnSecondaryInitiatedDismissal,
                onPointerFocusRequested: () => host.EnsureFocus(),
                logger: _logger);

            if (!host.Create(_coreWindowHwnd, monitor, view, _useDesktopPreviewWindowStyle))
            {
                view.DetachForTeardown();
                return;
            }

            view.FrameRateIndicator.HostWindow = host.HostWindow;
            var entry = new IslandEntry
            {
                Monitor = monitor,
                SceneId = sceneId,
                Host = host,
                View = view
            };
            if (TryLoadScene(entry, sceneId, prepareEntrance: true))
            {
                _islands[monitor.DeviceName] = entry;
            }
            else
            {
                TeardownEntry(entry);
            }
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "为副屏 {DeviceName} 创建锁屏岛失败，已跳过该显示器。", monitor.DeviceName);
            try
            {
                view?.DetachForTeardown();
                host?.Teardown();
            }
            catch
            {
                // Best-effort cleanup on partial failure.
            }
        }
    }

    private bool TryLoadScene(IslandEntry entry, Guid sceneId, bool prepareEntrance)
    {
        if (_scenes == null || sceneId == Guid.Empty)
        {
            return false;
        }

        try
        {
            // SceneService.Load(Guid) deserializes an independent SceneSettings instance on the UI thread
            // so primary and secondary views never share mutable models or XAML DependencyObjects.
            var scene = _scenes.Load(sceneId);
            entry.View.LoadScene(scene, _dispatcher, prepareEntrance);
            entry.SceneId = sceneId;
            return true;
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "无法为副屏 {DeviceName} 加载绑定场景 {SceneId}。", entry.Monitor.DeviceName, sceneId);
            return false;
        }
    }

    private void TeardownEntry(IslandEntry entry)
    {
        try
        {
            entry.View.DetachForTeardown();
        }
        catch (Exception exception)
        {
            _logger?.LogDebug(exception, "副屏视图清理失败 ({DeviceName})", entry.Monitor.DeviceName);
        }

        try
        {
            entry.Host.Teardown();
        }
        catch (Exception exception)
        {
            _logger?.LogDebug(exception, "副屏宿主销毁失败 ({DeviceName})", entry.Monitor.DeviceName);
        }
    }

    private void OnSecondaryInitiatedDismissal()
    {
        if (_state != HostState.Ready)
        {
            return;
        }

        _requestPrimaryDismissal();
    }

    private void ScheduleReconcile()
    {
        if (_state != HostState.Ready || _reconcilePending)
        {
            return;
        }

        _reconcilePending = true;
        _ = _dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            _reconcilePending = false;
            if (_state == HostState.Ready)
            {
                _displayTopology?.Refresh();
                ReconcileMonitorsOnUiThread();
            }
        });
    }

    private void OnPrimaryWindowClosed(object sender, CoreWindowEventArgs args) => Dispose();
}
