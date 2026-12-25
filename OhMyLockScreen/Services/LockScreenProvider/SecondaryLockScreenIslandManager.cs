using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Views;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Services.LockScreenProvider;

/// <summary>管理锁屏期间副屏 CXamlIslandRoot 宿主、场景同步与协同解锁生命周期。</summary>
internal sealed class SecondaryLockScreenIslandManager : IDisposable
{
    private const int BandPollIntervalMs = 25;
    private const int BandPollTimeoutMs = 2000;

    private readonly Window _primaryWindow;
    private readonly CoreDispatcher _dispatcher;
    private readonly ISceneService? _scenes;
    private readonly Action _requestPrimaryDismissal;
    private readonly ILogger<SecondaryLockScreenIslandManager>? _logger;
    private readonly Dictionary<string, IslandEntry> _islands = new(StringComparer.OrdinalIgnoreCase);

    private nint _coreWindowHwnd;
    private bool _started;
    private bool _disposed;
    private bool _reconcilePending;

    private sealed class IslandEntry
    {
        public required MonitorSnapshot Monitor { get; set; }
        public required PrivateXamlIslandHost Host { get; init; }
        public required SecondaryLockScreenView View { get; init; }
    }

    internal SecondaryLockScreenIslandManager(
        Window primaryWindow,
        ISceneService? scenes,
        Action requestPrimaryDismissal)
    {
        _primaryWindow = primaryWindow;
        _dispatcher = primaryWindow.Dispatcher;
        _scenes = scenes;
        _requestPrimaryDismissal = requestPrimaryDismissal;
        _logger = IAppHost.TryGetService<ILogger<SecondaryLockScreenIslandManager>>();
        _primaryWindow.Closed += OnPrimaryWindowClosed;
    }

    internal async Task StartAsync()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        try
        {
            _coreWindowHwnd = SecondaryLockScreenNative.GetCoreWindowHandle(_primaryWindow.CoreWindow);
            if (_coreWindowHwnd == 0)
            {
                return;
            }

            // Lock CoreWindow asynchronously transitions from band 1 to ZBID_LOCK (17) during activation;
            // wait before creating owned popups so they inherit band 17.
            var (_, currentBand) = SecondaryLockScreenNative.QueryBand(_coreWindowHwnd);
            var waitStart = Stopwatch.GetTimestamp();
            while (!_disposed
                && currentBand != SecondaryLockScreenNative.ZBID_LOCK
                && Stopwatch.GetElapsedTime(waitStart).TotalMilliseconds < BandPollTimeoutMs)
            {
                await Task.Delay(BandPollIntervalMs).ConfigureAwait(false);
                (_, currentBand) = SecondaryLockScreenNative.QueryBand(_coreWindowHwnd);
            }

            if (_disposed)
            {
                return;
            }

            if (currentBand != SecondaryLockScreenNative.ZBID_LOCK)
            {
                _logger?.LogWarning("锁屏主窗口在 {TimeoutMs}ms 内未稳定到 ZBID_LOCK(17)（当前={Band}），跳过副屏托管。", BandPollTimeoutMs, currentBand);
                return;
            }

            if (_dispatcher.HasThreadAccess)
            {
                ReconcileMonitorsOnUiThread();
            }
            else
            {
                await _dispatcher.RunAsync(CoreDispatcherPriority.Normal, ReconcileMonitorsOnUiThread);
            }
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "初始化副屏锁屏宿主失败，已降级为仅主屏显示。");
        }
    }

    internal void ReloadActiveScene()
    {
        if (_disposed || _scenes == null || _islands.Count == 0)
        {
            return;
        }

        foreach (var entry in _islands.Values)
        {
            LoadFreshSceneIntoEntry(entry, prepareEntrance: false);
        }
    }

    internal void BeginDismissalFromPrimary()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var entry in _islands.Values)
        {
            entry.View.BeginDismissalFromPrimary();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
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

    private void ReconcileMonitorsOnUiThread()
    {
        if (_disposed)
        {
            return;
        }

        var secondaryMonitors = SecondaryLockScreenNative.EnumerateMonitors()
            .Where(m => !m.IsPrimary)
            .ToList();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var monitor in secondaryMonitors)
        {
            seen.Add(monitor.DeviceName);
            if (_islands.TryGetValue(monitor.DeviceName, out var existing))
            {
                existing.Monitor = monitor;
                existing.Host.UpdateBoundsAndDpi(monitor);
                continue;
            }

            CreateIslandForMonitor(monitor);
        }

        var removedKeys = _islands.Keys.Where(k => !seen.Contains(k)).ToList();
        foreach (var key in removedKeys)
        {
            var removed = _islands[key];
            _islands.Remove(key);
            TeardownEntry(removed);
        }
    }

    private void CreateIslandForMonitor(MonitorSnapshot monitor)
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

            if (!host.Create(_coreWindowHwnd, monitor, view))
            {
                view.DetachForTeardown();
                return;
            }

            var entry = new IslandEntry
            {
                Monitor = monitor,
                Host = host,
                View = view
            };
            _islands[monitor.DeviceName] = entry;
            LoadFreshSceneIntoEntry(entry, prepareEntrance: true);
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

    private void LoadFreshSceneIntoEntry(IslandEntry entry, bool prepareEntrance)
    {
        if (_scenes == null)
        {
            return;
        }

        try
        {
            // SceneService.Load(Guid) deserializes an independent SceneSettings instance on the UI thread
            // so primary and secondary views never share mutable models or XAML DependencyObjects.
            var scene = _scenes.Load(_scenes.ActiveSceneId);
            entry.View.LoadScene(scene, _dispatcher, prepareEntrance);
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "无法为副屏 {DeviceName} 加载当前锁屏场景。", entry.Monitor.DeviceName);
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
        if (_disposed)
        {
            return;
        }

        _requestPrimaryDismissal();
    }

    private void ScheduleReconcile()
    {
        if (_disposed || _reconcilePending)
        {
            return;
        }

        _reconcilePending = true;
        _ = _dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            _reconcilePending = false;
            if (!_disposed)
            {
                ReconcileMonitorsOnUiThread();
            }
        });
    }

    private void OnPrimaryWindowClosed(object sender, CoreWindowEventArgs args) => Dispose();
}
