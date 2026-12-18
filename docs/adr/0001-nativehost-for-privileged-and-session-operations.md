# ADR-0001：以统一 Full-Trust `NativeHost` 承接特权与会话级能力

## 状态

部分被 [ADR-0007](0007-futarino-rpc-host.md) 取代。全信任边界和遥测隔离继续适用，进程生命周期、跨进程通信及解锁回退策略已调整。两端的本地运行日志现按进程前缀区分，详见[应用日志](../architecture/app-lifecycle.md)。

## 背景

主应用运行在 UWP AppContainer 沙箱及锁屏宿主中，受限于以下平台约束：
- UWP 无法直接触发会话级系统解锁事件 `Local\LockAppHostGlobalUnlockEvent`；
- 无法只读查询当前用户注册表的 `LockAppAumId`；
- 锁屏 UWP 宿主下音频 loopback 采集会被静音；
- 桌面场景编辑器异常时需要独立桌面进程访问 `CLSID_ImmersiveShell`（`IShellExperienceDispatcher`）自动清理残留路由并重新拉起，失败时再提示用户并重启当前会话的 Explorer；
- AppContainer 内无法创建 HTTP.sys Server Session 及 Controller 请求队列。

## 决策

- 通过单一 `full-trust` 扩展打包 `OhMyLockScreen.NativeHost`，按启动参数组路由不同职责（一次性锁屏命令、音频频谱采集、桌面编辑器恢复、本地 MCP HTTP.sys Controller 队列）。
- 各类职责独立管理进程生命周期：一次性命令执行后退出；音频采集与 MCP 队列基于包内管道租约运行，无客户端时自动释放资源并退出。
- `NativeHost` 保持独立诊断文件与日志，不接入 Sentry，不依赖 WPF/WinForms 调度器。

## 共享代码边界

将跨进程协议、平台无关的配置基础设施和通用算法集中到纯 .NET 的 Core。两端引用同一程序集，避免分别编译协议源码时因条件编译而产生差异，也避免将 Shared 的 XAML 和视频依赖带入全信任宿主。主机、配置扩展和服务实例各自属于所在进程，跨进程数据仍通过原有管道或文件传输。

## 后果与约束

- 主应用与 `NativeHost` 之间以包内命名管道为主通信渠道（锁屏解锁在管道异常时回退文件请求）。
- 涉及宿主授权、系统解锁与注册表检测的功能必须通过实机部署验证，不能仅凭模拟测试验收。
