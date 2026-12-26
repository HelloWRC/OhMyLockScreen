# 应用宿主、多视图与导航

## 宿主与多视图生命周期

- 应用结合 `Microsoft.Extensions.Hosting` 与 UWP 生命周期；重复激活与多视图共用同一个应用主机。
- UWP 和 Desktop 分别连接同一个 [FutariNo 服务宿主](lockscreen-and-futarino.md)，共用主模块和服务注册，各自创建通用主机。UWP 单独承担设置管理、锁屏、更新和 MCP 服务。
- 主包在模块初始化阶段启用多核 JIT 启动 Profile 缓存（`StartupProfileOptimization`，写入 `LocalCache/StartupProfiles/`）：先加载公共 `startup.profile`，冷启动首次识别视图角色后切换至 `lockscreen.profile` 或 `editor.profile`（避免热激活覆盖冷启动记录），并在挂起或正常退出时主动刷新落盘。
- 主包 `App` 同时承接开始菜单（桌面）激活与系统锁屏激活，按激活类型与当前窗口宿主识别锁屏视图。
- 锁屏窗口在正常退场前收到 `Window.Closed`，且没有其他活动或正在激活的视图时，主应用直接退出，不发送系统解锁请求，也不等待主机启动或停止。此保护从加载层开始生效，避免窗口丢失后进程仍在等待 UI 调度。单独的挂起、页面卸载和桌面窗口关闭不会触发该保护。
- 激活时先捕获目标窗口的 `Dispatcher`，异步初始化完成后显式切回该窗口的 UI 线程显示页面，不依赖 `SynchronizationContext`；若窗口已关闭或应用已退出则跳过显示。
- 锁屏生命周期冷启动时，主应用在窗口激活后立即展示透明的 `LockScreenLoadingOverlay`（窗口保持透明以无缝衔接 `LockAppHost` 原生锁屏背景，右下角显示默认大小白色 `ProgressRing` 配轻微径向渐变阴影遮罩，进出场均采用 167 ms Fluent 曲线动效），并在 UI 线程让出一次低优先级调度（`CoreDispatcherPriority.Low`）确保加载层先完成布局与提交，再在 UI 线程创建并启动应用主机（保证 `ISceneService.Initialize()` 与 `SceneSettings` 中的 XAML `Brush` 反序列化均位于 UI 线程，冷启动首次进入 `MainPage` 时跳过冗余 `Reload()`）；待 `MainPage` 导航就绪后继承当前不透明度无缝切换窗口内容，并保持场景透明与加载层直至场景布局及初始背景媒体就绪后再以低优先级调度淡出加载层并同步播放场景渐显进场动画；桌面视图不展示该加载层，直接在 UI 线程初始化主机。
- 桌面激活时显式关闭 `ExtendViewIntoTitleBar`，用于覆盖 UWP 跨启动持久化的标题栏扩展状态。
- 桌面会话窗口（根 `Frame` 及场景编辑器位于 `CaptureHost` 之上的背景层）按 `Settings.EnableMicaBackdrop`（默认开启）动态启用 WinUI 2 `BackdropMaterial`（Mica）背景，关闭时回退至 `{ThemeResource ApplicationPageBackgroundThemeBrush}`；锁屏会话视图始终禁用 Mica 并保持透明窗口背景。

### 锁屏副屏窗口的兼容性与进程内托管

在 Windows 11 预览版 29716.1001 的双屏环境中，独立 UWP 锁屏提供方的视图为 `IsHosted=true`、`IsMain=false`。锁屏进程通过 [CreateWindowExW](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-createwindowexw) 创建以自身锁屏 `CoreWindow` HWND 为所有者的 `WS_POPUP | WS_CLIPCHILDREN`（附加 `WS_EX_NOREDIRECTIONBITMAP` 避免 GDI 闪白并支持退场透明合成）窗口，宿主窗口及其子窗口均可继承窗口段 `ZBID_LOCK`（17）并在副屏显示。激活初期 `CoreWindow` 的窗口段会异步从 1 切换至 17，创建副屏窗口前需轮询等待其稳定到段 17；同进程无所有者的普通弹窗与桌面进程窗口均停留在段 1，副屏无法显示。

