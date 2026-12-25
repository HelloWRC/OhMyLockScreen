using OhMyLockScreen.Models.Display;

namespace OhMyLockScreen.Services.Display;

/// <summary>管理多显示器模式判定、稳定显示器-场景绑定解析及命名配置方案持久化。</summary>
public interface IMonitorSceneBindingService
{
    bool IsMultiMonitorMode { get; }

    IReadOnlyList<DisplayMonitorInfo> GetMonitors();

    /// <summary>是否需要启动副屏托管（存在多显示器且至少有一条非空副屏场景绑定，或存在可能热插拔的非空绑定）。</summary>
    bool HasAnyConfiguredSecondaryBinding(IReadOnlyList<DisplayMonitorInfo>? monitors = null);

    /// <summary>解析当前主显示器应显示的锁屏场景 ID（单屏或未绑定时回退至 ActiveSceneId）。</summary>
    Guid ResolvePrimarySceneId(IReadOnlyList<DisplayMonitorInfo>? monitors = null);

    /// <summary>解析指定显示器应显示的锁屏场景 ID；副显示器未绑定时返回 null。</summary>
    Guid? ResolveSceneId(DisplayMonitorInfo monitor, IReadOnlyList<DisplayMonitorInfo>? monitors = null);

    /// <summary>一次性解析所有已连接显示器的场景映射（键为 DisplayMonitorInfo.DeviceName）。</summary>
    IReadOnlyDictionary<string, Guid?> ResolveAllMonitorScenes(IReadOnlyList<DisplayMonitorInfo>? monitors = null);

    void SetMonitorScene(DisplayMonitorInfo monitor, Guid sceneId);

    void ClearMonitorScene(DisplayMonitorInfo monitor);

    void RemoveBindingsForScene(Guid sceneId);

    IReadOnlyList<MonitorBindingProfile> GetProfiles();

    MonitorBindingProfile SaveProfile(string name, Guid? overwriteProfileId = null);

    MonitorProfileLoadResult LoadProfile(Guid profileId);

    void DeleteProfile(Guid profileId);

    event EventHandler? BindingsChanged;
    event EventHandler? ProfilesChanged;
}
