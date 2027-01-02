# 应用宿主、多视图与导航

## 宿主与多视图生命周期

- 应用结合 `Microsoft.Extensions.Hosting` 与 UWP 生命周期；重复激活与多视图共用同一个应用主机。
- UWP 和 Desktop 分别连接同一个 [FutariNo 服务宿主](lockscreen-and-futarino.md)，共用主模块和服务注册，各自创建通用主机。UWP 单独承担设置管理、锁屏、更新和本地 HTTP 服务。
- 主包在模块初始化阶段启用多核 JIT 启动 Profile 缓存（`StartupProfileOptimization`，写入 `LocalCache/StartupProfiles/`）：先加载公共 `startup.profile`，冷启动首次识别视图角色后切换至 `lockscreen.profile` 或 `editor.profile`（避免热激活覆盖冷启动记录），并在挂起或正常退出时主动刷新落盘。
- 主包 `App` 同时承接开始菜单（桌面）激活与系统锁屏激活，按激活类型与当前窗口宿主识别锁屏视图。
- 锁屏窗口在正常退场前收到 `Window.Closed`，且没有其他活动或正在激活的视图时，主应用直接退出，不发送系统解锁请求，也不等待主机启动或停止。此保护从加载层开始生效，避免窗口丢失后进程仍在等待 UI 调度。单独的挂起、页面卸载和桌面窗口关闭不会触发该保护。
- 激活时先捕获目标窗口的 `Dispatcher`，异步初始化完成后显式切回该窗口的 UI 线程显示页面，不依赖 `SynchronizationContext`；若窗口已关闭或应用已退出则跳过显示。
- CsWinRT 会将多个视图的 `CompositionTarget.Rendering` 托管回调合并到首个订阅视图的 UI 线程。即使某控件只在一个窗口使用，其他窗口的订阅也可能让它访问错误线程上的 XAML。动画、截图等按需在所属视图使用 `RenderingSubscription`，与 Toast 和[视频呈现](video-background.md)共用逐订阅原生令牌机制。完成、替换和卸载时在原视图撤销，后台取消只结束等待。
- FluentIcons.Uwp 2.1.339.1 的图标和图标源共用进程级 `FontFamily` 缓存。创建字体的视图关闭后，另一视图可能取到已释放的对象，表现为 XAML 解析失败。各视图使用 `ViewFluentIcon` 和 `ViewFluentIconSource` 按实例保留字体。
- 锁屏生命周期冷启动时，主应用在窗口激活后立即展示透明的 `LockScreenLoadingOverlay`（窗口保持透明以无缝衔接 `LockAppHost` 原生锁屏背景，右下角显示默认大小白色 `ProgressRing` 配轻微径向渐变阴影遮罩，进出场均采用 167 ms Fluent 曲线动效），并在 UI 线程让出一次低优先级调度（`CoreDispatcherPriority.Low`）确保加载层先完成布局与提交，再在 UI 线程创建并启动应用主机（保证 `ISceneService.Initialize()` 与 `SceneSettings` 中的 XAML `Brush` 反序列化均位于 UI 线程，冷启动首次进入 `MainPage` 时跳过冗余 `Reload()`）；待 `MainPage` 导航就绪后继承当前不透明度无缝切换窗口内容，并保持场景透明与加载层直至场景布局及初始背景媒体就绪后再以低优先级调度淡出加载层并同步播放场景渐显进场动画；桌面视图不展示该加载层，直接在 UI 线程初始化主机。
- 桌面激活时显式关闭 `ExtendViewIntoTitleBar`，用于覆盖 UWP 跨启动持久化的标题栏扩展状态。
- 桌面会话窗口（根 `Frame` 及场景编辑器位于 `CaptureHost` 之上的背景层）按 `Settings.EnableMicaBackdrop`（默认开启）动态启用 WinUI 2 `BackdropMaterial`（Mica）背景，关闭时回退至 `{ThemeResource ApplicationPageBackgroundThemeBrush}`；锁屏会话视图始终禁用 Mica 并保持透明窗口背景。

### UWP 次视图退出

