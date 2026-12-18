# ADR-0004：本地 MCP 服务采用 HTTP.sys Split-Queue 与无状态 Streamable HTTP

## 状态

部分被 [ADR-0007](0007-futarino-rpc-host.md) 取代。保留 HTTP.sys Split-Queue 与访问控制，通过 FutariNo RPC 管理 Controller 队列租约。

## 背景

应用需要在桌面编辑态向本地 AI 客户端提供 MCP 接口，但 UWP AppContainer 存在以下限制：
- 不适合引入 ASP.NET Core 托管栈（体积、依赖与沙箱兼容性开销）；
- AppContainer 内无法直接创建 HTTP.sys Server Session 及绑定本地 URL ACL；
- 服务必须严格限定为本机回环、当前用户与本包进程访问，且不得在锁屏视图中运行。

## 决策

- 采用 HTTP.sys Split-Queue 架构：
  - 由 `NativeHost`（`McpHttpQueue` / `--mcp-http-queue`）通过包内管道租约创建仅授权当前用户与本包 AppContainer SID 的 Controller 请求队列，绑定 `http://localhost:24325/omls/mcp/`；
  - UWP 侧 `McpQueueServer` 不依赖 ASP.NET Core，直接调用 `HttpCreateRequestQueue(OPEN_EXISTING)` 打开队列，经 `McpLoopbackGuard` 与 `McpStreamableHttpHandler` 桥接至 `ModelContextProtocol.Core` 的无状态 `StreamableHttpServerTransport`（仅支持 Streamable HTTP）。
- 脚本编辑能力由主应用的 `ScriptService`（Jint）托管，`OhMyLockScreen.Shared` 仅定义抽象接口（`IScriptHostContributor` / `ScriptRegistryExtensions`），不引入 Jint 依赖。

## 后果与约束

- 仅在桌面激活且 `Settings.EnableMcpServer` 开启时启动；锁屏激活完全隔离；所有桌面窗口关闭时可逆释放租约，同进程再次桌面激活时自动恢复。
- 系统派生 AppContainer SID 返回空指针时，必须按小写包族名称 UTF-16LE SHA-256 派生并校验管道 SID。
- MCP 工具遥测仅上报规范工具名、状态与错误分类，严禁上报参数、输出或异常文本。
