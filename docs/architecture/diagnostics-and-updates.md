# 遥测、诊断与应用内更新

## Sentry 遥测

- 主应用 `OhMyLockScreen` 通过 `App.Sentry.cs` 在通用主机上接入 `Sentry.Extensions.Hosting`（`FutariNo` 未接入 Sentry）。
- 由 `Settings.EnableSentryTelemetry`（默认 `true`）控制。主机构建前只读探测 `Settings.json`，文件缺失或内容损坏时再看 `.bak`。用户已关闭遥测，或设置因占用、权限等问题暂时无法读取时，本次启动跳过 `UseSentry`，不初始化 Sentry 组件。
- 隐私与脱敏：
  - 默认关闭 `SendDefaultPii`。事件和面包屑中的经纬度、Windows 用户目录名和 `WpSystem` 用户标识在发送前脱敏，保留诊断所需的文件名。结构化日志的消息或原始参数含这些信息时跳过该条上报。
  - 实例唯一匿名 `SentryUid`（GUID）持久化在 `Settings.SentryUid` 中，在主机构建前预读或生成并绑定为 Sentry `User.Id`。
- `Application.UnhandledException` 通过 `ILogEntryFilter` 避开 `SentryLogger` 重复上报，直接捕获一次事件，机制保留为 `Application.UnhandledException`（`handled: false`）。
- 冷启动分段遥测：`StartupTelemetry` 追踪从 `[ModuleInitializer]` 到首屏就绪的完整冷启动链路，以 `app.startup.lockscreen` / `app.startup.editor`（`op = app.startup`）上报 Sentry Transaction、Child Spans、Custom Measurements、Metrics（`app.startup.duration`、`app.startup.total_duration`、`app.startup.stage.duration`）与 Breadcrumb，并在本地日志输出汇总耗时：
  - 主机创建前阶段（模块初始化到 `App` 构造、首次视图激活时加载 `ApplicationResources.xaml`、激活等待、锁屏加载层展示与低优先级渲染让出、多态 JSON 注册、Sentry 预检与 `HostBuilder.Build`）通过高精度计时器采集，并在事务启动后作为 Measurement / Data / Metric 附着；
  - 主机启动与首屏阶段（配置加载、Sentry UID 同步、`SceneService.Initialize` 及是否全量扫描、`IHostedService` 逐服务启动、UI 线程调度、窗口准备、页面导航、窗口激活、页面 `Loaded`、锁屏场景加载/挂载布局/初始背景就绪与超时/低优先级入场揭示、桌面场景列表刷新）作为实时 Child Spans 与 Metrics 记录，并在早期退场、关窗、挂起、退出或启动失败时兜底收尾；
  - 所有标签与属性仅记录低基数枚举、布尔与计数（如 `lifetime`、`startup.activation_kind`、`startup.target_page`、`startup.outcome`、`startup.jit_profile`、`startup.scene_list_scanned`、`startup.background_mode`、`startup.background_timeout`），不含本地路径或用户内容。
- 符号与源码：`OhMyLockScreen` 与 `OhMyLockScreen.Shared` 启用 `DebugType=embedded`，Release 构建启用 Source Link（设置 `SENTRY_AUTH_TOKEN` 时自动启用 `SentryUploadSources`）。
- 测试隔离：`TestEnvironment` 显式置空 `App.SentryDsnOverride` 与 `App.CurrentSentryUid` 以隔离测试遥测。

## WinRT 原生堆栈

主应用只为缺少托管堆栈的 `Application.UnhandledException` 补充原生帧。原生回调须先于首个托管处理器注册，否则 CsWinRT 合并处理器后可能先进入 C#。各 UI 线程分别保存当前事件的分发栈。主应用不安装 VEH，不读取其他进程，也不生成转储。