从编辑器返回是同一窗口内的页面导航。点击窗口关闭按钮可能只触发 [Consolidated](https://learn.microsoft.com/windows/uwp/api/windows.ui.viewmanagement.applicationview.tryconsolidateasync)，原窗口、页面和调度队列仍可复用。不能在此时销毁控件。反之，永久关闭窗口时可能收不到 `Unloaded`，已挂载的特性还需要在 `Window.Closed` 时解除绑定。

.NET 10 的 UWP 次视图退出后，终结器仍可能释放 XAML 对象，见 [dotnet/runtime#133849](https://github.com/dotnet/runtime/issues/133849)。本项目中 `Pivot` 析构需要访问视图的显示信息，WinUI 2 `ItemsRepeater` 析构也可能撤销集合订阅。使用 `SecondaryViewShutdown.Track` 在调度队列关闭时先解绑集合，临时保留原生 `Pivot`。场景库和编辑器通过弱关联登记退出清理，解除回收池中场景卡片对页面的事件引用，用 `UnloadObject` 断开导航控件的生成字段和绑定。`Window.Closed` 解除窗口对根内容的引用。这些清理不在窗口合并或普通页面导航时执行。

销毁绑定期间 XAML 可能持有引用跟踪锁并等待 GC，同时后台发起的 GC 也需要这把锁，进程会在超时回调执行前停住。关闭回调先返回，再在原视图调度队列中发起回收。仅等待终结器的操作放在线程池，让视图继续处理跨单元 COM 调用。托管投影完成清理后，由原 UI 线程释放临时保留的 `Pivot`，仅在跟踪的页面仍存活时，再给异步释放留出时间并进行有限次回收。等待有时限，剩余的原生引用在调度队列关闭完成时由原线程释放。

跟踪 `Pivot` 和 `ItemsRepeater` 时使用 WinRT 弱引用，托管投影回收后原生控件可能仍在。`SettingsExpander` 模板中的列表可能在首次展开后才挂载，展开事件发生时还找不到列表。应用在展开器加载和尺寸变化时登记模板中的列表。

共享设置上的 `x:Bind` 也会跨视图存活。通用设置页和锁屏提供方控件在实际卸载或窗口关闭时停止跟踪，重新加载时由 XAML 恢复绑定。否则其他视图更改设置时，旧的绑定监听器可能在清理过程中访问已释放的控件。

独立的 `tests/RenderingPreview` 使用模拟锁屏服务。以 Debug x64 构建后，通过 `tests/ComponentBackgroundPreview/LaunchMediaPreview.ps1 -Scenario rendering` 验证页面往返、窗口重新显示、直接关闭和立即新建次视图。使用 `rendering-user` 时，在第二个编辑器窗口标题出现 `Editor close check` 后点击 ×。结果写入该预览包的 `LocalState/rendering.txt`。

### 锁屏副屏窗口的兼容性与进程内托管

在 Windows 11 预览版 29716.1001 的双屏环境中，独立 UWP 锁屏提供方的视图为 `IsHosted=true`、`IsMain=false`。锁屏进程通过 [CreateWindowExW](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-createwindowexw) 创建以自身锁屏 `CoreWindow` HWND 为所有者的 `WS_POPUP | WS_CLIPCHILDREN`（附加 `WS_EX_NOREDIRECTIONBITMAP` 避免 GDI 闪白并支持退场透明合成）窗口，宿主窗口及其子窗口均可继承窗口段 `ZBID_LOCK`（17）并在副屏显示。激活初期 `CoreWindow` 的窗口段会异步从 1 切换至 17，创建副屏窗口前需轮询等待其稳定到段 17；同进程无所有者的普通弹窗与桌面进程窗口均停留在段 1，副屏无法显示。

锁屏 UWP 进程无法激活公开的 `Windows.UI.Xaml.Hosting.DesktopWindowXamlSource`（返回 `0x80070032`）。当前副屏托管方案（`SecondaryLockScreenIslandManager`、`PrivateXamlIslandHost`、`SecondaryLockScreenView`）在检测到多显示器且存在已配置的副屏场景绑定时，在主锁屏同一 UI 线程内通过私有的 `IFrameworkApplicationPrivate::CreateIslandWithContentBridge(owner: bridge, bridge)`、`Windows.UI.Core.Private.DesktopWindowContentBridge` 与 `IXamlIsland` 按需将独立的 `SecondaryLockScreenView` 挂载到每个已绑定场景的非主显示器段 17 宿主窗口；默认情况下未绑定场景的副显示器不创建 XAML 岛也不显示任何场景：

- **独立 DPI 与布局**：在 `IXamlIsland::put_Content` 前调用 `IDesktopWindowContentBridge::put_ScaleFactor(monitorDpi / 96f)`（PMv2 下桥接窗口自动跟踪显示器 DPI 并返回 `0x80070032`，PMv1 下返回 `S_OK`），使副屏 `XamlRoot.RasterizationScale`、布局尺寸和指针输入坐标均按副屏原生 DPI 独立运行；`CoverImageControl` 等控件需优先读取 `XamlRoot.RasterizationScale` 而非共享主视图的 `DisplayInformation.GetForCurrentView()`。宿主窗口响应 `WM_SIZE`、`WM_DPICHANGED`、`WM_DISPLAYCHANGE` 以及 `WM_ACTIVATE`/`WM_SETFOCUS`（转发焦点至桥接窗口与 `IXamlIsland::SetFocus`）。
- **场景隔离与无自定义背景兜底**：每个已绑定场景的副屏通过 `IMonitorSceneBindingService` 解析其稳定绑定的 `SceneId`，在 UI 线程调用 `ISceneService.Load` 反序列化独立的 `SceneSettings`，并在视图与 `ScenePresenter` 均完成 `Loaded` 后再应用场景并触发进场动画。Windows 不会在副屏绘制系统锁屏壁纸，因此当场景为 `BackgroundMode.None` 时，副屏 `SecondaryLockScreenView` 启用 `ScenePresenter.ShowSystemBackgroundPreview` 自行渲染系统锁屏壁纸并参与视差与进退场动效。
- **嵌套弹出层与降级约束**：岛内若弹出无主窗口化 `Popup` 会落入段 1 并被段 17 岛遮挡，因此非主 `XamlRoot` 下的 `WebView2SecurityOverlay` 设置 `Popup.ShouldConstrainToRootBounds = true`。若目标系统版本上私有 COM 接口不可用或任意初始化步骤返回失败 `HRESULT`，宿主会立即清理已创建资源并记录警告日志，平滑降级为仅主屏显示，不影响主锁屏解锁流程。
- 系统锁屏必须等主窗口进入锁屏窗口段后才能创建副屏。等待期间、等待超时后或已经开始退场时，场景保存和显示器变更回调均不能重新创建或刷新副屏。桌面预览无需等待锁屏窗口段。
- 主屏监听拓扑与场景绑定变化，即使最初只有一块屏幕，也能在接入已配置的副屏时启动托管。几何或 DPI 单独变化时只更新窗口布局。主屏切换时按当前绑定重新解析场景，窗口关闭、卸载和退场时解除监听。
- 副屏切换至不同的场景失败时立即撤下旧画面，重新保存目标场景后重试。刷新同一场景失败时保留最近一次成功加载的画面。
- 副屏与主 `MainPage` 遵循相同的视图不可复用约束。主屏退场完成、页面卸载或窗口关闭前按 `DetachForTeardown` → `IXamlIsland::put_Content(null)` → `IClosable::Close` → `IFrameworkApplicationPrivate::RemoveIsland` → `DestroyWindow` 幂等清理。

## 独立桌面预览

场景卡片的「在桌面窗口中打开」只针对固定的预览窗口，切换内容不会改变锁屏选择。编辑时继续显示打开时的配置，再次打开才读取最新保存的版本。窗口标识与场景 ID 分开管理，各窗口独立持有 XAML 岛、场景树、播放状态和音源。关闭最后一窗才结束 Desktop。

Desktop 使用 Win32 消息循环和系统 XAML Islands。窗口的显隐、激活与尺寸以 HWND 和 `XamlRoot` 为准。岛内 `Window.Current` 可能指向辅助窗口。UWP 视图创建后再装入主模块的资源字典，构造 Application 时访问 Resources 可能失败。

两个客户端都必须处于本包 AppContainer 中。FutariNo 从核验过的 UWP 进程读取能力，排除创建容器时由系统补入的本包能力 SID。Desktop 在初始化插件前校验实际身份和能力，失败时不得退回普通全信任启动。详见 [ADR-0008](../adr/0008-desktop-scene-lifetime.md)。

## Windows 屏幕保护程序

用户在「通用」中选择「设为屏保」时，FutariNo 将包内原生启动器安装到 `LocalState\OhMyLockScreen.scr`，再以该路径调用 `desk.cpl,InstallScreenSaver`。系统设置能识别这个文件并显示 OhMyLockScreen，无需新增注册表虚拟化排除项。含空格的路径必须先取得无空格的短路径，否则拒绝安装。

启动器按当前用户 WindowsApps 下的 `omls-screensaver.exe` 执行别名调用包内 FutariNo，避免绑定版本化的安装目录。别名停用时需先在 Windows 设置中重新启用。正常卸载时启动器随应用数据清理，保留数据的开发部署会保留该文件。删除文件与清除系统屏保选择是两个独立操作。

- `/s` 在系统指定的桌面启动独立的 Desktop 实例，按锁屏的显示器绑定加载已保存场景。未绑定的副屏保留黑底。检测到会话输入或显示器配置变化即关闭全部屏保窗口。启动器等待子进程退出，恢复登录由 Windows 负责。
- `/p HWND` 在指定窗口预览主屏场景。预览的逻辑高度固定为 1080，逻辑宽度按预览区实际宽高比计算，整幅画面等比缩放至铺满预览区。全屏屏保和普通桌面窗口仍按各自的实际尺寸排版。AppContainer 直接跨进程创建子窗口可能返回拒绝访问，FutariNo 仅挂接自己创建的 Desktop 进程中的场景窗口。原生启动器等待别名进程退出时仍需处理窗口消息，否则控制面板可能等待约 5 秒才显示预览。关闭预览容器不影响编辑器的桌面预览。
- `/c`、`/c:HWND` 和无参数启动均打开包内主应用。

控制面板保持打开时，Windows 仍可能因空闲而启动全屏屏保。桌面场景窗口、控制面板预览和全屏屏保分别使用独立的单实例锁。后两者拥有相同的 AppContainer 能力，FutariNo 按已核验的客户端进程区分它们的连接和资源，任一退出都不影响另一方。

### 屏保桌面的兼容性验证

[独立测试包](../../tests/ScreenSaverAliasProbe)在 Windows 11 26300.10251、未启用恢复登录保护时验证了以下行为。

- 将应用执行别名的完整路径写入 `SCRNSAVE.EXE` 后，空闲超时由 `winlogon.exe` 在 `Screen-saver` 桌面以 `/s` 启动包内全信任进程。它创建的同包 AppContainer 子进程继承该桌面，能通过 `WindowsXamlManager` 和 `DesktopWindowXamlSource` 加载 XAML 并更新屏幕像素。测试未加载正式应用的场景或插件。
- 包内全信任进程直接写入 `HKCU\Control Panel\Desktop` 时，默认虚拟化下包内回读成功，包外看不到更改。对该键单独声明 `virtualization:ExcludedKey` 后，包外能读到屏保路径、超时和启用状态。单写注册表后当前会话仍保留原超时，调用 `SystemParametersInfoW` 设置超时并启用后才触发屏保。
- 默认虚拟化下，包内全信任进程通过 `CreateProcessW` 调用 [`rundll32.exe desk.cpl,InstallScreenSaver`](https://learn.microsoft.com/windows/win32/devnotes/scrnsave-exe) 安装真实 `.scr` 或应用执行别名时，实测 `rundll32.exe` 没有包身份。包外可见路径和启用状态，原超时为 0 时变为 900 秒。命令弹出系统屏保设置，直接关闭窗口后写入仍保留。
- 对同一条不含空格的 `.exe` 别名路径，带引号时引号被原样写入，未观察到空闲启动。不带引号时系统写入与 `GetShortPathNameW` 一致的 8.3 短路径，空闲启动及 AppContainer 内 XAML 绘制均通过。两种情况下系统屏保下拉框都显示“（无）”。未验证路径含空格、无短文件名或包更新后的行为。
- 在同一系统上用进程内隔离的当前用户配置加载 `desk.cpl`，面板还会列出当前 `SCRNSAVE.EXE` 所在目录的其他 `.scr`。同目录、同名、内容相同的两个文件中，配置指向 `.scr` 时选中对应条目，指向 `.exe` 时即使有同名 `.scr` 仍选中“（无）”。应用执行别名的长、短路径结果一致。面板选中项不能用来判断别名是否已设置，需单独核对当前屏保路径及会话启用状态。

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

- 应用设置通过 `SettingsService` 统一管理，依靠 MVVM 属性变更通知自动持久化。JSON 先在同目录写入独立临时文件，刷新到磁盘后再替换。Windows 上即使读取方允许 `FileShare.Delete`，覆盖式移动也可能被拒绝。已有文件使用 `File.Replace` 并允许忽略元数据合并错误，在 UWP 的 `LocalState` 和 `TempState` 中使用默认合并策略可能返回 `0x80070057`。
- 现有主设置文件因占用或权限问题无法读取时，保留当前内存模型，暂停自动写入，显式保存返回读取错误。重新加载成功后恢复写入，避免挂起或退出时覆盖未读取的文件。
- 主应用各视图共享一份 `log.app-*.log`。FutariNo 服务宿主和独立编辑器恢复进程各自写入 `log.futarino-*.log`。两端通过 Core 的 `FileLoggerProvider` 写入同一包的 `LocalState/Logs`，沿用相同的坐标脱敏和日志等级策略。
- 插件在主机构建期间注册，启动阶段与运行阶段共用本进程的日志文件。排查插件源时先看各源的展示、兼容、跳过和合并数量，再按条目序号查 Debug 明细。API 版本不兼容的有效条目仍会展示和缓存，但不能安装、更新或作为新依赖下载。非空索引中没有有效条目时才回退到旧缓存。日志只记录源及镜像主机，不写入签名链接、RPC 参数、授权选择或包摘要。
- 每个进程启动时仅压缩本前缀下已关闭的日志，按原修改时间保留 30 天。旧版 `log-*.log` 及其归档由主应用维护。解锁延迟、HTTP 队列等专用诊断文件仍在原路径。
- `App` 在构造阶段订阅 `Application.UnhandledException`：
  - 以 `Critical` 级别记录原异常与堆栈（主宿主尚未建立时在建立后补记）；
  - 将异常标记为已处理，并复用当前窗口的 Toast 宿主展示不可自动关闭的错误提示（Toast 宿主尚未建立时在窗口内容就绪后补显示）。
