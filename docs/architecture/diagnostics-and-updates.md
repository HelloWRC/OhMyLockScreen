# 遥测、诊断与应用内更新

## Sentry 遥测

- 主应用 `OhMyLockScreen` 通过 `App.Sentry.cs` 在通用主机上接入 `Sentry.Extensions.Hosting`（`NativeHost` 未接入 Sentry）。
- 由 `Settings.EnableSentryTelemetry`（默认 `true`）控制：在主机构建前只读探测 `Settings.json` / `.bak`，关闭后下次启动跳过 `UseSentry`，不初始化 Sentry 组件。
- 隐私与脱敏：
  - 默认关闭 `SendDefaultPii`，并复用 `FileLoggerProvider` 对事件、面包屑与结构化日志执行坐标脱敏；
  - 实例唯一匿名 `SentryUid`（GUID）持久化在 `Settings.SentryUid` 中，在主机构建前预读或生成并绑定为 Sentry `User.Id`。
- 异常去重：`Application.UnhandledException` 通过 `ILogEntryFilter` 避开 `SentryLogger` 重复上报，改为由 `SentrySdk.CaptureException` 以 `Application.UnhandledException`（`handled: false`）直接捕获。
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