- `native_stack_source=winrt_origin` 表示来自 CsWinRT 保留的受限错误对象。主应用核对 HRESULT，不取走线程的 COM 错误信息。
- `native_stack_source=xaml_dispatch` 表示原始帧不可用时，改用当前线程上同一 XAML 事件的分发栈。布局循环常需结合布局变更记录排查，分发栈无法证明是哪次修改导致循环。
- 本地采集独立于 Sentry 遥测开关。每条异常 Toast 保存本次采集的堆栈文本，复制详细信息和 GitHub Issue 的 `stacktrace` 字段都包含来源和按最近调用在前排列的 `模块名+偏移量`，不含进程绝对地址。Issue 链接超长时为原生帧保留空间，剪贴板不受链接长度限制。
- 回调内完成采集，启动早期的异常随原事件排队。通过 `SentryHint` 将快照传给 `BeforeSend`，仅填充最外层异常的空栈。帧按从最早到最近排列，保留事件的 .NET 平台，每帧标记为 `native`。按模块基址合并 [PE 调试镜像](https://develop.sentry.dev/sdk/data-model/event-payloads/debugmeta/)，只使用文件名，不发送文件路径或 CsWinRT 对象。系统模块的符号化依赖 Sentry 的 [Microsoft 符号源](https://docs.sentry.io/platforms/native/data-management/debug-files/symbol-servers/) 和对应版本的 PDB。

调试页面的「原生堆栈测试」通过系统异常分发触发真实的 `Application.UnhandledException`。WinRT 错误与 XAML 解析失败用于检查 `winrt_origin`，布局循环用于检查 `xaml_dispatch`。启用遥测时，这些操作会沿用正常的 Sentry 上报流程。测试错误上报后必须清理线程的 WinRT 错误状态，避免后续 XAML 异常复用上一次的错误对象。

### 独立验证

[`tests/NativeStackProbe`](../../tests/NativeStackProbe) 是独立的 x64 UWP 测试包，不连接 Sentry 或 FutariNo。从 x64 Visual Studio Developer PowerShell（PowerShell 7.4+）运行以下命令。脚本按需注册测试包，报告写入该包的 `LocalState\probe.txt`。

```powershell
MSBuild.exe tests/NativeStackProbe/NativeStackProbe.csproj -restore -p:Platform=x64 -p:Configuration=Debug
./tests/NativeStackProbe/Run.ps1
./tests/NativeStackProbe/Run.ps1 -NativeDispatch -FirstChance -CompareDesktop
```

- 默认在 AppContainer 内对比线程错误对象和 CsWinRT 保存在 `Exception.Data["__RestrictedErrorObjectReference"]` 中的引用。后者是投影实现细节。读取前核对 HRESULT，保留并恢复线程的 COM 错误信息。即使 [RoInspectCapturedStackBackTrace](https://learn.microsoft.com/windows/win32/api/roerrorapi/nf-roerrorapi-roinspectcapturedstackbacktrace) 返回成功，帧数也可能为零。微软仅声明支持桌面应用。[RoGetMatchingRestrictedErrorInfo](https://learn.microsoft.com/windows/win32/api/roerrorapi/nf-roerrorapi-rogetmatchingrestrictederrorinfo) 遇到不匹配的 HRESULT 会创建新错误对象，不能据此认定找到原始栈。
- `-CompareDesktop` 让桌面端在限定时间内对照本次启动的测试进程的线程栈记录。两端读到的线程错误都可能属于先前的调用。只有异常对象仍持有错误引用时，线程状态清空后仍可通过该引用尝试读取。
- `-NativeDispatch` 检查主应用的 C++/WinRT 回调和 Sentry 帧转换，使用真实的 XAML 布局循环触发分发栈兜底。
- `-FirstChance` 在测试进程内临时开启 `RO_ERROR_REPORTING_FORCEEXCEPTIONS`，通过原生 VEH 观察当前 UI 线程最近一次 WinRT 错误通知。相同 HRESULT 只表示候选关联。此选项改变进程异常行为，独立于原生 XAML 回调。

## 诊断信息与反馈入口

- `DiagnosticService` 统一生成纯文本诊断信息（含应用版本、系统版本、架构、Sentry UID、内存与启动耗时等，不含本地用户路径）以及三类反馈入口链接：
  - Bug 报告模板（自动通过 `diagnostics` 查询参数填充诊断信息）；
  - 功能请求模板；
  - Discussions。
- 由场景管理器工具栏反馈下拉菜单与关于页「遇到问题？」分组（含「查看诊断信息」弹窗）共用。

## 帧率指示器

指示器统计 Windows Graphics Capture（WGC）捕获到的目标视觉树合成帧，无法据此确认显示器实际呈现了多少帧。指示器自身位于捕获范围外，以免刷新读数时产生额外样本。

即使只读取时间戳，直接捕获整页也会增加合成开销，尤其会干扰带亚克力和动态视差的场景。采样器用固定为 1×1 的 `RedirectVisual` 引用目标视觉树，帧池与重定向目标等大，不随窗口缩放。不要把整页缩放进该区域，这仍会引入整页绘制开销。验证时应让采样区域以外的局部元素单独做合成动画，确认窗口调整大小前后都能持续采样，动画停止后能恢复空闲。

WGC 默认最短更新间隔可能限制高刷新率采样。实测在 165 Hz 环境下，默认 16 ms 间隔使连续动画读数降至约 55 FPS，设为零仍可能受限。支持 `GraphicsCaptureSession.MinUpdateInterval` 时请求 1 ms，否则沿用系统默认值。验证高刷时应使用真实合成动画，模拟时间戳无法检出捕获限速。

数值反映最近一秒的平均表现。持续等待新帧时，颜色还会反映当前停顿，因此高刷场景下即使平均帧率仍高也可能提示卡顿。静态画面和持续停帧都可能导致捕获停止，归零只表示近期没有新样本。

稳定满帧时收起 FPS。掉帧方块保留近期抖动的提示，卡顿缓解后从左向右逐格淡出。即使 FPS 已收起或捕获进入空闲，方块也会完成淡出，重新开始捕获时才清空。

满帧以窗口所在屏幕的刷新率为准。桌面预览与副屏锁屏的 XAML 岛须使用各自宿主的 HWND，避免误用同线程 CoreWindow 所在的屏幕。无法取得刷新率时保留 FPS。

## 回环代理警告

桌面窗口打开和 Windows 通知网络状态变化时，应用按目标站点查询系统代理，以兼容 PAC 分流规则。只有检测到回环代理才从 UWP 进程发起 HTTPS 探测。微软站点和天气服务均无法连接时，每个桌面窗口提示一次，警告保留至用户手动关闭。站点返回的 HTTP 错误也可证明连接已建立，代理要求身份验证的响应除外。

探测沿用应用的默认代理路径，不修改系统代理或回环豁免。锁屏视图不发起检测，也不显示这条警告。

## Microsoft Store 应用内更新

- 通过 `IStoreUpdateSource` / `WindowsStoreUpdateSource` 封装 Microsoft Store `StoreContext`（`CanSilentlyDownloadStorePackageUpdates`、`GetAppAndOptionalStorePackageUpdatesAsync`、`TrySilentDownloadStorePackageUpdatesAsync`、`TrySilentDownloadAndInstallStorePackageUpdatesAsync`）。
- 由 `AppUpdateService` 编排，在「通用」设置页提供 `AutoCheckUpdates` / `AutoDownloadUpdates`（默认启用；系统不允许自动更新时置灰并跳转 `ms-windows-store://pdp/?ProductId=9PNH2X9K2V25`）。
- 仅在桌面窗口激活时挂载 `AppUpdateToastPresenter`（复用 `ToastMessage` 可变文本/严重级别与 `Content` 原地刷新 `UpdateDownloadProgressContent`，并在进入 `ScenePreviewPage` 时隐藏、返回后按需重建），每窗口打开自动检查一次；锁屏视图完全隔离。
- 部署时机：
  - 强制更新（`Mandatory`）：自动下载后立即落盘并请求部署；
  - 已下载的普通更新：在用户确认重启，或编辑器关闭生命周期（`<rescap:Capability Name="confirmAppClose" />` + `CloseRequested` / `Consolidated` / `Closed` / `ExitAsync`，**不响应 `Suspending`**）时落盘并一次性请求部署。
