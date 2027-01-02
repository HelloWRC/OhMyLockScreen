# 锁屏交互与 FutariNo 协作

## 服务宿主与双向 RPC

- 主包的 `windows.fullTrustProcess` 扩展提供两个参数组。UWP 通过 `ServiceHost`（`--service-host`）拉起或连接本用户会话中同包的 FutariNo。桌面预览加入现有服务。屏保启动器可在没有编辑器时拉起服务，服务始终在用户默认桌面运行。UWP、桌面预览、屏保分别握手，按进程映像和令牌能力集合核验角色，共享的 AUMID 不能区分角色。仅需跨越主应用退出的编辑器恢复使用 `EditorWindowRecovery`（`--editor-window-recovery`）。
- 每个客户端都在当前包的 `LOCAL` 命名空间创建随机名称的双向管道，在 `LocalState/FutariNo` 写入一次性连接信息。FutariNo 只连接当前用户、会话和本包 AppContainer SID 下的管道，核对服务端进程 ID 后通过 `IApplicationSessionRpc` 反向确认本次会话。握手通过后，双方在同一条管道上使用 StreamJsonRpc 调用对方显式发布的服务。
- 各进程的依赖注入容器彼此独立。在提供端按 Core 中的接口公开本地服务，在调用端通过 `AddRpcService<T>()` 注册单例转发器。转发器按当前连接选取源生成代理，使长生命周期服务在重连后仍可使用原有的注入对象。详见 [ADR-0007](../adr/0007-futarino-rpc-host.md)。
- UWP 和普通桌面预览各自只接受一条活动连接。[屏保小预览与全屏屏保](app-lifecycle.md#windows-屏幕保护程序)可以同时运行，同一屏保进程只接受一条活动连接。UWP 挂起时保留连接并释放本端频谱订阅。各 Desktop 进程的订阅独立，共用同一采集器。RPC 服务按连接释放资源，所有客户端均结束后才退出。Desktop 断线时继续本地播放并尝试重新加入。重连不重放已提交的系统操作。

## 插件版本与重启

各客户端共同持有当前插件版本。UWP 冷启动时提交待安装、启停和移除操作。Desktop 及其存续期间重开的 UWP 读取已生效清单，Desktop 使用独立的插件配置目录。插件发起 RPC 时，服务端的反向调用应返回发起请求的会话。没有调用上下文的后台回调只发往 UWP。

用户确认「重启以应用更改」后，UWP 保存修改，通知 Desktop 返回当前预览场景并关闭，断开 UWP 会话，等待服务宿主退出后再请求系统重启。下次编辑器激活一次性读取恢复记录并按最新保存的配置重新打开预览。取消或仅重连不切换插件版本。

## 插件的系统集成权限

插件详情中的「使用系统集成权限」显示插件是否获准在 FutariNo 中以全信任方式运行。只有 `ServiceHost` 会加载全信任插件。主应用插件通过 `IFutariNoPluginRpc.RequestFutariNoPluginAsync` 显式申请该权限。安装、扫描、查询状态和调用业务服务都不会触发授权。FutariNo 在已解锁的桌面显示确认框，锁屏时返回 `DesktopRequired`，解锁或重连后不补弹。

- **允许**仅在主应用完整重启后生效。**拒绝**对同一插件包持续有效。**稍后再说**和关闭弹窗只抑制本次主应用运行中的重复请求。FutariNo 校验现有客户端创建时间与授权时刻，防止仅重新连接时提前加载新授权。
- 详情页显示权限状态，选择「管理权限」可请求 FutariNo 打开管理窗口。只有 FutariNo 能确认并重置选择。撤销阻止后续加载，已运行的代码随宿主进程退出而停止。重新授权仍需插件主动申请。
- 授权按插件 ID 和完整交付内容匹配。清单、入口、依赖、资源的路径或内容改变后均需重新申请。配置、缓存和启停状态不参与匹配。重装相同内容仍沿用已保存的选择，撤销之后重装不会恢复授权。

授权记录、运行副本和全信任插件配置保存在 `%USERPROFILE%\.OhMyLockScreen.FutariNo-<包族名>`。此目录位于 MSIX 的 AppData 虚拟化范围之外，限制性 DACL 只授权当前用户，不向主应用 AppContainer 授权。卸载主应用后该目录可能保留。这个边界不隔离同用户的其他全信任程序或已在 FutariNo 内运行的插件。参见 [Windows AppContainer 访问检查](https://learn.microsoft.com/windows/win32/secauthz/implementing-an-appcontainer)。

外部工具可能给授权目录添加读取和执行权限。若目录仍归当前用户所有、禁止从父目录继承权限且原有完全控制规则完整，FutariNo 会在启动时移除额外的只读允许规则，重新核验后沿用已有记录。若发现其他主体有写入权限、存在拒绝规则或核验失败，本次只运行内置服务，避免信任可能已被修改的授权记录。

FutariNo 从主应用本次启动的启用清单中选取候选插件，独立制作副本并校验摘要，入口和私有依赖均从经过校验的副本加载。跨卷部署时 Windows 可能将 `LocalState` 重定向到 `WpSystem`，所以要先解析系统提供的根路径，再核对源文件的最终路径。依赖另一个全信任插件时，后者也必须获得授权。

## 插件双向 RPC

插件两端共用纯 .NET 契约程序集。调用端用 `AddPluginRpcService<T>(context)` 注入代理，提供端用 `AddPluginRpcTarget<T, TImplementation>(context)` 显式发布接口。初始化阶段只登记服务，依赖远端的工作应等握手完成后再执行。每次重连都重新绑定当前会话的代理和目标。

宿主按插件 ID 和契约全名区分 RPC 方法。对端未授权、加载失败或缺少服务时，调用方收到 `RpcUnavailableException`。管道握手验证主应用进程，不能验证该进程中具体哪个插件发起请求。全信任接口应单独校验每个请求，只公开必要操作。

## 锁屏与全屏预览退场

- 锁屏页与全屏预览页（`ScenePreviewPage`）共享 `LockScreenDismissalController` 与 `ScenePresenter`。
- 锁屏激活在多显示器环境下由 `MainPage` 通过 `IMonitorSceneBindingService` 解析主屏场景；当存在已配置的副屏场景绑定时持有 `SecondaryLockScreenIslandManager`，在主 `CoreWindow` 稳定到窗口段 17 后仅为已绑定场景的副屏创建独立的进程内 `CXamlIslandRoot` + `SecondaryLockScreenView`（含独立 `LockScreenDismissalController` 与各自绑定的场景实例），未绑定副屏保持无场景显示。主屏或任一副屏触发退场时双向同步播放解锁动画，但系统解锁请求与 `App.ExitAsync()` 始终由主 `MainPage` 统一执行，并在退出前完成所有副屏岛卸载。
- 锁屏页与全屏预览页在构造阶段即调用 `ScenePresenter.PrepareEntranceAnimation()` 将场景根节点 `SceneRoot` 置为透明（锁屏启动期与 `MainPage` 均保持透明窗口背景，根 `Frame` 清除 `ContentTransitions` 并以 `SuppressNavigationTransitionInfo` 导航，避免黑屏跳变或默认页面过渡闪烁）；场景赋值后先同步触发 `UpdateLayout()` 实例化图层与组件，并等待图片/视频首帧就绪（带 1500 ms 超时兜底）后再于低优先级淡出加载指示器并启动 `PlayEntranceAnimation()` 播放场景级渐显（`0 → 1`）及背景/各图层的进场动画；用户提前拖拽、点击、按键退场或页面卸载时立即取消等待并调用 `CancelEntranceAnimation()` 恢复不透明度无缝转入退场。
- 指针手势从页面收到的未处理 `PointerPressed` 开始；轻触和上滑均在抬起时判定，取消或失去指针捕获时仅回弹。
- 按键退场等待路由事件和应用快捷键处理完毕后再兜底，不使用 `CoreWindow` 或全局加速键抢占组件输入；`Tab` 与修饰键保留给焦点导航和组合键；页面卸载后丢弃排队中的输入。
- `ScenePreviewPage` 进入后切换至全屏，退场或返回仅退出全屏并返回上一页，不触发系统解锁或退出进程。从场景管理器顶部“预览”按钮（未指定单场景 ID）在多显示器环境下进入预览时，复用 `SecondaryLockScreenIslandManager` + `PrivateXamlIslandHost` + `SecondaryLockScreenView` 按当前显示器绑定在所有已绑定显示器上同步展示与协同退场（跳过 `ZBID_LOCK` 轮询并采用顶层无任务栏弹窗样式，主窗口所在显示器由 `ScenePreviewPage` 自身承载，未绑定副屏保持无场景）；单张场景卡片的“预览”仍仅在当前窗口预览目标场景。

## 锁屏解锁与进程复用限制

- 应用通过 `windows.lockScreen` 声明锁屏扩展，账户凭据验证由 Windows 完成。
- 退场开始时检查共享连接，必要时限时重连。主应用预定在退场动画结束前 80 ms 提交解锁请求，提前卸载时仍只提交一次。FutariNo 通过独立的解锁服务向当前会话的 `Local\LockAppHostGlobalUnlockEvent` 发送事件，无需等待提供方设置或 Explorer 重启。
- 主应用等待动画与请求完成后退出。兼容解锁模式跳过 RPC。连接失败、超时或响应丢失时也按兼容方式退出，避免重复触发系统事件。
- 两端通过同一性能计数器测量从主应用提交请求至 FutariNo 接收请求的耗时。发送系统事件后将传输方式和耗时追加写入 `LocalState/LockScreenProvider/unlock-latency.log`。
- **视图不可复用约束**：事件解锁后 UWP 进程会保留已退场的 `MainPage`，锁屏再次激活时必须替换该页面，禁止复用已开始退场的视图。

## 锁屏提供方切换

- 首次引导和通用设置共用锁屏提供方控件，场景管理页引导用户前往通用设置。实际状态以当前用户的 `LockAppAumId` 为准，不在应用配置中保存开关副本。
- 应用最低支持 Windows 10 1903。主包保留 `unvirtualizedResources`，仅通过 [`virtualization:ExcludedKey`](https://learn.microsoft.com/uwp/schemas/appxpackage/uapmanifestschema/element-virtualization-excludedkey) 排除 `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Lock Screen`，其他注册表路径和文件系统保持默认虚拟化。
- Windows 内部版本低于 20348 时不支持按键排除。为避免写入包内私有注册表后误报切换成功，FutariNo 只查询锁屏提供方，拒绝启用和禁用请求。首次引导与通用设置引导用户使用 [LockScreenSwitcher](../activating-lockscreen.md#windows-10)，窗口重新激活时刷新状态。
- FutariNo 串行处理提供方 RPC，在查询和启用时检查 UAC、内置 Administrator 的令牌筛选策略及当前会话的提升令牌。不满足条件时显示具体原因，仍可关闭已启用的替换。
- 启用写入本包 AUMID。禁用仅将仍指向本包的注册表视图恢复为 Windows 默认锁屏。兼容 64 位与 32 位视图，写入后逐一验证，失败时仅回滚仍保留本次写入值的视图。
- 切换后仅清理本应用的 `CShellExperienceDispatcher` 残留路由。未注册视为无需清理。修复失败时保留已保存的设置，用户确认后另发一次请求重启当前会话的 Explorer。切换流程保留当前应用窗口，不执行编辑器恢复中的终止和重新拉起步骤。

## 桌面场景编辑器恢复机制

- 桌面场景编辑器激活后在所属 UI 线程检查 `CoreWindow` 的根窗口类。超时后通过独立参数组启动恢复进程，启动成功后本体随即退出。恢复进程通过本地文件接收请求并等待重新激活的窗口就绪，无需建立 RPC 连接。
- FutariNo 优先在不重启 Explorer 的前提下通过 `CLSID_ImmersiveShell` 的 `IShellExperienceDispatcher` / `IShellExperienceDispatcherCustomization` 自动定位并反注册本应用 AUMID 的残留 ShellExperience 路由项；成功后终止仍存活的请求进程并自动重新拉起应用、等待可见编辑器窗口确认就绪。
- 仅当自动修复或自动拉起未成功时，才向用户弹窗请求重启当前会话的 Explorer；用户确认后再依次执行：终止仍存活的请求进程 → 重启当前会话的 Explorer → 通过进程外系统激活启动应用 → 等待可见编辑器窗口确认就绪。

## 其他服务

FutariNo 按需提供[音频频谱订阅](components-and-services.md)、[本地 HTTP 队列管理](mcp-and-scripting.md)和 [Wallpaper Engine 内容库扫描与暂存](wallpaper-engine-import.md)。这些服务共享 RPC 连接，各自管理资源的使用期。
