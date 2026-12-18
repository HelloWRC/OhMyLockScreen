# OhMyLockScreen.Core 开发约定

- 保持纯 `net10.0`，不得引用 Windows SDK、UWP、Shared、VideoSurface、Sentry 或 Jint。平台操作由调用方完成。
- 配置读写和多态发现必须能在没有 `IHost` 的进程中工作。转换器与特殊默认值由上层注册，重新发现类型后保留这些扩展。
- 调整共享模型时保持已有 JSON 类型标识及频谱二进制格式兼容。跨进程服务接口放在 `Abstractions/Services`，双方通过 `AddRpcService<T>()` 注入远端接口，各进程独立管理状态和生命周期。
- RPC 接口使用 `[JsonRpcContract]` 和 `[GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]`，方法名在同一端点内唯一，返回 `Task` 或 `ValueTask`（可带结果），取消令牌放在最后。断线后禁止自动重放已提交的调用。
- 使用 `tests/CoreConfiguration` 验证独立配置能力，使用 `tests/LockScreenLifecycle` 验证应用集成。
