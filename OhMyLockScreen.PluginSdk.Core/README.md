# OhMyLockScreen.PluginSdk.Core

本 SDK 采用 `LGPL-3.0-only`。支持[独立插件链接例外](https://github.com/HelloWRC/OhMyLockScreen/blob/master/LICENSING.md)的宿主允许插件作者自行选择许可证，包括闭源商业许可。通过公开 SDK 开发的独立插件无需因此公开源码。

完整条款见包内 `licenses/LICENSING.md`、`licenses/COPYING.LESSER` 和 `licenses/LICENSE`。分发组合著作时须按 LGPL 第 4 条保留使用声明、附带许可文本，并满足用户替换兼容库或重新链接等要求。对应源码见[项目仓库](https://github.com/HelloWRC/OhMyLockScreen)，请按包内 `.nuspec` 的 `repository` 提交号查找。

## 使用方法

在 .NET 10 的 RPC 契约库和 FutariNo 入口项目中引用此包。入口派生自 `PluginBase`，在 `Initialize` 中向宿主提供的 `IServiceCollection` 注册服务。

双向 RPC 使用公开的 `partial interface`，声明 `[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]`。两端分别通过 `AddPluginRpcService<T>(context)` 注入远端接口，通过 `AddPluginRpcTarget<T, TImplementation>(context)` 注册本地实现。

UWP 入口改为直接引用同版 `OhMyLockScreen.PluginSdk`，该包包含通用 SDK 和合包逻辑。
