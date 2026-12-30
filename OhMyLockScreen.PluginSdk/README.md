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

## 托管属性（可选）

沿用普通设置类的插件可继续声明 `apiVersion: 1.0.0.0`，无需重新编译。使用托管属性时，在 `manifest.yml` 中声明 `apiVersion: 1.1.0.0`，让旧宿主在安装前识别版本要求。

直接引用包含托管属性源生成器的 UWP SDK。生成器只参与编译。组件或特性的设置类继承 `ManagedObject`，保留 `IComponentSettings` 或 `IFeatureSettings` 接口和已有的 JSON 类型标识。

```csharp
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Models;

[AutoJsonTypeName("dev.example.week.settings")]
public sealed partial class WeekSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty(DefaultValue = 1d, Coerce = nameof(CoerceOpacity))]
    [SchemaAnnotation("周数标记的不透明度。", Minimum = 0, Maximum = 1)]
    public partial double BadgeOpacity { get; set; }

    private static double CoerceOpacity(double value) => OpacityEffectHelper.SanitizeOpacity(value);
}
```

数组默认值需通过 `DefaultValueFactory` 指定静态无参工厂，让每个设置实例获得独立数组。直接向 `DefaultValue` 传入数组会触发 `OMLS003`。

显示控件用 `{x:Bind Settings.BadgeOpacity, Mode=OneWay}` 读取当前生效值。编辑控件用 `{x:Bind Settings.BaseValues.BadgeOpacity, Mode=TwoWay}` 修改基础值。宿主保存场景时只写入基础值。

调用 `settings.SetTemporaryValue(WeekSettings.BadgeOpacityProperty, 0.3d)` 可以临时覆盖显示值。此时给 `settings.BadgeOpacity` 赋值仍会修改基础值，调用 `settings.ClearTemporaryValue(WeekSettings.BadgeOpacityProperty)` 后立即显示最新的基础值。

在仓库根目录使用 PowerShell 7 运行 `./tests/PluginSample/Verify-Sdk.ps1 -VersionSuffix managed`，可从当前源码打包两个 SDK，并用临时 NuGet 源构建示例。脚本将本次打包的版本传给 `OmlsSdkVersion`。单独编译示例时，需通过该属性和 NuGet 源指定对应的本地包，已发布的旧版 SDK 不含此生成器。

## 全信任入口（可选）

可选的全信任入口使用独立的项目，引用同版通用 SDK。将 `futarinoAssemblyEntrance: Week.FutariNo.dll` 添加到清单，在 UWP 项目中添加以下构建依赖。两端均可引用同一个 RPC 契约项目。

```xml
<ProjectReference Include="../Week.FutariNo/Week.FutariNo.csproj"
                  ReferenceOutputAssembly="false"
                  OmlsFutariNo="true" />
```

FutariNo 默认不加载全信任入口。插件在桌面主动调用 `IFutariNoPluginRpc.RequestFutariNoPluginAsync` 申请使用系统集成权限。用户允许并完整重启主应用后，FutariNo 才会加载该入口。
