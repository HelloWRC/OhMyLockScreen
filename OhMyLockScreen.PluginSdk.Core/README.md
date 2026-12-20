# OhMyLockScreen.PluginSdk.Core

在 .NET 10 的 RPC 契约库和 FutariNo 入口项目中引用此包。入口派生自 `PluginBase`，在 `Initialize` 中向宿主提供的 `IServiceCollection` 注册服务。

双向 RPC 使用公开的 `partial interface`，声明 `[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]`。两端分别通过 `AddPluginRpcService<T>(context)` 注入远端接口，通过 `AddPluginRpcTarget<T, TImplementation>(context)` 注册本地实现。

UWP 入口改为直接引用同版 `OhMyLockScreen.PluginSdk`，该包包含通用 SDK 和合包逻辑。
