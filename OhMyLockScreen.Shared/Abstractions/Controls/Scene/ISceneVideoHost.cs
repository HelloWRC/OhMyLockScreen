using OhMyLockScreen.VideoSurface;

namespace OhMyLockScreen.Shared.Abstractions.Controls.Scene;

/// <summary>为场景内的视频组件提供背景时钟同步、空闲暂停与离屏截图协同状态。</summary>
public interface ISceneVideoHost
{
    VideoPlaybackClock BackgroundVideoClock { get; }
    bool IsBackgroundVideoActive { get; }
    bool IsVideoIdle { get; }
    bool IsDismissing { get; }
    bool SkipVideoPlayback { get; }

    event EventHandler? BackgroundVideoStateChanged;
    event EventHandler? VideoIdleChanged;
    event EventHandler? DismissalStarted;

    void ReportSoftwareRendering(object source, bool isSoftwareRendering);
}
