# 本地 HTTP 服务、MCP 与脚本引擎

## HTTP.sys Split-Queue 架构与生命周期

主应用的根页面、插件 HTTP 路由和 MCP 共用一个 HTTP.sys 请求队列，无需 ASP.NET Core。

- FutariNo 担任 Controller。主应用通过 [RPC](lockscreen-and-futarino.md) 申请和释放队列租约，连接断开时由宿主清理。同一 URL 组绑定 `http://localhost:{port}/omls/` 和 `http://127.0.0.1:{port}/omls/`，默认端口为 `24325`。队列仅授权当前用户与本包 AppContainer SID。系统派生 SID 返回空指针时按小写包族名称的 UTF-16LE SHA-256 派生。诊断日志沿用 `LocalState/McpHttpQueue/host.log`。
- UWP 主应用担任 Worker。通过 `HttpCreateRequestQueue(OPEN_EXISTING)` 打开队列，不在 AppContainer 内创建 HTTP.sys server session。所有路由在匹配前统一校验回环连接、Host 和 Origin。请求各自拥有服务作用域和取消令牌。队列访问控制不会对 HTTP 客户端进行身份认证。
- 主应用桌面激活时启动监听。内置 `GET /omls/` 返回固定的 HTML 验证页，即使未加载插件且 MCP 已关闭也可访问。已加载插件的路由自动启用。`Settings.EnableMcpServer` 默认关闭，只控制内置的 `POST /omls/mcp`，它通过 `ModelContextProtocol.Core` 的无状态 `StreamableHttpServerTransport` 处理请求。禁用 MCP 会取消该路由的请求，其他路由继续使用原队列。
- 锁屏激活、独立 Desktop 和屏保不启动 HTTP 服务。最后一个主应用桌面窗口关闭时停止服务并释放租约；同进程再次桌面激活时按需恢复。连接丢失后在重连时按当前路由重新申请。

