# 应用宿主、多视图与导航

## 宿主与多视图生命周期

- 应用结合 `Microsoft.Extensions.Hosting` 与 UWP 生命周期；重复激活与多视图共用同一个应用主机。
- 每个应用主机在启动时异步连接独立的 [FutariNo 服务宿主](lockscreen-and-futarino.md)。启动失败时各视图显示一次警告，其他功能可继续使用。
- 主包在模块初始化阶段启用多核 JIT 启动 Profile 缓存（`StartupProfileOptimization`，写入 `LocalCache/StartupProfiles/`）：先加载公共 `startup.profile`，冷启动首次识别视图角色后切换至 `lockscreen.profile` 或 `editor.profile`（避免热激活覆盖冷启动记录），并在挂起或正常退出时主动刷新落盘。
- 主包 `App` 同时承接开始菜单（桌面）激活与系统锁屏激活，按激活类型与当前窗口宿主识别锁屏视图。
- 锁屏窗口在正常退场前收到 `Window.Closed`，且没有其他活动或正在激活的视图时，主应用直接退出，不发送系统解锁请求，也不等待主机启动或停止。此保护从加载层开始生效，避免窗口丢失后进程仍在等待 UI 调度。单独的挂起、页面卸载和桌面窗口关闭不会触发该保护。
- 激活时先捕获目标窗口的 `Dispatcher`，异步初始化完成后显式切回该窗口的 UI 线程显示页面，不依赖 `SynchronizationContext`；若窗口已关闭或应用已退出则跳过显示。
- 锁屏生命周期冷启动时，主应用在窗口激活后立即展示透明的 `LockScreenLoadingOverlay`（窗口保持透明以无缝衔接 `LockAppHost` 原生锁屏背景，右下角显示默认大小白色 `ProgressRing` 配轻微径向渐变阴影遮罩，进出场均采用 167 ms Fluent 曲线动效），并在 UI 线程让出一次低优先级调度（`CoreDispatcherPriority.Low`）确保加载层先完成布局与提交，再在 UI 线程创建并启动应用主机（保证 `ISceneService.Initialize()` 与 `SceneSettings` 中的 XAML `Brush` 反序列化均位于 UI 线程，冷启动首次进入 `MainPage` 时跳过冗余 `Reload()`）；待 `MainPage` 导航就绪后继承当前不透明度无缝切换窗口内容，并保持场景透明与加载层直至场景布局及初始背景媒体就绪后再以低优先级调度淡出加载层并同步播放场景渐显进场动画；桌面视图不展示该加载层，直接在 UI 线程初始化主机。
- 桌面激活时显式关闭 `ExtendViewIntoTitleBar`，用于覆盖 UWP 跨启动持久化的标题栏扩展状态。
- 桌面会话窗口（根 `Frame` 及场景编辑器位于 `CaptureHost` 之上的背景层）按 `Settings.EnableMicaBackdrop`（默认开启）动态启用 WinUI 2 `BackdropMaterial`（Mica）背景，关闭时回退至 `{ThemeResource ApplicationPageBackgroundThemeBrush}`；锁屏会话视图始终禁用 Mica 并保持透明窗口背景。

## 导航结构与设置页

- 桌面首次使用引导（`OobePage`）由 `Settings.IsOobeCompleted` 控制，旧配置缺少该字段时也会进入引导。重复激活保留当前步骤，退出后未完成的引导从欢迎页重来。通用设置中的「重新开始」会重置完成状态。锁屏视图始终独立进入 `MainPage`。
- 完成或跳过引导后清空根 `Frame` 返回栈。选择开始编辑时新建场景并进入编辑器，空栈返回时保存并进入场景管理器。其余入口进入场景管理器（`SceneManagerPage`），按选择展开 Wallpaper Engine 导入抽屉或打开作品展示讨论区。以后桌面启动默认进入场景管理器。
- 引导期间的 `.omls` 文件激活仍按窗口排队。引导结束后优先在场景管理器串行确认导入，队列处理完毕（含取消）后再执行本次引导选择的操作，返回缓存页面时不会重复执行。
- 欢迎动画使用 CommunityToolkit UWP Lottie。重新从 Figma 导出时需为投影补齐取值为 0 的 `Shadow Only` 参数，否则解析器会拒绝整段动画。播放器不支持交集蒙版，屏幕渐变矩形需保留与蒙版一致的圆角。
- 彩蛋入口仅在关于页版权行累计点击十次后静默触发，系统返回时回到关于页。
- 应用设置页通过 `SettingsPageInfoAttribute` 与 `AddSettingsPage<T>` 注册，由 UWP `Frame` 实例化具有公开无参构造函数的 `SettingsPageBase` 子类。
- 设置页通过 `SettingsPageBase.OpenDrawer` / `CloseDrawer` 使用 `OhMyLockScreen.Shared` 中的 `DrawerHost`，每个设置窗口拥有独立抽屉。
- 系统标题栏返回键的优先级：先关闭当前窗口抽屉，再处理设置内容 `Frame`，最后返回根 `Frame`。

## 设置、日志与未处理异常

- 应用设置通过 `SettingsService` 统一管理，依靠 MVVM 属性变更通知自动持久化。JSON 先在同目录写入独立临时文件，刷新到磁盘后再替换。Windows 上即使读取方允许 `FileShare.Delete`，覆盖式移动也可能被拒绝。已有文件使用 `File.Replace` 并允许忽略元数据合并错误，在 UWP 的 `LocalState` 和 `TempState` 中使用默认合并策略可能返回 `0x80070057`。
- 现有主设置文件因占用或权限问题无法读取时，保留当前内存模型，暂停自动写入，显式保存返回读取错误。重新加载成功后恢复写入，避免挂起或退出时覆盖未读取的文件。
- 主应用各视图共享一份 `log.app-*.log`。FutariNo 服务宿主和独立编辑器恢复进程各自写入 `log.futarino-*.log`。两端通过 Core 的 `FileLoggerProvider` 写入同一包的 `LocalState/Logs`，沿用相同的坐标脱敏和日志等级策略。
- 每个进程启动时仅压缩本前缀下已关闭的日志，按原修改时间保留 30 天。旧版 `log-*.log` 及其归档由主应用维护。解锁延迟、MCP 队列等专用诊断文件仍在原路径。
- `App` 在构造阶段订阅 `Application.UnhandledException`：
  - 以 `Critical` 级别记录原异常与堆栈（主宿主尚未建立时在建立后补记）；
  - 将异常标记为已处理，并复用当前窗口的 Toast 宿主展示不可自动关闭的错误提示（Toast 宿主尚未建立时在窗口内容就绪后补显示）。
