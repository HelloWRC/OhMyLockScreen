# OhMyLockScreen 项目验收配置

## 1. 项目概况

OhMyLockScreen 是基于 .NET 10 的 Windows UWP 自定义锁屏应用。`OhMyLockScreen/` 提供桌面场景管理器、编辑器、全屏预览与锁屏页面，`OhMyLockScreen.Shared/` 提供场景模型与共享控件，`OhMyLockScreen.FutariNo/` 承担需要全信任宿主的系统交互。

## 2. 环境与启停

- 默认在本机 Windows 开发人员模式下使用 Visual Studio 2026 部署。构建需要 .NET 10 SDK、UWP/XAML 工具、Windows SDK 10.0.26100.0 和 VC++ v14 UWP 运行库，沿用项目签名配置。
- 部署前可在 PowerShell 中用 `Get-Process -Name OhMyLockScreen.Uwp,OhMyLockScreen.Desktop,OhMyLockScreen.FutariNo -ErrorAction SilentlyContinue` 检查已有实例。先确认已有窗口的用途，保留其他会话的工作。
- 用 Visual Studio 打开 [OhMyLockScreen.slnx](../../OhMyLockScreen.slnx)，将 `OhMyLockScreen.Uwp` 设为启动项目，选择 `Debug | x64` 和本地计算机，按 `F5` 部署并运行。结束时按 `Shift+F5` 停止本次调试。
- 主应用启动时自动拉起 FutariNo 服务宿主。重复激活和打开新视图共用该连接，通过场景卡片「在桌面窗口中打开」启动独立预览。退出编辑器后已打开的预览和频谱应继续运行；两个客户端都退出后服务宿主应退出。桌面编辑器窗口恢复使用独立的短时进程。验收可选的本地 MCP 服务时，按[本地 MCP 服务与脚本引擎](../../docs/architecture/mcp-and-scripting.md)核对桌面开关与端点。

## 3. 账户与认证

桌面编辑器和全屏预览直接使用当前 Windows 会话。部署后能进入场景管理器即可开始桌面验收，无需创建或登录应用测试账号。系统锁屏页面负责发起解锁请求，凭据验证由 Windows 完成。

## 4. 验收界面

- **桌面编辑器与全屏预览**通过第 2 节部署的应用进入，在对应窗口检查界面与交互。全屏预览适合检查场景渲染和预览退场。
- **系统锁屏**在用于实机验收的 Windows 测试机上验证。先核对部署版本与锁屏启用状态，再通过 `Win+L` 触发系统激活，观察锁屏展示、解锁请求和 Windows 接管后的结果。

## 5. 状态检查与导航

- 在目标用户的 Windows PowerShell 中查询已注册包。用输出的 `InstallLocation` 定位实际运行的 AppX 布局。

  ```powershell
  Get-AppxPackage -Name HelloWRC.Dev.OhMyLockScreen |
      Select-Object Name, Version, InstallLocation
  ```

- 桌面启动后从场景管理器进入目标场景的编辑器或全屏预览。从应用设置进入“通用”，可查看“替换系统锁屏实现”的状态。包注册与锁屏启用需要分别检查。

## 6. 验证边界

- 自动检查使用模拟宿主和独立临时目录，避免修改真实锁屏配置或本地应用状态。可从仓库根目录运行 `dotnet run --project tests/LockScreenLifecycle/LockScreenLifecycle.csproj`。详见[生命周期测试约定](../../tests/LockScreenLifecycle/AGENTS.md)。
- 修改代码后，普通命令行 Build 不会同步已注册的 AppX 布局。实机复测前重新部署，从第 5 节查到的目录核对实际运行的程序集版本。详见[构建与打包约定](../../docs/architecture/build-and-packaging.md)。
- 宿主授权、系统解锁和 Windows 兼容性均以实机观察为验收依据。仅完成构建、模拟检查或桌面预览时，应将相应系统锁屏结果记为尚未验证。
