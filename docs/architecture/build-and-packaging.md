# 构建、版本与打包

## 构建环境与签名

启动和打包项目为 `OhMyLockScreen.Uwp`。MSIX 仅声明 `App`，交付 UWP、Desktop 和 FutariNo 三个托管程序及各自的运行时配置，另随包交付按目标架构编译的[原生屏保启动器](app-lifecycle.md#windows-屏幕保护程序) `OhMyLockScreen.scr`。两个客户端引用同一 `OhMyLockScreen.dll`，保持旧场景中的程序集标识。类库 XAML 位于 `ms-appx:///OhMyLockScreen/`，应用图片、许可证和清单资产保留包根相对路径。

- 构建需要 UWP / XAML 构建工具、对应 Windows SDK 与 VC++ 14 UWP 运行库 SDK，并沿用项目现有签名配置。
- 主应用与 `NativeStackProbe` 还需要 Visual Studio 的 MSVC x86/x64 编译工具和 C++/WinRT 头文件。`NativeStack.targets` 按目标 RID 构建并打包原生 XAML 异常回调库 `OhMyLockScreen.NativeStack.dll`。
- 从 Visual Studio 开发者命令行使用 `MSBuild.exe OhMyLockScreen.slnx -restore -p:Configuration=Debug -p:Platform=x64` 构建。若 `dotnet build` 集中报告 Shared 中的 `InitializeComponent` 和 XAML 命名元素缺失，先用安装了 UWP 工具的 Visual Studio MSBuild 验证。

## 本机 Debug 的 XAML 增量构建

Windows SDK 10.0.26100.8249 的 UWP XAML 编译器调用 `HashForWinMD` 计算程序集指纹。VS 18 的 VCMeta 14.51 只导出 `SHA256HashForWinMD`，接口不匹配时，即使常规 C# 编译已跳过，XAML 仍会反复生成。可在连续两次无改动构建的 MSBuild 二进制日志中检查 `perfXC_FingerprintCheck` 和 `XamlPreCompile`。

本机可以使用 VS 2022 组件 `Microsoft.VisualStudio.Windows.Build.VcMeta` 17.14.36015.10 中的 `vcmeta.dll` 14.44.35109.1。验证微软包签名、包内文件哈希和 DLL 签名后，在 `%LOCALAPPDATA%\OhMyLockScreen\Build\VcMeta\14.44.35109.1\VC\` 下保留 `bin\vcmeta.dll` 和 `bin\amd64\vcmeta.dll`，无需替换 VS 安装目录的文件。这个兼容配置只用于本地 VS 18、SDK 26100 的 UWP Debug 构建。Release、CI、设计时构建和缺少组件的环境沿用原工具链。

## 版本号规则

- 正式项目默认从当前 `HEAD` 可达的最近本地 Git 标签生成程序集版本，主项目同时设置 MSIX 包版本。
- 标签格式必须为四段无前导零的十进制数字，每段范围 `0`–`65534`；无可达标签时回退为 `0.0.0.0`。
- 程序集信息版本格式为 `版本+完整提交哈希`；关于页与启动日志通过公开 API 展示 `版本-代号-七位提交哈希(分支)`。

## 托管属性源生成器与插件 API

注册[本地 HTTP 路由](../../OhMyLockScreen.PluginSdk/README.md#本地-http-路由)需要宿主插件 API `1.7.0.0`。

注册 [JS 驱动器](../../OhMyLockScreen.PluginSdk/README.md#js-驱动器)、使用 `[JsDriverType]` 生成转换器或直接调用脚本配置接口需要宿主插件 API `1.6.0.0`。使用既有托管属性和通用属性行的插件无需重新编译就可以在编辑器中配置驱动器。

脚本编辑器通过 `JsDriverEditor.targets` 随 UWP 和隔离预览包分发。还原时仅从 BlazorMonaco 提取 Monaco 静态文件。WebView2 按 URL 加载这些文件，打包时跳过其 PRI 索引，避免把模块名中的哈希当成资源限定符。

升级 Monaco 时应核对静态文件与官方 npm 包的一致性、更新随附的许可文件，并用 `RenderingPreview` 验证类型提示和默认停靠高度下的补全菜单。Monaco 0.52.2 在光标下方无法放下全部候选时可能误选空间更小的上方，使菜单只剩一行。

注册[属性窗格搜索索引](../../OhMyLockScreen.PluginSdk/README.md#属性窗格搜索)或使用 `PropertySearch.Key` 需要宿主插件 API `1.5.0.0`。已有托管属性和标准属性行可直接参与搜索，插件无需提高最低 API 版本或重新编译。

注册或调用 [MCP 工具](mcp-and-scripting.md) 需要宿主插件 API `1.4.0.0`。UWP SDK 提供 `ModelContextProtocol.Core` 和 `Microsoft.Extensions.AI.Abstractions` 的编译依赖，运行时与宿主共享类型。其余 Microsoft.Extensions.AI 中间件和模型提供程序由插件按需携带，依赖的抽象版本需与宿主兼容。

使用自动配置界面的元数据、模板注册或组合控件需要宿主插件 API `1.2.0.0`。使用配置项换绑回调、强类型编辑器基类或允许宿主复用插件专用面板时需要 `1.3.0.0`。仅使用原有托管属性的插件仍兼容 `1.1.0.0`。

`OhMyLockScreen.Generators` 是编译期使用的 Roslyn 增量生成器。它在编译器进程中加载，目标为 `netstandard2.0` 和 `AnyCPU`，与应用的目标架构无关。生成器为标有 `[ManagedProperty]` 的 `partial` 属性生成访问器、描述符和基础值视图。

直接编译[托管属性](scene-and-storage.md#托管属性)声明的项目均须加载生成器。主模块、Shared，以及链接模型源码的 `LockScreenLifecycle`、`ComponentBackgroundPreview` 通过 `OutputItemType="Analyzer"` 和 `ReferenceOutputAssembly="false"` 引用它。UWP 的 XAML 预编译和正式编译都需要生成的成员。

只有 UWP 插件 SDK 在 `analyzers/dotnet/cs` 下提供生成器。插件直接引用该包即可编译 `[ManagedProperty]` 声明，运行时由宿主提供 Core 与 Shared。生成器及其编译器依赖不进入 `.omls-plugin`。见[插件声明示例](../../tests/PluginSample/Week/WeekComponent.xaml.cs)及[对应的 XAML 绑定](../../tests/PluginSample/Week/WeekComponent.xaml)。

清单的 `apiVersion` 声明插件需要的宿主 API 版本，与插件自身的 `version`、SDK 的 NuGet 版本分别管理。使用托管属性的插件至少需要 `1.1.0.0`。宿主接受同一主版本且不高于自身支持版本的插件，沿用普通设置类的 `1.0.0.0` 插件无需为此迁移。

## 插件 SDK 的 NuGet 发布

- `OhMyLockScreen.PluginSdk.Core` 提供 Core 编译引用。UWP 使用的 `OhMyLockScreen.PluginSdk` 精确依赖同版通用 SDK，另附 Shared、VideoSurface 编译引用和构建工具。宿主提供运行时程序集，这些库无需分包发布。
- 两个 NuGet 包采用 `LGPL-3.0-only`。`ref/` 下的 DLL 含实现代码，许可范围覆盖三个共享库、SDK 构建任务与源生成器。SDK 包和应用均随附 GPL、LGPL 原文及[宿主独立插件链接例外](../../LICENSING.md)。插件包不含这些宿主程序集，插件作者可自行选择独立插件的许可证。
- 分支推送以最近的版本标签为基础，附加 `-dev<提交总数>-g<七位提交哈希>`，仅发布到 [GitHub Packages](https://nuget.pkg.github.com/HelloWRC/index.json)。哈希用于区分提交总数相同的分支。工作流使用自带的 `GITHUB_TOKEN` 和 `packages: write` 权限。
- 推送符合版本号规则的标签时，仅向 NuGet.org 发布正式包。NuGet 会省略为零的第四段，例如 `0.2.8.0` 对应 `0.2.8`。手动运行应用发布流程不会发布 SDK。
- 发布独立于应用签名和商店草稿。CI 通过 `tests/PluginSample/Verify-Sdk.ps1` 检查生成器仅随 UWP SDK 分发，并从本次打包的本地源编译示例插件，验证托管属性的编译诊断和 XAML 绑定、双入口合包、资源映射及增量构建。验证通过后，依次发布同一份构建产物中的通用和 UWP 包。

### NuGet.org Trusted Publishing

仅正式发布任务具有 `id-token: write` 权限。它在推送前通过 [NuGet/login](https://github.com/NuGet/login) 用 GitHub OIDC 令牌换取短期 API 密钥，两个包共用这次登录，无需保存长期密钥。

1. 打开 [GitHub Environments](https://github.com/HelloWRC/OhMyLockScreen/settings/environments) 中的 `nuget` 环境，在 **Environment variables** 中设置普通变量 `NUGET_USER=HelloWRC`。工作流通过 `vars.NUGET_USER` 读取创建策略的个人 NuGet.org 用户名。建议仅允许匹配 `*.*.*.*` 的标签部署。
2. 在 NuGet.org 的 [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing#github-actions-setup) 中为包所有者创建 GitHub 策略。Repository Owner 填 `HelloWRC`，Repository 填 `OhMyLockScreen`，Workflow File 只填 `build_release.yml`，Environment 填 `nuget`。
3. 将策略的包范围限定为 `OhMyLockScreen.PluginSdk` 和 `OhMyLockScreen.PluginSdk.Core`，允许首次发布和后续版本更新。更改工作流文件名或环境名时，同步更新信任策略。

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
- Release 构建为自有程序集（`OhMyLockScreen.Uwp.dll`、`OhMyLockScreen.dll`、`OhMyLockScreen.Shared.dll`、`OhMyLockScreen.VideoSurface.dll`、`OhMyLockScreen.FutariNo.dll`）启用 ReadyToRun（`PublishReadyToRun=true`、`PublishReadyToRunEmitSymbols=false`），并通过 `ExcludeNonOwnAssembliesFromReadyToRun` 排除第三方依赖与运行时程序集，避免包体膨胀以及与 `PackageFutariNo.targets` 共享依赖路径校验冲突。
- 构建默认剥离 `System.Reactive` 传递引入的 `Microsoft.WindowsDesktop.App` 框架引用，主应用与 `FutariNo` 均不得依赖 WPF/WinForms 调度器。
- 视频库使用 Windows SDK 的 `fxc.exe` 编译并嵌入 HLSL。通过 NuGet 按 RID 引入 FFmpeg UWP 动态库与许可文件，并默认裁掉未使用的 `avfilter` 与 `avdevice` 动态库。包中应只含当前架构的原生 DLL，无需系统安装 FFmpeg。
