# 本地 MCP 服务与脚本引擎

## HTTP.sys Split-Queue 架构与生命周期

- 本地 MCP 服务采用 HTTP.sys Split-Queue 模式，不依赖 ASP.NET Core：
  - **FutariNo 担任 Controller**。主应用通过 [RPC](lockscreen-and-futarino.md) 申请和释放队列租约，连接断开时由宿主清理。队列仅授权当前用户与本包 AppContainer SID，绑定 `http://localhost:24325/omls/mcp/`。当系统派生 SID 返回空指针时，按小写包族名称的 UTF-16LE SHA-256 派生。诊断日志写入 `LocalState/McpHttpQueue/host.log`。
  - **Worker 侧（UWP 主应用）**：仅在桌面激活且 `Settings.EnableMcpServer`（默认 `false`）开启时启动。`McpQueueServer` 通过 `HttpCreateRequestQueue(OPEN_EXISTING)` 打开队列（AppContainer 内不创建 HTTP.sys server session），经 `McpLoopbackGuard`（路由前校验回环连接、`Host` 与 `Origin`）和 `McpStreamableHttpHandler` 直接桥接至 `ModelContextProtocol.Core` 的无状态 `StreamableHttpServerTransport`（仅支持 Streamable HTTP）。
- 锁屏激活不启动 MCP 服务。
- 所有桌面窗口关闭时（`CloseRequested` / `Consolidated` / `Closed`）可逆停止 MCP 运行时并释放队列租约；同进程再次桌面激活时自动恢复。

## MCP 工具能力

- **应用信息**：`get_app_version`。
- **注册表发现**：`list_components`、`list_features`、`list_rules`。
- **JSON Schema 导出**：`get_schema_component`、`get_schema_feature`、`get_schema_rule`、`get_schema_scene`，由 `[SchemaAnnotation]` / `[Description]`、多态发现与自定义画刷/值类型转换驱动，且不实例化设置类。
- **脚本编辑**：`run_script`。
- **资产导入**：`upload_blob`（Base64 资产导入）。
- **实时渲染截图**：`get_screenshot`，默认按当前逻辑分辨率或自定义 `(width, height)` 离屏渲染 PNG，不写入 `Blobs/`。

## Jint 脚本引擎

- `ScriptService`（`IScriptService`）通过 Jint 托管执行脚本，仅暴露白名单 CLR 类型、插件注册抽象与 `omls` API。
- `OhMyLockScreen.Shared` 不引入 Jint 依赖，通过 `IScriptHostContributor` 与 `ScriptRegistryExtensions` 提供插件注册抽象。
- 脚本执行经 `SceneEditorSessionService` 串行调度至桌面 UI 线程。
- 直接读取[托管属性](scene-and-storage.md#托管属性)得到生效值。向 `omls.toJson` 传入完整模型，或从脚本返回完整模型时，宿主按基础值序列化。`omls.patch` 对托管属性整体赋值，避免修改临时对象或绕过基础值通知。

## MCP 遥测

- MCP `tools/call` 通过 `CallToolFilter` 经 `McpToolSentryTelemetry` 向 Sentry 上报 `mcp.tool.calls` / `mcp.tool.duration` 指标、`mcp.server` 事务与 `mcp.tool` 面包屑。
- 仅记录规范工具名（未匹配工具归一化为 `unknown`）、成功/失败状态与错误分类，不记录参数、输出或异常文本。
