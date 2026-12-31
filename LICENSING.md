# OhMyLockScreen 许可范围

除下列项目和另有许可声明的第三方材料外，本仓库代码按 [GNU GPL 第 3 版](LICENSE)（`GPL-3.0-only`）授权。

## 插件 SDK 与共享库

以下目录及其子目录中的项目代码按 [GNU LGPL 第 3 版](COPYING.LESSER)（`LGPL-3.0-only`）授权。LGPL 第 3 版包含 [GNU GPL 第 3 版](LICENSE) 的条款。

- `OhMyLockScreen.PluginSdk.Core`
- `OhMyLockScreen.PluginSdk`（包括 `Tasks`）
- `OhMyLockScreen.Generators`（插件 SDK 随附的源生成器）
- `OhMyLockScreen.Core`
- `OhMyLockScreen.Shared`
- `OhMyLockScreen.VideoSurface`

此授权覆盖两个 SDK NuGet 包中的上述程序集和构建文件。第三方依赖及素材保留各自的许可证和版权声明。

## Monaco 编辑器

JS 驱动器编辑器使用 Microsoft Monaco Editor 0.55.1 的静态资源。应用包在 `Assets/JsDriverEditor` 中随附原始 [MIT 许可](OhMyLockScreen/Assets/JsDriverEditor/LICENSE.txt) 和[第三方声明](OhMyLockScreen/Assets/JsDriverEditor/ThirdPartyNotices.txt)。

## 独立插件链接例外（GNU GPL 第 3 版第 7 条附加许可）

本例外适用于本版本的 OhMyLockScreen 主应用、FutariNo 和 PluginXamlBridge（合称“宿主”）。

独立插件是通过上述 SDK 的公开接口与宿主交互，且除使用这些接口外并非基于宿主代码创作的作品。继承 SDK 的基类、注册服务或控件、使用插件 XAML 资源和通过插件 RPC 交换数据均属于使用公开接口。

宿主的著作权人允许任何人将宿主与独立插件链接、加载、运行和组合，并分发独立插件或所形成的组合。独立插件作者可以自行选择插件的许可条款，包括与 GPL 不兼容的开源许可证及闭源商业许可。仅因上述交互或组合，无需将独立插件按 GPL 授权或公开其源代码。

分发宿主及其修改版时，仍须对宿主部分遵守 GPL 第 3 版，包括提供宿主的对应源代码。本例外不授予将宿主代码复制到插件并按其他条款分发的权利，也不免除 SDK、共享库和第三方材料各自的许可义务。

按照 GPL 第 3 版第 7 条，分发者可移除此附加许可。使用下游版本时，请核对该版本是否保留本例外。
