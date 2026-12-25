# ADR-0007 以 FutariNo 统一全信任服务和双向 RPC

## 状态

单客户端连接和退出策略已由 [ADR-0008](0008-desktop-scene-lifetime.md) 取代。

已采用。部分取代 [ADR-0001](0001-nativehost-for-privileged-and-session-operations.md)、[ADR-0004](0004-http-sys-split-queue-mcp-server.md) 和 [ADR-0005](0005-wallpaper-engine-library-nativehost.md) 中的进程与通信方案。

## 背景

原有各项能力分别启动全信任进程，重复实现文件轮询、管道握手、超时和清理。锁屏退场时还需临时拉起进程。主应用的多视图共用一个通用主机，适合在同一生命周期管理连接。桌面窗口恢复需要在主应用退出后继续工作。

## 决策

- 将 NativeHost 更名为 FutariNo。每个主应用主机异步启动一个有独立依赖注入容器的全信任服务宿主。编辑器恢复保留独立的 FullTrust 入口。
- Core 定义两端可互调的服务接口。双方在包内双向管道上使用 StreamJsonRpc，按接口显式注册服务。调用方通过 `AddRpcService<T>()` 获得单例 `DispatchProxy` 转发器，每次调用选用当前连接的 `AlwaysSourceGenerated` 代理。重连无需重建业务服务。
- 常规请求、响应和订阅控制使用 RPC。频谱快照走独立二进制管道，壁纸资源通过本地目录暂存，MCP 继续由 HTTP.sys 队列传递请求，减少大块数据或高频消息对解锁的影响。

## 后果与约束

- 主机运行期间需要保留一个辅助进程。音频采集与 MCP 队列仅在需要时占用资源。断线时释放该会话的资源，宿主故障会影响共享连接上的服务。
- 连接恢复只供后续调用使用。解锁、写入注册表或重启 Explorer 后可能丢失响应，自动重放可能重复触发系统操作。解锁失败时应用按兼容模式退出。
- 管道授权、系统解锁和编辑器恢复需部署后实机验证。具体流程见[锁屏交互与 FutariNo 协作](../architecture/lockscreen-and-futarino.md)。
