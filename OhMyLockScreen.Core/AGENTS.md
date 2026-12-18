# OhMyLockScreen.Core 开发约定

- 保持纯 `net10.0`，不得引用 Windows SDK、UWP、Shared、VideoSurface、Sentry 或 Jint。平台操作由调用方完成。
- 配置读写和多态发现必须能在没有 `IHost` 的进程中工作。转换器与特殊默认值由上层注册，重新发现类型后保留这些扩展。
- 调整共享模型时保持已有 JSON 类型标识及 IPC 格式兼容。跨进程只共享协议定义，各进程独立管理状态和生命周期。
- 使用 `tests/CoreConfiguration` 验证独立配置能力，使用 `tests/LockScreenLifecycle` 验证应用集成。
