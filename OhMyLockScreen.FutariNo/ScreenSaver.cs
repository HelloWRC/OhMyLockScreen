using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OhMyLockScreen.FutariNo.Helpers.Security;
using Windows.ApplicationModel;
using Windows.Storage;

namespace OhMyLockScreen.FutariNo;

internal static partial class ScreenSaver
{
    private const string Alias = "omls-screensaver.exe";
    private const string LauncherName = "OhMyLockScreen.scr";

    internal static unsafe string? Install()
    {
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrEmpty(local) || !Path.IsPathFullyQualified(local))
            return "无法定位当前用户的应用执行别名。";
        if (!File.Exists(Path.Combine(local, "Microsoft", "WindowsApps", Alias)))
            return $"请在 Windows 的“应用执行别名”中启用 {Alias} 后重试。";

        var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, LauncherName);
        try
        {
            InstallLauncher(Path.Combine(AppContext.BaseDirectory, LauncherName), path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "无法安装屏保启动器。请关闭屏幕保护程序设置窗口并重试。";
        }

        // InstallScreenSaver 会将引号原样写入屏保路径，导致空闲启动失败。
        if (path.Any(char.IsWhiteSpace))
        {
            const int capacity = 260;
            char* buffer = stackalloc char[capacity];
            var length = GetShortPathNameW(path, buffer, capacity);
            if (length is 0 or >= capacity)
                return "Windows 无法获取屏幕保护程序的短路径。";
            path = new string(buffer);
            if (path.Any(char.IsWhiteSpace))
                return "Windows 无法为屏幕保护程序生成不含空格的短路径。";
        }

        using var installer = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "rundll32.exe"),
            WorkingDirectory = Environment.SystemDirectory,
            Arguments = $"desk.cpl,InstallScreenSaver {path}",
            UseShellExecute = false
        });
        return installer == null ? "无法打开 Windows 屏幕保护程序设置。" : null;
    }

    private static void InstallLauncher(string source, string destination)
    {
        // 已打开的控制面板可能仍在运行 /p，避免覆盖相同的启动器。
        var launcher = File.ReadAllBytes(source);
        if (File.Exists(destination) && new FileInfo(destination).Length == launcher.Length &&
            File.ReadAllBytes(destination).AsSpan().SequenceEqual(launcher))
            return;

        var temporary = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(launcher);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        var mode = args.Length == 0 ? "/c" : args[0].ToLowerInvariant();
        if (mode.Length < 2 || mode[0] is not ('/' or '-')) return 2;
        try
        {
            var package = Package.Current;
            if (mode[1] == 'c' && (mode.Length == 2 || mode[2] == ':'))
            {
                var entries = await package.GetAppListEntriesAsync();
                return await entries.Single().LaunchAsync() ? 0 : 1;
            }

            nint parent = 0;
            if (mode[1] == 'p')
            {
                var handle = args.Length switch
                {
                    1 when mode.Length > 3 && mode[2] == ':' => mode[3..],
                    2 when mode.Length == 2 => args[1],
                    _ => null
                };
                if (!nint.TryParse(handle, out parent) || parent == 0 || IsWindow(parent) == 0) return 2;
            }
            else if (mode[1..] != "s" || args.Length != 1) return 2;

            using var child = PackageProcess.StartScreenSaver(package.Id.FamilyName, parent);
            try
            {
                PackageProcess.StartServiceHost();
            }
            catch (Exception error)
            {
                Trace.TraceWarning("屏保系统服务启动失败：{0}", error);
            }
            if (parent != 0 && !AttachPreview(child, parent)) return 1;

            // 屏保启动器等待别名进程退出，必须让它与桌面场景同寿命。
            return WaitForSingleObject(child, uint.MaxValue) == 0 && GetExitCodeProcess(child, out var code) != 0
                ? code : 1;
        }
        catch (Exception error)
        {
            Trace.TraceError("屏保启动失败：{0}", error);
            return 1;
        }
    }

    private static bool AttachPreview(SafeProcessHandle process, nint parent)
    {
        const uint waitTimeout = 258;
        var pid = GetProcessId(process);
        var started = Environment.TickCount64;
        while (Environment.TickCount64 - started < 15000 && WaitForSingleObject(process, 40) == waitTimeout)
        {
            if (IsWindow(parent) == 0) return false;
            nint window = 0;
            while ((window = FindWindowExW(0, window, "OhMyLockScreen.SceneWindow", 0)) != 0)
            {
                if (GetWindowThreadProcessId(window, out var owner) == 0 || owner != pid) continue;
                const int style = -16;
                const uint child = 0x40000000, clipChildren = 0x02000000;
                if (SetWindowLongW(window, style, child | clipChildren) == 0) return false;
                return SetParent(window, parent) != 0;
            }
        }
        return false;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetProcessId(SafeProcessHandle process);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint parent, nint after, string name, nint title);
    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint pid);
    [LibraryImport("user32.dll")]
    private static partial uint SetWindowLongW(nint window, int index, uint value);
    [LibraryImport("user32.dll")]
    private static partial nint SetParent(nint child, nint parent);
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint GetShortPathNameW(string path, char* buffer, uint capacity);
    [LibraryImport("user32.dll")]
    private static partial int IsWindow(nint window);
    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(SafeProcessHandle process, uint timeout);
    [LibraryImport("kernel32.dll")]
    private static partial int GetExitCodeProcess(SafeProcessHandle process, out int code);
}
