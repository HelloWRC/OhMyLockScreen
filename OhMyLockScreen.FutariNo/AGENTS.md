# OhMyLockScreen.FutariNo 开发约定

全信任宿主的协作机制详见 [锁屏交互与 FutariNo 协作](../docs/architecture/lockscreen-and-futarino.md)、[本地 MCP 服务](../docs/architecture/mcp-and-scripting.md) 与 [ADR-0007](../docs/adr/0007-futarino-rpc-host.md)。

## 进程职责与生命周期

- `ServiceHost` 随主应用的通用主机启动，通过双向 RPC 提供服务。UWP 与 Desktop 独立握手，按客户端释放会话资源，最后一个客户端退出后结束宿主。音频采集和 MCP 队列按需启停，资源释放不结束共享宿主。
- `EditorWindowRecovery` 必须能在发起请求的主应用退出后独立运行。该入口不依赖服务宿主或 RPC 连接。
- 系统解锁独立于耗时业务。解锁、注册表写入和 Explorer 重启等已提交的操作不得自动重放。

## 依赖与诊断隔离

- 通过本进程的依赖注入容器使用 Core 中声明的接口，不依赖 UWP 的 Shared 或已初始化的 `IAppHost.Host`。注册表访问、系统互操作和管道授权留在宿主内。
- 不接入 Sentry，不依赖 WPF/WinForms 调度器（构建默认剥离 `Microsoft.WindowsDesktop.App`）。
- 常规日志通过 `ILogger` 和 Core 的 `FileLoggerProvider` 写入 `LocalState/Logs/log.futarino-*.log`，仅归档本进程类型的文件。解锁延迟、MCP 队列等专用诊断保留原路径。不得记录握手凭据或 RPC 参数内容。

## 安全与兼容约束

- 仅在系统支持按键排除注册表虚拟化且用户主动切换时写入当前用户的 `LockAppAumId`。启用前在宿主内复检系统环境，禁用不受 UAC 和令牌筛选限制。切换后仅修复本应用的激活路由，重启资源管理器必须经用户确认。
- 服务和频谱管道须核对当前用户、会话、本包 AppContainer SID 与当前客户端进程 ID。系统派生 SID 返回空指针时，按小写包族名称的 UTF-16LE SHA-256 派生。MCP Controller 队列仅授权当前用户与本包 AppContainer SID。
- 全信任插件只由 `ServiceHost` 从独立核验且已授权的整包副本加载。授权记录不得放在 UWP 可读写的目录。禁止通过 RPC 接受授权结果、程序集路径或待执行类型。锁屏期间不弹窗、不排队，重连不得提前应用新授权。