锁屏 UWP 进程无法激活公开的 `Windows.UI.Xaml.Hosting.DesktopWindowXamlSource`（返回 `0x80070032`）。当前副屏托管方案（`SecondaryLockScreenIslandManager`、`PrivateXamlIslandHost`、`SecondaryLockScreenView`）在检测到多显示器且存在已配置的副屏场景绑定时，在主锁屏同一 UI 线程内通过私有的 `IFrameworkApplicationPrivate::CreateIslandWithContentBridge(owner: bridge, bridge)`、`Windows.UI.Core.Private.DesktopWindowContentBridge` 与 `IXamlIsland` 按需将独立的 `SecondaryLockScreenView` 挂载到每个已绑定场景的非主显示器段 17 宿主窗口；默认情况下未绑定场景的副显示器不创建 XAML 岛也不显示任何场景：

- **独立 DPI 与布局**：在 `IXamlIsland::put_Content` 前调用 `IDesktopWindowContentBridge::put_ScaleFactor(monitorDpi / 96f)`（PMv2 下桥接窗口自动跟踪显示器 DPI 并返回 `0x80070032`，PMv1 下返回 `S_OK`），使副屏 `XamlRoot.RasterizationScale`、布局尺寸和指针输入坐标均按副屏原生 DPI 独立运行；`CoverImageControl` 等控件需优先读取 `XamlRoot.RasterizationScale` 而非共享主视图的 `DisplayInformation.GetForCurrentView()`。宿主窗口响应 `WM_SIZE`、`WM_DPICHANGED`、`WM_DISPLAYCHANGE` 以及 `WM_ACTIVATE`/`WM_SETFOCUS`（转发焦点至桥接窗口与 `IXamlIsland::SetFocus`）。
- **场景隔离与无自定义背景兜底**：每个已绑定场景的副屏通过 `IMonitorSceneBindingService` 解析其稳定绑定的 `SceneId`，在 UI 线程调用 `ISceneService.Load` 反序列化独立的 `SceneSettings`，并在视图与 `ScenePresenter` 均完成 `Loaded` 后再应用场景并触发进场动画。Windows 不会在副屏绘制系统锁屏壁纸，因此当场景为 `BackgroundMode.None` 时，副屏 `SecondaryLockScreenView` 启用 `ScenePresenter.ShowSystemBackgroundPreview` 自行渲染系统锁屏壁纸并参与视差与进退场动效。
- **嵌套弹出层与降级约束**：岛内若弹出无主窗口化 `Popup` 会落入段 1 并被段 17 岛遮挡，因此非主 `XamlRoot` 下的 `WebView2SecurityOverlay` 设置 `Popup.ShouldConstrainToRootBounds = true`。若目标系统版本上私有 COM 接口不可用或任意初始化步骤返回失败 `HRESULT`，宿主会立即清理已创建资源并记录警告日志，平滑降级为仅主屏显示，不影响主锁屏解锁流程。
- **卸载顺序**：副屏与主 `MainPage` 遵循相同的视图不可复用约束；主屏退场完成、页面卸载或窗口关闭前按 `DetachForTeardown` → `IXamlIsland::put_Content(null)` → `IClosable::Close` → `IFrameworkApplicationPrivate::RemoveIsland` → `DestroyWindow` 幂等清理。

## 独立桌面预览

场景卡片的「在桌面窗口中打开」只针对固定的预览窗口，切换内容不会改变锁屏选择。编辑时继续显示打开时的配置，再次打开才读取最新保存的版本。窗口标识与场景 ID 分开管理，各窗口独立持有 XAML 岛、场景树、播放状态和音源。关闭最后一窗才结束 Desktop。

Desktop 使用 Win32 消息循环和系统 XAML Islands。窗口的显隐、激活与尺寸以 HWND 和 `XamlRoot` 为准。岛内 `Window.Current` 可能指向辅助窗口。UWP 视图创建后再装入主模块的资源字典，构造 Application 时访问 Resources 可能失败。

