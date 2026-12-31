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

## 补充决策：应用内 Agent 共用工具注册表

如果应用内插件必须回连 HTTP，用户就要为了进程内调用向其他本机进程开放服务。为保留外部访问开关的独立性，将工具注册表放在 UWP 主应用宿主中，HTTP 只负责对外传输。内置工具和插件工具共用 MCP 的声明、Schema 与参数绑定，Microsoft.Extensions.AI 通过适配层复用这些工具。插件注册时即选择同时提供给两种入口，敏感操作的授权由工具负责。

## 补充决策：插件和 MCP 共用本地 HTTP 服务

插件需要独立于 MCP 的本地回调地址。为避免每个插件分别申请监听权限和维护访问校验，FutariNo 将 `localhost` 和 `127.0.0.1` 的 `/omls/` 前缀绑定到同一队列（默认端口 `24325`），主应用负责回环校验和路由。此决定取代原先只监听 MCP 前缀的约定。插件只能注册固定路径，不能指定监听主机、端口或 HTTP.sys 前缀。

桌面激活时内置根页面和插件路由自动生效，便于在不开启 MCP 的情况下验证本机 HTTP 访问。MCP 作为单独受开关控制的内置路由，保留原有 URL 和协议，即使禁用也保留路径。关闭 MCP 不影响正在处理的插件请求。插件作者负责敏感操作的授权。详见[服务生命周期](../architecture/mcp-and-scripting.md)。

## 后果与约束

- 仅在桌面激活且有有效路由时启动 HTTP 服务。应用内调用也要求主应用存在活动桌面窗口。锁屏激活不启用工具，最后一个桌面窗口关闭时释放队列租约并请求取消应用内调用，同进程再次桌面激活时恢复。
- 系统派生 AppContainer SID 返回空指针时，必须按小写包族名称 UTF-16LE SHA-256 派生并校验管道 SID。
- MCP 工具遥测仅上报规范工具名、状态与错误分类，严禁上报参数、输出或异常文本。
