# 激活锁屏

## Windows 10 或应用版本 <= 0.2.6.0

1. 在首次引导或「应用设置」→「通用」→「替换系统锁屏」中点击「下载 LockScreenSwitcher」，也可以直接打开 [LockScreenSwitcher 发布页](https://github.com/HelloWRC/LockScreenSwitcher/releases/latest)。
2. 下载并运行 `LockScreenSwitcher.exe`，在「锁屏提供方」中选择「OhMyLockScreen」，点击「确认」。
3. 返回 OhMyLockScreen 后，应用会重新检查锁屏提供方。按 Win + L 查看锁屏效果。

要恢复系统锁屏，请再次运行 LockScreenSwitcher，选择「Windows 默认锁屏」并确认。

## Windows 11 及以上，且应用版本 >= 0.2.7.0

首次使用时，点击「设置为锁屏应用」即可启用 OhMyLockScreen。跳过引导后，也可以在「应用设置」→「通用」中打开「替换系统锁屏」。按 Win + L 查看锁屏效果。

如果开关不可用，请查看旁边的警告。系统需要启用用户账户控制（UAC），使用内置 Administrator 账户时还需要启用管理员批准模式。若提示当前会话仍未启用令牌筛选，请重启系统后重试。

要恢复 Windows 默认锁屏，请关闭「替换系统锁屏」。即使当前环境不再满足启用条件，仍可关闭。

如果切换后提示重启资源管理器，锁屏设置已经保存。重启资源管理器时，桌面和任务栏会短暂消失，已打开的文件夹窗口可能会关闭。也可以选择「暂不重启」，稍后注销或重启系统。