两个客户端都必须处于本包 AppContainer 中。FutariNo 从核验过的 UWP 进程读取能力，排除创建容器时由系统补入的本包能力 SID。Desktop 在初始化插件前校验实际身份和能力，失败时不得退回普通全信任启动。详见 [ADR-0008](../adr/0008-desktop-scene-lifetime.md)。

## 导航结构与设置页

- 桌面首次使用引导（`OobePage`）由 `Settings.IsOobeCompleted` 控制，旧配置缺少该字段时也会进入引导。重复激活保留当前步骤，退出后未完成的引导从欢迎页重来。通用设置中的「重新开始」会重置完成状态。锁屏视图始终独立进入 `MainPage`。
- 完成或跳过引导后清空根 `Frame` 返回栈。选择开始编辑时新建场景并进入编辑器，空栈返回时保存并进入场景管理器。其余入口进入场景管理器（`SceneManagerPage`），按选择展开 Wallpaper Engine 导入抽屉或打开作品展示讨论区。以后桌面启动默认进入场景管理器。
- 引导期间的 `.omls` 文件激活仍按窗口排队。引导结束后优先在场景管理器串行确认导入，队列处理完毕（含取消）后再执行本次引导选择的操作，返回缓存页面时不会重复执行。
- 欢迎动画使用 CommunityToolkit UWP Lottie。重新从 Figma 导出时需为投影补齐取值为 0 的 `Shadow Only` 参数，否则解析器会拒绝整段动画。播放器不支持交集蒙版，屏幕渐变矩形需保留与蒙版一致的圆角。
- 彩蛋入口仅在关于页版权行累计点击十次后静默触发，系统返回时回到关于页。
- 应用设置页通过 `SettingsPageInfoAttribute` 与 `AddSettingsPage<T>` 注册，由 UWP `Frame` 实例化具有公开无参构造函数的 `SettingsPageBase` 子类。
- 设置页通过 `SettingsPageBase.OpenDrawer` / `CloseDrawer` 使用 `OhMyLockScreen.Shared` 中的 `DrawerHost`，每个设置窗口拥有独立抽屉。
- 系统标题栏返回键依次处理当前窗口抽屉、插件页的单栏详情、设置内容 `Frame` 和根 `Frame`。
- 插件管理页沿用 ClassIsland 的列表与详情布局。全宽页保留与设置标题对齐的自适应边距，按扣除边距后的可用宽度切换。超过 800 有效像素时左右等宽，窄屏返回列表时保留选中项和搜索词。管理插件源与更新设置使用当前窗口的抽屉。未配置索引时保留本地管理入口，不自动连接 ClassIsland 的插件源。

## 设置、日志与未处理异常

- 应用设置通过 `SettingsService` 统一管理，依靠 MVVM 属性变更通知自动持久化。
- 主应用各视图共享一份 `log.app-*.log`。FutariNo 服务宿主和独立编辑器恢复进程各自写入 `log.futarino-*.log`。两端通过 Core 的 `FileLoggerProvider` 写入同一包的 `LocalState/Logs`，沿用相同的坐标脱敏和日志等级策略。
- 插件在主机构建期间注册，启动阶段与运行阶段共用本进程的日志文件。排查插件源时先看各源的展示、兼容、跳过和合并数量，再按条目序号查 Debug 明细。API 版本不兼容的有效条目仍会展示和缓存，但不能安装、更新或作为新依赖下载。非空索引中没有有效条目时才回退到旧缓存。日志只记录源及镜像主机，不写入签名链接、RPC 参数、授权选择或包摘要。
- 每个进程启动时仅压缩本前缀下已关闭的日志，按原修改时间保留 30 天。旧版 `log-*.log` 及其归档由主应用维护。解锁延迟、MCP 队列等专用诊断文件仍在原路径。
- `App` 在构造阶段订阅 `Application.UnhandledException`：
  - 以 `Critical` 级别记录原异常与堆栈（主宿主尚未建立时在建立后补记）；
  - 将异常标记为已处理，并复用当前窗口的 Toast 宿主展示不可自动关闭的错误提示（Toast 宿主尚未建立时在窗口内容就绪后补显示）。
