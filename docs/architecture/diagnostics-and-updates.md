# 遥测、诊断与应用内更新

## Sentry 遥测

- 主应用 `OhMyLockScreen` 通过 `App.Sentry.cs` 在通用主机上接入 `Sentry.Extensions.Hosting`（`NativeHost` 未接入 Sentry）。
- 由 `Settings.EnableSentryTelemetry`（默认 `true`）控制：在主机构建前只读探测 `Settings.json` / `.bak`，关闭后下次启动跳过 `UseSentry`，不初始化 Sentry 组件。
- 隐私与脱敏：
  - 默认关闭 `SendDefaultPii`，并复用 `FileLoggerProvider` 对事件、面包屑与结构化日志执行坐标脱敏；
  - 实例唯一匿名 `SentryUid`（GUID）持久化在 `Settings.SentryUid` 中，在主机构建前预读或生成并绑定为 Sentry `User.Id`。
- 异常去重：`Application.UnhandledException` 通过 `ILogEntryFilter` 避开 `SentryLogger` 重复上报，改为由 `SentrySdk.CaptureException` 以 `Application.UnhandledException`（`handled: false`）直接捕获。
- 冷启动分段遥测：`StartupTelemetry` 追踪从 `[ModuleInitializer]` 到首屏就绪的完整冷启动链路，以 `app.startup.lockscreen` / `app.startup.editor`（`op = app.startup`）上报 Sentry Transaction、Child Spans、Custom Measurements、Metrics（`app.startup.duration`、`app.startup.total_duration`、`app.startup.stage.duration`）与 Breadcrumb，并在本地日志输出汇总耗时：
  - 主机创建前阶段（模块初始化到 `App` 构造、`App.xaml` 初始化、激活等待、锁屏加载层展示与低优先级渲染让出、多态 JSON 注册、Sentry 预检与 `HostBuilder.Build`）通过高精度计时器采集，并在事务启动后作为 Measurement / Data / Metric 附着；
  - 主机启动与首屏阶段（配置加载、Sentry UID 同步、`SceneService.Initialize` 及是否全量扫描、`IHostedService` 逐服务启动、UI 线程调度、窗口准备、页面导航、窗口激活、页面 `Loaded`、锁屏场景加载/挂载布局/初始背景就绪与超时/低优先级入场揭示、桌面场景列表刷新）作为实时 Child Spans 与 Metrics 记录，并在早期退场、关窗、挂起、退出或启动失败时兜底收尾；
  - 所有标签与属性仅记录低基数枚举、布尔与计数（如 `lifetime`、`startup.activation_kind`、`startup.target_page`、`startup.outcome`、`startup.jit_profile`、`startup.scene_list_scanned`、`startup.background_mode`、`startup.background_timeout`），不含本地路径或用户内容。
- 符号与源码：`OhMyLockScreen` 与 `OhMyLockScreen.Shared` 启用 `DebugType=embedded`，Release 构建启用 Source Link（设置 `SENTRY_AUTH_TOKEN` 时自动启用 `SentryUploadSources`）。
- 测试隔离：`TestEnvironment` 显式置空 `App.SentryDsnOverride` 与 `App.CurrentSentryUid` 以隔离测试遥测。

## 诊断信息与反馈入口

- `DiagnosticService` 统一生成纯文本诊断信息（含应用版本、系统版本、架构、Sentry UID、内存与启动耗时等，不含本地用户路径）以及三类反馈入口链接：
  - Bug 报告模板（自动通过 `diagnostics` 查询参数填充诊断信息）；
  - 功能请求模板；
  - Discussions。
- 由场景管理器工具栏反馈下拉菜单与关于页「遇到问题？」分组（含「查看诊断信息」弹窗）共用。

## Microsoft Store 应用内更新

- 通过 `IStoreUpdateSource` / `WindowsStoreUpdateSource` 封装 Microsoft Store `StoreContext`（`CanSilentlyDownloadStorePackageUpdates`、`GetAppAndOptionalStorePackageUpdatesAsync`、`TrySilentDownloadStorePackageUpdatesAsync`、`TrySilentDownloadAndInstallStorePackageUpdatesAsync`）。
- 由 `AppUpdateService` 编排，在「通用」设置页提供 `AutoCheckUpdates` / `AutoDownloadUpdates`（默认启用；系统不允许自动更新时置灰并跳转 `ms-windows-store://pdp/?ProductId=9PNH2X9K2V25`）。
- 仅在桌面窗口激活时挂载 `AppUpdateToastPresenter`（复用 `ToastMessage` 可变文本/严重级别与 `Content` 原地刷新 `UpdateDownloadProgressContent`，并在进入 `ScenePreviewPage` 时隐藏、返回后按需重建），每窗口打开自动检查一次；锁屏视图完全隔离。
- 部署时机：
  - 强制更新（`Mandatory`）：自动下载后立即落盘并请求部署；
  - 已下载的普通更新：在用户确认重启，或编辑器关闭生命周期（`<rescap:Capability Name="confirmAppClose" />` + `CloseRequested` / `Consolidated` / `Closed` / `ExitAsync`，**不响应 `Suspending`**）时落盘并一次性请求部署。
