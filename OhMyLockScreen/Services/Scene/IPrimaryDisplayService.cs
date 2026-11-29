namespace OhMyLockScreen.Services.Scene;

/// <summary>提供主屏幕逻辑分辨率查询能力。</summary>
public interface IPrimaryDisplayService
{
    (int Width, int Height) GetPrimaryLogicalResolution();
}
