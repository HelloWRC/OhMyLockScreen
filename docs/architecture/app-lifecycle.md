# 应用宿主、多视图与导航

## 宿主与多视图生命周期

- 应用结合 `Microsoft.Extensions.Hosting` 与 UWP 生命周期；重复激活与多视图共用同一个应用主机。
- 主包在模块初始化阶段启用多核 JIT 启动 Profile 缓存（`StartupProfileOptimization`，写入 `LocalCache/StartupProfiles/`）：先加载公共 `startup.profile`，冷启动首次识别视图角色后切换至 `lockscreen.profile` 或 `editor.profile`（避免热激活覆盖冷启动记录），并在挂起或退出时主动刷新落盘。
- 主包 `App` 同时承接开始菜单（桌面）激活与系统锁屏激活，按激活类型与当前窗口宿主识别锁屏视图。
- 激活时先捕获目标窗口的 `Dispatcher`，异步初始化完成后显式切回该窗口的 UI 线程显示页面，不依赖 `SynchronizationContext`；若窗口已关闭或应用已退出则跳过显示。
- 锁屏生命周期冷启动时，主应用在窗口激活后立即展示透明的 `LockScreenLoadingOverlay`（右下角默认大小白色 `ProgressRing` 配轻微径向渐变阴影遮罩，进出场均采用 167 ms Fluent 曲线动效），并在 UI 线程让出一次低优先级调度（`CoreDispatcherPriority.Low`）确保加载层先完成布局与提交，再在 UI 线程创建并启动应用主机（保证 `ISceneService.Initialize()` 与 `SceneSettings` 中的 XAML `Brush` 反序列化均位于 UI 线程，冷启动首次进入 `MainPage` 时跳过冗余 `Reload()`）；待 `MainPage` 导航就绪后继承当前不透明度无缝切换窗口内容，并保持加载层直至场景常规优先级布局渲染完成后再以低优先级调度淡出隐藏；桌面视图不展示该加载层，直接在 UI 线程初始化主机。
- 桌面激活时显式关闭 `ExtendViewIntoTitleBar`，用于覆盖 UWP 跨启动持久化的标题栏扩展状态。
- 桌面会话窗口（根 `Frame` 及场景编辑器位于 `CaptureHost` 之上的背景层）按 `Settings.EnableMicaBackdrop`（默认开启）动态启用 WinUI 2 `BackdropMaterial`（Mica）背景，关闭时回退至 `{ThemeResource ApplicationPageBackgroundThemeBrush}`；锁屏会话视图始终禁用 Mica 并保持透明窗口背景。

## 导航结构与设置页

- 桌面启动进入场景管理器（`SceneManagerPage`），通过根 `Frame` 导航至场景编辑器、全屏预览页（`ScenePreviewPage`）、应用设置页与彩蛋页。
- 彩蛋入口仅在关于页版权行累计点击十次后静默触发，系统返回时回到关于页。
- 应用设置页通过 `SettingsPageInfoAttribute` 与 `AddSettingsPage<T>` 注册，由 UWP `Frame` 实例化具有公开无参构造函数的 `SettingsPageBase` 子类。
- 设置页通过 `SettingsPageBase.OpenDrawer` / `CloseDrawer` 使用 `OhMyLockScreen.Shared` 中的 `DrawerHost`，每个设置窗口拥有独立抽屉。
- 系统标题栏返回键的优先级：先关闭当前窗口抽屉，再处理设置内容 `Frame`，最后返回根 `Frame`。

## 设置、日志与未处理异常

- 应用设置通过 `SettingsService` 统一管理，依靠 MVVM 属性变更通知自动持久化。
- 主宿主的各视图共享同一份本地磁盘日志；日志归档仅管理 `LocalState/Logs` 中本写入器产生的文件，不触碰 `NativeHost` 的专用诊断文件。
- `App` 在构造阶段订阅 `Application.UnhandledException`：
  - 以 `Critical` 级别记录原异常与堆栈（主宿主尚未建立时在建立后补记）；
  - 将异常标记为已处理，并复用当前窗口的 Toast 宿主展示不可自动关闭的错误提示（Toast 宿主尚未建立时在窗口内容就绪后补显示）。
