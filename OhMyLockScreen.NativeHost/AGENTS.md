# OhMyLockScreen.NativeHost 开发约定

本文件记录全信任原生宿主项目（`OhMyLockScreen.NativeHost.csproj`）的专属开发约定。协作机制详见 `docs/architecture/lockscreen-and-nativehost.md`、`docs/architecture/mcp-and-scripting.md` 与 `docs/adr/0001-nativehost-for-privileged-and-session-operations.md`。

## 进程职责与生命周期

- 由主包同一 `full-trust` 扩展按参数组启动，一次性锁屏命令、音频频谱采集、桌面编辑器恢复与 MCP HTTP.sys 队列各自独立管理进程生命周期。
- 基于管道租约的常驻模式（音频采集、`McpHttpQueue`）在所有客户端释放后必须清理资源并自动退出。

## 依赖与诊断隔离

- 不接入 Sentry，不依赖 WPF/WinForms 调度器（构建默认剥离 `Microsoft.WindowsDesktop.App`）。
- 诊断日志写入各自的专用路径（如 `LocalState/LockScreenProvider/unlock-latency.log`、`LocalState/McpHttpQueue/host.log`），与主应用 `LocalState/Logs` 归档相互隔离。

## 安全与兼容约束

- 锁屏启用检测仅只读查询当前用户注册表 `LockAppAumId`，不在应用内修改系统锁屏配置。
- `McpHttpQueue` 创建的 Controller 队列仅授权当前用户与本包 AppContainer SID；系统派生 SID 返回空指针时，按小写包族名称的 UTF-16LE SHA-256 派生并校验管道 SID。