插件通过 [UWP 插件 SDK](../../OhMyLockScreen.PluginSdk/README.md#本地-http-路由) 的 `AddHttpRoute` 注册固定路径。按方法与路径匹配，忽略大小写、尾部斜杠和查询串。内置路径即使关闭也不允许插件占用，其他冲突按注册顺序保留首项。未知路径返回 404，已知路径的方法不匹配时返回 405 和 Allow。

## 工具注册与应用内 Agent

UWP 主应用在同一个依赖注入容器中注册内置工具和普通插件工具。插件在初始化时调用 `AddMcpTools<T>()`，只有成功加载的插件会提交注册。工具名区分大小写，先注册者优先，内置工具不能被同名插件工具替换。工具发现不创建工具实例。每次调用有独立作用域，可注入插件服务和宿主服务。

HTTP 入口、`IMcpToolService` 和 Microsoft.Extensions.AI 的 `IAgentToolProvider` 共用同一批工具及参数绑定。应用内调用不需要 HTTP.sys 或 FutariNo 队列租约。`EnableMcpServer` 仅控制 MCP 的外部访问。最后一个主应用桌面窗口关闭时，停止应用内发现和调用并请求取消执行中的操作。再次桌面激活时恢复。独立 Desktop 和 FutariNo 宿主不注册这两个接口。

通过插件 API `1.4.0.0` 引入的工具会同时对应用内和外部客户端可见。行为注解不能代替授权检查。工具声明、发现与调用示例见 [UWP 插件 SDK](../../OhMyLockScreen.PluginSdk/README.md)。

## 内置 MCP 工具能力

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
- 用 `omls.patch` 更新节点的 `Settings` 时，带 `$type` 的对象按完整设置还原。省略 `$type` 时就地更新原设置，`$jsDrivers` 按属性的 JSON 名称合并，未指定的脚本和开关保持不变。将单个驱动器设为 `null` 会移除该项，将整个 `$jsDrivers` 设为 `null` 会清空该对象的驱动器。

## JS 属性驱动器

驱动脚本的正文是一个同步函数体。初始化时用 `useXXX()` 声明来源，返回一个无参求值函数。下例让不透明度在静音时为零，其他时候随音量变化。

```javascript
const volume = useVolume();
const muted = useMuted();
return () => muted() ? 0 : clamp(volume() * 0.3, 0, 1);
```

上例没有订阅基础值。修改输入框只会更新基础值和持久化配置。要让用户设定值参与计算，初始化时声明 `const value = useValue();`，在闭包中调用 `value()`。该调用始终读取基础值，可避免驱动结果反馈给自身。

| 来源 | 每次调用返回的读数 |
|---|---|
| `useValue()` | 当前托管属性的基础值，类型跟随选中的属性 |
| `useVolume()`、`useMuted()` | 0 到 1 的系统音量、布尔静音状态 |
| `useBattery()`、`useCharging()` | 0 到 1 的电量、布尔充电状态 |
| `useTime()` | 每秒更新的 Unix 毫秒数，可传给 `new Date()` |
| `useFrameTime()` | 按帧更新的 Unix 毫秒时间戳，跟随系统时间调整 |
| `useSceneTime()` | 场景运行的毫秒数，按帧更新，不受系统时间调整影响 |
| `useNetwork()` | 连接状态、名称、网络类型和信号格数 |
| `useMedia()` | 媒体会话、播放状态、标题、艺术家、专辑、位置和时长，时间单位为秒 |
| `useSpectrum()` | 从低频到高频的 64 个线性幅值，静音或没有数据时回落至零 |

数值变换有 `clamp`、`lerp`、`map`、`easeIn`、`easeOut`、`easeInOut`。颜色变换有 `rgba`、`hexColor` 和 `mixColor`，通道范围为 0 至 255，十六进制格式为 `#RRGGBB` 或 `#AARRGGBB`。颜色、纯色画刷、二维至四维向量、点、尺寸、矩形、边距、圆角都可以使用同名 JS 构造函数。枚举用成员名表示，日期与时长用毫秒数表示。

### 持续动画

时间和函数驱动器都在初始化时返回一个读取函数，可直接交给宿主。例如，让不透明度每两秒在 20% 到 100% 之间往复变化。

```javascript
return useSin(2000, { min: 0.2, max: 1 });
```

五种周期函数都按场景运行时间计算。第一个参数 `periodMs` 为正的有限毫秒数。第二个参数是可选对象，`min` 和 `max` 分别默认为 `-1` 和 `1`，`min` 不能大于 `max`。`phase` 表示提前的周期比例，默认为 `0`，例如 `0.25` 表示提前四分之一个周期。

| 函数 | 零相位时的一个周期 |
|---|---|
| `useSin`、`useCos` | 正弦从中点上升，余弦从最大值下降 |
| `useTriangle` | 从最小值匀速上升到最大值，再匀速返回 |
| `useSawtooth` | 从最小值匀速上升，周期结束时回到起点 |
| `useSquare` | 前半周期取最大值，后半周期取最小值 |

`useLinear(speed, initial)` 从场景开始时的 `initial`（默认 `0`）按每秒 `speed` 的变化量持续变化，允许负速度。需要循环时可在求值函数内取余。例如，每秒旋转 90 度，四秒转一圈。

```javascript
const angle = useLinear(90);
return () => angle() % 360;
```

### 生命周期与求值

场景呈现器加载后启动驱动器，同一场景实例的多个呈现器共享订阅和场景时间。启用或替换脚本时立即求值，读取当前进度。场景隐藏期间计时继续，逐帧求值暂停。恢复可见时直接读取当前进度。独立预览重新加载场景后从零计时。

所有参与计算的驱动器按所属视图的帧时钟提交。音频频谱、媒体、系统状态、插件来源和自定义脚本的 `useValue()` 等通知会合并到下一个允许提交的帧。每批只读取各来源的最新值一次，每条受影响的脚本最多求值一次。同一闭包内重复读取返回同一份 JS 快照。仅依赖事件的脚本在没有变化时不会逐帧执行。默认透传脚本仍在编辑基础值时同步更新。替换设置、移除节点和卸载最后一个呈现器时会释放相应的订阅。

「设置 → 通用 → 驱动器动画帧率」可分别设置接电和使用电池时的档位，支持跟随屏幕刷新率、60 fps 或 30 fps。接电默认跟随刷新率，使用电池默认 30 fps。档位只影响驱动器提交频率，切换档位或跳帧时动画仍按经过的时间推进。

电源切换根据外部供电状态判断，插电且已充满、没有电池或电源状态不可用时使用接电档。各进程分别监听供电变化。独立桌面预览在进程启动时读取两个档位，已打开的预览需要重启该进程才能读取修改后的设置。

每个脚本的闭包和全局变量按属性隔离，相同源码可以共享解析结果。默认透传脚本直接沿用基础值对象，保留复杂画刷等资源的身份。驱动器只通过声明的来源、变换和转换器交换数据，不提供 `run_script` 的 `omls` 管理接口或 CLR 对象访问。宿主限制时间、语句数、内存分配、递归和数组长度。

错误只影响对应属性。初始化失败或超过执行限制时停止这一绑定，修改脚本或重新启用后再初始化。普通求值异常清除本次覆盖，下次输入变化时可以恢复。参见[保存格式](scene-and-storage.md#js-驱动器配置)、[编辑面板](scene-editor.md#js-驱动器面板)与[插件扩展](../../OhMyLockScreen.PluginSdk/README.md#js-驱动器)。

## MCP 遥测

- HTTP `tools/call` 的 `CallToolFilter` 和应用内工具调用共用 `McpToolSentryTelemetry`，向 Sentry 上报 `mcp.tool.calls` / `mcp.tool.duration` 指标、`mcp.server` 事务与 `mcp.tool` 面包屑。
- 仅记录规范工具名（未匹配工具归一化为 `unknown`）、成功/失败状态与错误分类，不记录参数、输出或异常文本。
- MCP SDK 自带的日志可能含原始工具名与参数绑定异常。Sentry 的事件过滤器与结构化日志回调是两条独立路径，均排除该 SDK 的原始日志，保留宿主的规范化调用记录。
