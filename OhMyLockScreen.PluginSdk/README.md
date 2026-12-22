# OhMyLockScreen.PluginSdk

本 SDK 采用 `LGPL-3.0-only`。支持[独立插件链接例外](https://github.com/HelloWRC/OhMyLockScreen/blob/master/LICENSING.md)的宿主允许插件作者自行选择许可证，包括闭源商业许可。通过公开 SDK 开发的独立插件无需因此公开源码。

完整条款见包内 `licenses/LICENSING.md`、`licenses/COPYING.LESSER` 和 `licenses/LICENSE`。分发组合著作时须按 LGPL 第 4 条保留使用声明、附带许可文本，并满足用户替换兼容库或重新链接等要求。对应源码见[项目仓库](https://github.com/HelloWRC/OhMyLockScreen)，请按包内 `.nuspec` 的 `repository` 提交号查找。

## 使用方法

用 Visual Studio 的 UWP 构建工具编译 .NET 10 类库。设置 `TargetFramework` 为 `net10.0-windows10.0.26100.0`、`UseUwp` 为 `true`，直接引用此包。实现公开的 `PluginBase` 子类，通过 `Initialize` 注册服务、组件、特性、规则或设置页。

在项目目录中提供 `manifest.yml`。插件 ID 的第一个字符必须是小写英文字母，之后可以使用大小写英文字母和数字，以点或连字符分隔。例如 `dev.Example.MyClock`。资源映射保留清单中的大小写。

```yaml
id: dev.example.week
name: 本周周数
version: 1.0.0.0
apiVersion: 1.0.0.0
entranceAssembly: Week.dll
```

SDK 使用清单 ID 生成资源映射，保留程序集名作为资源路径前缀。XAML 优先使用相对链接，图片等静态文件声明为 `Content`。C# 手写资源 URI 应包含映射名，例如 `ms-appx://dev.example.week/Week/Assets/Clock.png`。

编译后在输出目录中获取 `.omls-plugin`。根目录的 `icon.png` 和 `README.md` 自动打包。额外文件通过 `<OmlsPluginFile Include="data.txt" PluginPath="Data/data.txt" />` 指定。可用 `OmlsPluginOutputPath` 覆盖包路径，或设置 `CreateOmlsPlugin=false` 跳过打包。

可选的全信任入口使用独立的项目，引用同版通用 SDK。将 `futarinoAssemblyEntrance: Week.FutariNo.dll` 添加到清单，在 UWP 项目中添加以下构建依赖。两端均可引用同一个 RPC 契约项目。

```xml
<ProjectReference Include="../Week.FutariNo/Week.FutariNo.csproj"
                  ReferenceOutputAssembly="false"
                  OmlsFutariNo="true" />
```

FutariNo 默认不加载全信任入口。插件在桌面主动调用 `IFutariNoPluginRpc.RequestFutariNoPluginAsync` 申请使用系统集成权限。用户允许并完整重启主应用后，FutariNo 才会加载该入口。
