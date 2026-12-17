# 锁屏交互与 NativeHost 协作

## 锁屏与全屏预览退场

- 锁屏页与全屏预览页（`ScenePreviewPage`）共享 `LockScreenDismissalController` 与 `ScenePresenter`。
- 锁屏页与全屏预览页在构造阶段即调用 `ScenePresenter.PrepareEntranceAnimation()` 将场景根节点 `SceneRoot` 置为透明（锁屏启动期与 `MainPage` 均保持透明窗口背景，根 `Frame` 清除 `ContentTransitions` 并以 `SuppressNavigationTransitionInfo` 导航，避免黑屏跳变或默认页面过渡闪烁）；场景赋值后先同步触发 `UpdateLayout()` 实例化图层与组件，并等待图片/视频首帧就绪（带 1500 ms 超时兜底）后再于低优先级淡出加载指示器并启动 `PlayEntranceAnimation()` 播放场景级渐显（`0 → 1`）及背景/各图层的进场动画；用户提前拖拽、点击、按键退场或页面卸载时立即取消等待并调用 `CancelEntranceAnimation()` 恢复不透明度无缝转入退场。
- 指针手势从页面收到的未处理 `PointerPressed` 开始；轻触和上滑均在抬起时判定，取消或失去指针捕获时仅回弹。
- 按键退场等待路由事件和应用快捷键处理完毕后再兜底，不使用 `CoreWindow` 或全局加速键抢占组件输入；`Tab` 与修饰键保留给焦点导航和组合键；页面卸载后丢弃排队中的输入。
- `ScenePreviewPage` 进入后切换至全屏，退场或返回仅退出全屏并返回上一页，不触发系统解锁或退出进程。

## 锁屏解锁与进程复用限制

- 应用通过 `windows.lockScreen` 声明锁屏扩展，账户凭据验证由 Windows 完成。
- 事件解锁流程：
  1. 锁屏退出动画期间预启动一次性 `NativeHost` 并连接包内命名管道；
  2. 预定在动画结束前 80 ms 提交一次解锁指令；
  3. `NativeHost` 向当前会话的 `Local\LockAppHostGlobalUnlockEvent` 发送事件；
  4. UWP 等待动画与解锁请求完成后退出；页面提前卸载时沿用一次性解锁和退出流程；
  5. 管道准备失败时回退至文件请求；指令一旦开始发送则避免重复触发事件。
- 兼容解锁模式直接走退出应用方式。
- 解锁耗时观测：使用跨进程性能计数器测量主应用提交请求至 `NativeHost` 解析请求的耗时，发送系统事件后将传输方式和耗时追加写入 `LocalState/LockScreenProvider/unlock-latency.log`。
- **视图不可复用约束**：事件解锁后 UWP 进程会保留已退场的 `MainPage`，锁屏再次激活时必须替换该页面，禁止复用已开始退场的视图。

## 锁屏提供方切换

- 首次引导和通用设置共用锁屏提供方控件，场景管理页引导用户前往通用设置。实际状态以当前用户的 `LockAppAumId` 为准，不在应用配置中保存开关副本。
- 应用最低支持 Windows 10 1903。主包使用 `unvirtualizedResources` 和 `desktop6:RegistryWriteVirtualization` 禁用注册表写入虚拟化，文件系统虚拟化保持默认。
- `NativeHost` 在查询和启用时检查 UAC、内置 Administrator 的令牌筛选策略及当前会话的提升令牌。不满足条件时显示具体原因，仍可关闭已启用的替换。
- 启用写入本包 AUMID。禁用仅将仍指向本包的注册表视图恢复为 Windows 默认锁屏。兼容 64 位与 32 位视图，写入后逐一验证，失败时仅回滚仍保留本次写入值的视图。
- 切换后仅清理本应用的 `CShellExperienceDispatcher` 残留路由。未注册视为无需清理。修复失败时保留已保存的设置，用户确认后另发一次请求重启当前会话的 Explorer。切换流程保留当前应用窗口，不执行编辑器恢复中的终止和重新拉起步骤。

## NativeHost 参数组与生命周期

- `NativeHost` 由同一个 `full-trust` 扩展按不同参数组启动，按职责各自管理进程生命周期：
  - 一次性锁屏命令（解锁事件、状态查询、切换提供方、经确认的 Explorer 重启）；
  - 音频频谱 loopback 采集（按租约运行，无客户端后释放采集并自动退出）；
  - 桌面编辑器恢复（优先自动清理 `CShellExperienceDispatcher` 残留注册并重新拉起，失败时再提示重启 Explorer）；
  - 本地 MCP HTTP.sys Controller 队列（按包内管道租约运行）；
  - Wallpaper Engine 内容库扫描或单项资源暂存（每次请求后退出）。

## 桌面场景编辑器恢复机制

- 桌面场景编辑器激活后在所属 UI 线程检查 `CoreWindow` 的根窗口类；超时后请求 `NativeHost` 执行恢复，本体随即退出。
- `NativeHost` 优先在不重启 Explorer 的前提下通过 `CLSID_ImmersiveShell` 的 `IShellExperienceDispatcher` / `IShellExperienceDispatcherCustomization` 自动定位并反注册本应用 AUMID 的残留 ShellExperience 路由项；成功后终止仍存活的请求进程并自动重新拉起应用、等待可见编辑器窗口确认就绪。
- 仅当自动修复或自动拉起未成功时，才向用户弹窗请求重启当前会话的 Explorer；用户确认后再依次执行：终止仍存活的请求进程 → 重启当前会话的 Explorer → 通过进程外系统激活启动应用 → 等待可见编辑器窗口确认就绪。

## Wallpaper Engine 内容库扫描

桌面 UWP 通过 `WallpaperEngineLibrary` 参数组请求 NativeHost 扫描 Steam Workshop 和用户补充目录。扫描时只暂存预览图，导入时按需暂存所选项目的资源，详见 [Wallpaper Engine 导入](wallpaper-engine-import.md)。
