using System;
using System.Diagnostics;
using System.IO;
using System.Runtime;
using System.Runtime.CompilerServices;
using OhMyLockScreen.Services;
using Windows.Storage;

namespace OhMyLockScreen;

/// <summary>将冷启动多核 JIT Profile 缓存到应用本地缓存目录，加速后续冷启动编译。</summary>
internal static class StartupProfileOptimization
{
    internal const string CacheDirectoryName = "StartupProfiles";
    internal const string CommonProfileFileName = "startup.profile";
    internal const string LockScreenProfileFileName = "lockscreen.profile";
    internal const string EditorProfileFileName = "editor.profile";

    private static readonly object Sync = new();
    private static Action<string> _setProfileRoot = ProfileOptimization.SetProfileRoot;
    private static Action<string?> _startProfile = ProfileOptimization.StartProfile;
    private static string? _profileRoot;
    private static string? _activeProfile;
    private static bool _hasSwitchedLifetime;
    private static bool? _hasExistingLifetimeProfile;

    internal static bool? HasExistingLifetimeProfile
    {
        get
        {
            lock (Sync)
            {
                return _hasExistingLifetimeProfile;
            }
        }
    }

    // 在进入 Program.Main 与 XAML 初始化前尽早启用公共启动 Profile。
    [ModuleInitializer]
    internal static void InitializeEarly()
    {
        StartupTelemetry.MarkProcessModuleInitialized();
        StartCommonProfile();
    }

    internal static void StartCommonProfile()
    {
        lock (Sync)
        {
            if (_activeProfile is not null || _hasSwitchedLifetime)
            {
                return;
            }

            StartProfileCore(CommonProfileFileName);
        }
    }

    internal static void SwitchToLifetimeProfile(bool isLockScreen)
    {
        var profile = isLockScreen ? LockScreenProfileFileName : EditorProfileFileName;
        lock (Sync)
        {
            // 每个冷启动进程只切换一次生命周期 Profile，避免热激活覆盖冷启动记录。
            if (_hasSwitchedLifetime)
            {
                return;
            }

            _hasSwitchedLifetime = true;
            _hasExistingLifetimeProfile = StartProfileCore(profile);
            StartupTelemetry.SetJitProfileHit(_hasExistingLifetimeProfile);
        }
    }

    // 锁屏进程生命周期较短，挂起或退出前主动传入 null 以触发 CoreCLR 立即落盘。
    internal static void FlushProfile()
    {
        lock (Sync)
        {
            if (_profileRoot is null || _activeProfile is null)
            {
                return;
            }

            _activeProfile = null;
            try
            {
                _startProfile(null);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"刷新启动 JIT Profile 失败: {exception}");
            }
        }
    }

    internal static string? ResolveCacheDirectory()
    {
        try
        {
            var cacheRoot = ApplicationData.Current.LocalCacheFolder.Path;
            return string.IsNullOrWhiteSpace(cacheRoot)
                ? null
                : Path.Combine(cacheRoot, CacheDirectoryName);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"获取启动 JIT Profile 缓存目录失败: {exception}");
            return null;
        }
    }

    internal static void ResetForTesting(
        Action<string>? setProfileRoot = null,
        Action<string?>? startProfile = null)
    {
        lock (Sync)
        {
            _setProfileRoot = setProfileRoot ?? ProfileOptimization.SetProfileRoot;
            _startProfile = startProfile ?? ProfileOptimization.StartProfile;
            _profileRoot = null;
            _activeProfile = null;
            _hasSwitchedLifetime = false;
            _hasExistingLifetimeProfile = null;
        }
    }

    private static bool? StartProfileCore(string profileName)
    {
        try
        {
            var directory = _profileRoot ?? ResolveCacheDirectory();
            if (string.IsNullOrWhiteSpace(directory))
            {
                return null;
            }

            if (_profileRoot is null)
            {
                Directory.CreateDirectory(directory);
                _setProfileRoot(directory);
                _profileRoot = directory;
            }

            var existed = File.Exists(Path.Combine(directory, profileName));
            _startProfile(profileName);
            _activeProfile = profileName;
            return existed;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"启动 JIT Profile 缓存失败 ({profileName}): {exception}");
            return null;
        }
    }
}
