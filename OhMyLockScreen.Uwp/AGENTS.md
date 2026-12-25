# UWP 启动器约定

- 本项目负责部署和 MSIX 打包。保留单个 Application、原 App ID 与系统锁屏激活声明，Desktop 随包交付。
- 入口负责 UWP 初始化。共用资源与业务注册留在 OhMyLockScreen 类库，场景数据与插件更新由 UWP 端管理。
- 调整包文件时同时验证 Debug 部署布局与 Release 包，核对两个架构的启动器及其运行时配置。
