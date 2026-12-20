namespace OhMyLockScreen.Core.Models.Plugins;

public enum FutariNoPluginStatus
{
    Unavailable,
    NotRequested,
    DesktopRequired,
    Deferred,
    Denied,
    PendingRestart,
    Allowed,
    Loaded,
    RevokedPendingRestart,
    Failed
}
