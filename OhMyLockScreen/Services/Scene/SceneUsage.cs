namespace OhMyLockScreen.Services.Scene;

// 锁文件独立于场景目录和可替换的 scene.json，崩溃时由系统释放文件句柄。
internal static class SceneUsage
{
    internal static FileStream Acquire(string scenesPath, Guid sceneId, bool deleting = false)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(sceneId, Guid.Empty);
        var directory = Directory.CreateDirectory(Path.Combine(scenesPath, "..", "SceneUsage"));
        var path = Path.Combine(directory.FullName, $"{sceneId:N}.lock");
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read,
                deleting ? FileShare.None : FileShare.Read);
        }
        catch (IOException e) when (deleting && (e.HResult & 0xffff) is 32 or 33)
        {
            throw new InvalidOperationException("请先关闭正在展示此场景的桌面窗口，或切换到其他场景。", e);
        }
    }
}
