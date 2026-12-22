# 构建、版本与打包

## 构建环境与签名

- 构建需要 UWP / XAML 构建工具、对应 Windows SDK 与 VC++ 14 UWP 运行库 SDK，并沿用项目现有签名配置。
- 主应用与 `NativeStackProbe` 还需要 Visual Studio 的 MSVC x86/x64 编译工具和 C++/WinRT 头文件。`NativeStack.targets` 按目标 RID 构建并打包原生 XAML 异常回调库 `OhMyLockScreen.NativeStack.dll`。
- 从 Visual Studio 开发者命令行使用 `MSBuild.exe OhMyLockScreen.slnx -restore -p:Configuration=Debug -p:Platform=x64` 构建。若 `dotnet build` 集中报告 Shared 中的 `InitializeComponent` 和 XAML 命名元素缺失，先用安装了 UWP 工具的 Visual Studio MSBuild 验证。

## 版本号规则

- 正式项目默认从当前 `HEAD` 可达的最近本地 Git 标签生成程序集版本，主项目同时设置 MSIX 包版本。
- 标签格式必须为四段无前导零的十进制数字，每段范围 `0`–`65534`；无可达标签时回退为 `0.0.0.0`。
- 程序集信息版本格式为 `版本+完整提交哈希`；关于页与启动日志通过公开 API 展示 `版本-代号-七位提交哈希(分支)`。

## AppX 布局与实机复测

- 开发环境下的系统锁屏实际运行已注册包的 AppX 布局。
- 普通命令行 Build 不会同步已注册包的 AppX 布局；实机复测前必须执行部署或按构建流程同步布局，并核对运行目录中的程序集版本。

## Microsoft Store 草稿

- 发布工作流将 `.msixupload` 保存为 GitHub Actions 产物 `store_package_x64`，不自动上传到合作伙伴中心。
- 单独运行 `tools/Publish-PartnerCenterDraft.ps1` 仅暂存应用包，不送审。[Microsoft Store CLI 维护者确认](https://github.com/microsoft/msstore-cli/issues/129#issuecomment-5788582823)，通过 API 暂存的新包在草稿中可显示为 `PendingUpload`，此时 Partner Center 网页看不到新包。
- [微软文档](https://learn.microsoft.com/en-us/windows/uwp/monetize/commit-an-app-submission)说明 API `commit` 成功后，Partner Center 才会显示提交的更改。不能据此推断在网页点击送审也会包含 API 暂存的新包。
- 脚本校验通过表示暂存 ZIP 内的同名应用包与本地应用包的 SHA-256 一致。

## 依赖、预编译与视频打包

- 主应用与 FutariNo 共用同一份普通 IL 的 `OhMyLockScreen.Core.dll`。合并发布文件时，同一相对路径的文件必须来自同一源路径。单独对 Core 预编译会改变源路径并触发冲突检查。
- Release 构建为自有程序集（`OhMyLockScreen.dll`、`OhMyLockScreen.Shared.dll`、`OhMyLockScreen.VideoSurface.dll`、`OhMyLockScreen.FutariNo.dll`）启用 ReadyToRun（`PublishReadyToRun=true`、`PublishReadyToRunEmitSymbols=false`），并通过 `ExcludeNonOwnAssembliesFromReadyToRun` 排除第三方依赖与运行时程序集，避免包体膨胀以及与 `PackageFutariNo.targets` 共享依赖路径校验冲突。
- 构建默认剥离 `System.Reactive` 传递引入的 `Microsoft.WindowsDesktop.App` 框架引用，主应用与 `FutariNo` 均不得依赖 WPF/WinForms 调度器。
- 视频库使用 Windows SDK 的 `fxc.exe` 编译并嵌入 HLSL。通过 NuGet 按 RID 引入 FFmpeg UWP 动态库与许可文件，并默认裁掉未使用的 `avfilter` 与 `avdevice` 动态库。包中应只含当前架构的原生 DLL，无需系统安装 FFmpeg。
