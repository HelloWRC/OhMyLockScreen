using OhMyLockScreen.Models.Display;

namespace OhMyLockScreen.Services.Display;

/// <summary>提供当前活动显示器拓扑快照及热插拔变更通知。</summary>
public interface IDisplayTopologyService
{
    IReadOnlyList<DisplayMonitorInfo> GetMonitors();

    /// <summary>主动刷新显示拓扑，在显示器集合、主屏或几何布局变化时触发 <see cref="TopologyChanged"/>。</summary>
    void Refresh();

    event EventHandler? TopologyChanged;
}
