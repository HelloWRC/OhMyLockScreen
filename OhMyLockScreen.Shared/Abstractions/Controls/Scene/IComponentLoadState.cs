namespace OhMyLockScreen.Shared.Abstractions.Controls.Scene;

/// <summary>异步加载内容的场景组件可实现此接口，供组件入场和预览截图等待。</summary>
public interface IComponentLoadState
{
    /// <summary>
    /// 当前内容的加载任务。加载成功返回 true，失败、卸载或被新内容替换时返回 false。
    /// 同一次加载应返回同一个任务，读取属性不会触发加载。
    /// </summary>
    Task<bool> LoadCompletion { get; }

    /// <summary>内容加载成功后，为首帧绘制预留的额外时间。</summary>
    TimeSpan ScreenshotDelay => TimeSpan.Zero;
}
