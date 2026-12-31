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

## JS 驱动器

已有托管属性会自动支持脚本。插件要注册自己的来源、变换或类型，需在 `manifest.yml` 中声明 `apiVersion: 1.6.0.0`。使用 `OhMyLockScreen.Shared.Abstractions.Services.Scripting` 的契约和 `OhMyLockScreen.Shared.Extensions.Scripting` 的注册方法。

以下示例在 `PluginBase.Initialize` 中提供一个每分钟更新的数据源。将 `MinuteInfo` 和 `MinuteSource` 声明在命名空间顶层。

```csharp
[JsDriverType]
public partial record struct MinuteInfo(int Hour, int Minute);

public sealed class MinuteSource : IJsDriverSource<MinuteInfo>
{
    public MinuteInfo GetValue()
    {
        var now = DateTime.Now;
        return new MinuteInfo(now.Hour, now.Minute);
    }

    public IDisposable Subscribe(Action invalidate)
    {
        var now = DateTime.Now;
        var next = TimeSpan.FromMinutes(1) - TimeSpan.FromTicks(now.Ticks % TimeSpan.TicksPerMinute);
        return TimeProvider.System.CreateTimer(_ => invalidate(), null, next, TimeSpan.FromMinutes(1));
    }
}
```

```csharp
services.AddJsDriverConverter<MinuteInfo.JsConverter>();
services.AddJsDriverSource("useMinute", _ => new MinuteSource(), "本地时分");
services.AddJsDriverTransform<MinuteInfo, string>("formatMinute",
    t => $"{t.Hour:00}:{t.Minute:00}");
```

在文本属性的驱动器里调用这两个函数，Monaco 会提示 `time().hour`、`time().minute` 和 `formatMinute` 的签名。

```javascript
const time = useMinute();
return () => formatMinute(time());
```

- **主动来源**在初始化时通过 `useXXX()` 订阅。传给 `Subscribe` 的回调允许跨线程调用。宿主合并通知后在视图线程调用 `GetValue()`，同轮共享采样结果。返回的 `IDisposable` 应解除事件或释放计时器。避免在读取时阻塞或跨视图共享 XAML 对象。
- **中间变换**只在求值函数调用时执行。多个参数可实现 `IJsDriverTransform`，声明 `Parameters` 和 `ReturnType`，在 `Invoke` 中用 `arguments.Get<T>(index)` 读取参数，再用 `services.AddJsDriverTransform<MyTransform>()` 注册。
- **类型转换**可通过 `[JsDriverType]` 为有无参构造函数的顶层非泛型 `partial` 类或结构体生成嵌套的 `JsConverter`。公开可读写的实例属性和字段从基类到派生类按声明顺序生成首字母小写的 JS 成员与构造参数。重写属性保留原参数位置，隐藏成员造成重名时报告 `OMLS004`。其他结构可自行实现 `JsDriverConverter<T>`。例如上面的类型也支持 `new MinuteInfo(9, 30)`。
- **属性配置**使用 `settings.GetJsDriver(WeekSettings.BadgeOpacityProperty)` 查询。调用 `settings.SetJsDriver(WeekSettings.BadgeOpacityProperty, definition)` 替换 `OhMyLockScreen.Shared.Models.Scripting.JsDriverDefinition`，传 `null` 移除配置。使用 `definition with { Enabled = false }` 可保留脚本并关闭驱动器。

完整示例见 [Week 插件](../tests/PluginSample/Week/Plugin.cs)。[驱动器说明](../docs/architecture/mcp-and-scripting.md#js-属性驱动器)列出了内置来源、变换和脚本执行规则。

## 自动生成特性配置界面

使用编辑器 API 时声明 `apiVersion: 1.2.0.0`。调用 `services.AddFeature<MyFeature>()` 后，宿主为具有托管属性的特性设置生成面板。已通过第二个泛型参数注册的专用控件保持优先。

在设置类中使用 `OhMyLockScreen.Shared.Attributes.Editing` 的标注。未指定顺序时按基类到派生类的属性声明顺序排列，同名小节自动合并。面向用户的描述会在悬停时显示。

```csharp
[ManagedProperty(DefaultValue = true)]
[EditorProperty("启用", Section = "外观")]
public partial bool Enabled { get; set; }

[ManagedProperty(DefaultValue = 0.55)]
[SchemaAnnotation(Minimum = 0, Maximum = 1)]
[EditorProperty("不透明度", Description = "调整内容的透明程度。", Section = "外观")]
[EditorEnabledWhen(nameof(Enabled), true)]
[NumberEditor(Multiplier = 100, Unit = "%", Step = 1, Precision = 1)]
public partial double Opacity { get; set; }
```

上下界使用存储单位，步长和精度使用显示单位。上例中 0.55 显示为 55%，步进一次变为 56%。`Step` 控制箭头、方向键和 Ctrl 拖动的步长，默认为 1。有界滑块默认按轨道实际宽度换算相对位移，使填充边缘跟随鼠标移动。仅在需要固定速度时设置 `Sensitivity`，它指定每个水平逻辑像素对应的显示值增量。

`SliderMinimum` 和 `SliderMaximum` 用存储单位指定滑块的拖动与填充范围，省略时沿用属性上下界。例如 `[NumberEditor(SliderMinimum = -360, SliderMaximum = 360, Unit = "°")]` 将旋转滑块限制在正负一圈以内。键盘输入和箭头步进仍使用 `Minimum` 和 `Maximum`。

普通拖动默认按整数调节，小数步长或不足 10 个显示单位的范围会自动细分。`DragPrecision` 可以单独指定拖动的小数位数，不能超过 `Precision`。例如 `[NumberEditor(Step = 1, DragPrecision = 0, Precision = 2)]` 让字号拖动时只取整数，手动输入仍可保留两位小数。

用 `EditorVisibleWhen` 控制显隐，两种条件均支持 `NotEqual = true`。用 `EditorProperty(Hidden = true)` 排除内部字段。

通过 `OhMyLockScreen.Shared.Controls.Editing.PropertyEditorTemplates` 中的标识选择非默认模板。例如多行文本用 `Template = PropertyEditorTemplates.Multiline`，枚举分段选择用 `Segmented`，字符串文件标识用 `Blob` 并可设置 `FileTypes = new[] { ".png", ".jpg" }`。静态或动态列表使用 `OptionsProvider = typeof(MyOptions)`，提供者实现 `IEditorOptionsProvider`，返回 `EditorOption` 序列，值类型需与属性一致。

在插件初始化时引入 `OhMyLockScreen.Shared.Controls.Editing` 并注册模板。将同名资源放进插件的 `Themes/Generic.xaml`，模板数据上下文为 `PropertyEditorValue`，可双向绑定 `Value`。

```csharp
services.AddPropertyEditorTemplate<string>("dev.example.note", "ExampleNoteTemplate");
```

```xml
<DataTemplate x:Key="ExampleNoteTemplate">
    <TextBox Text="{Binding Value, Mode=TwoWay}" MaxLength="80" />
</DataTemplate>
```

通过 `[EditorProperty("备注", Template = "dev.example.note")]` 使用该编辑器。已有默认模板的类型不会被覆盖。新类型首个默认注册按类型匹配，传入 `useAsDefault: false` 可仅按标识使用。指定模板缺失时保留不可编辑的提示行。

专用 XAML 中可使用 `xmlns:edit="using:OhMyLockScreen.Shared.Controls.Editing"`。省略 `Section` 会生成整个对象。手动插入单行时用 `PropertySection` 共享上下文和列宽，不要再次生成同一属性。

```xml
<edit:PropertyEditor Source="{x:Bind Settings, Mode=OneWay}" Section="外观" />
```

```xml
<edit:PropertySection Source="{x:Bind Settings, Mode=OneWay}">
    <StackPanel>
        <edit:PropertyEditorRow PropertyName="Enabled" />
        <edit:PropertyEditorRow PropertyName="Opacity" />
    </StackPanel>
</edit:PropertySection>
```

### 属性窗格搜索

宿主会自动检索托管属性的显示名与 `EditorProperty.Description`。已有插件无需为此调整清单。标准 `PropertyEditorRow` 可直接定位。没有对应行的专用控件默认定位到整个设置区。标有 `Hidden = true` 的内部字段不会自动进入结果。

要增加匹配文本、索引专用按钮或指定定位区域，在清单中声明 `apiVersion: 1.5.0.0`，并在 UWP 入口的 `Initialize` 中注册。示例见 [Week 插件](../tests/PluginSample/Week/Plugin.cs)。

```csharp
using OhMyLockScreen.Shared.Controls.Editing;

services.AddPropertySearch<WeekProperties, WeekSettings>(
    new(nameof(WeekSettings.BadgeOpacity), "不透明度", Keywords: "淡化周数"),
    new("ResetOpacity", "恢复不透明度", "将周数标记恢复为完全不透明。"));
```

在[专用控件的 XAML](../tests/PluginSample/Week/WeekProperties.xaml) 中给目标元素设置同一个标识。搜索只会定位和高亮，按钮操作仍由用户触发。

```xml
<Button edit:PropertySearch.Key="ResetOpacity"
        Content="恢复不透明度"
        Click="OnResetOpacityClick" />
```

- `TControl` 和 `TSettings` 分别是设置控件及其设置模型的具体类型。控件没有关联设置模型时，使用 `object` 作为 `TSettings`。同一类型组合内的 `Key` 区分大小写且不能重复。注册项只保存文本和标识，尚未添加的特性也能被搜索。
- `Key` 等于托管属性名时，`Name` 指定结果名称，省略 `Description` 可保留原用户描述。`Keywords` 提供额外匹配文本。多个结果指向同一区域时，用 `TargetKey` 指定该区域上的 `PropertySearch.Key`。
- `EditorVisibleWhen` 隐藏的行会引导到条件属性。`EditorEnabledWhen` 禁用的输入仍定位到整行。专用界面可通过 `Prerequisite` 指定目标被隐藏时应定位的另一条索引的 `Key`，用 `Hint` 说明适用条件。多级前置设置应依次指向上一级，避免循环。

### 配置项换绑生命周期

使用下列 API 时在清单声明 `apiVersion: 1.3.0.0`。普通双向绑定模板可以继续使用原有 API。需要取消异步操作、关闭弹窗或自行管理订阅时，可在注册的 DataTemplate 根控件、`PropertyEditorRow.Editor` 或 `Suffix` 上实现 `OhMyLockScreen.Shared.Controls.Editing.IPropertyEditor`。

1. 首次绑定后收到 `OnPropertyChanged(newContext)`。控件可以读取 `Source`、`Property` 和 `Value`，建立本次绑定的订阅。
2. 切换对象、替换编辑器或卸载前收到 `OnPropertyChanging(oldContext)`。在这里解除订阅、关闭弹窗并丢弃未提交的临时输入。回调结束后，宿主取消旧的 `CancellationToken`。
3. 换绑完成后收到新的 `OnPropertyChanged`。同一属性的普通值变化仅更新绑定，不触发生命周期回调。

异步工作启动时捕获当前 `PropertyEditorContext` 和控件的 `Dispatcher`，传递该上下文的取消令牌。完成时切回所属 UI 线程，调用捕获的 `context.TrySetValue(result)`。即使用户从 A 切到 B 再切回 A，过期上下文也会返回 `false`。不要跨异步操作缓存可复用的 `PropertyEditorValue`，或在完成时通过控件当前的 `Context` 提交。

强类型控件可继承 `PropertyEditorBase<T>`，其中 `T` 与托管属性的声明类型一致。使用非泛型中间类作为 UWP XAML 根类型，直接双向绑定 `Value`，宿主会更新基础值并保留临时覆盖。

```csharp
public abstract class OpacityEditorBase : PropertyEditorBase<double>;

public sealed partial class OpacityEditor : OpacityEditorBase
{
    public OpacityEditor() => InitializeComponent();
}
```

允许宿主跨选择复用整个专用配置面板时，面板可实现 `OhMyLockScreen.Shared.Abstractions.Controls.IReusableSettingsControl`。同一面板可能多次收到新的 `DataContext`，继承 `ControlWithSettingsBase<TSettings>` 的面板还会通过 `OnSettingsChanged()` 收到设置替换通知。面板应能清理自己管理的订阅和任务。自动生成的特性面板已由宿主管理。

## 本地 HTTP 路由

需要宿主插件 API `1.7.0.0`。在 UWP 插件入口的 `Initialize` 中调用 `AddHttpRoute`。例如，下面的路由响应 `GET http://localhost:24325/omls/calendar/status`。

```csharp
using OhMyLockScreen.Shared.Extensions.Http;

// 在 Initialize 中注册
services.AddHttpRoute("GET", "/omls/calendar/status", async context =>
{
    await context.Response.WriteBytesAsync(
        200,
        "application/json; charset=utf-8",
        """{"ready":true}"""u8.ToArray(),
        context.RequestAborted);
});
```

- 主应用桌面激活时自动开放，最后一个桌面窗口关闭时停止。支持 `localhost` 和 `127.0.0.1`。可访问 `http://127.0.0.1:24325/omls/` 验证服务。MCP 开关只控制 MCP。**本机其他程序也能调用插件路由**，敏感操作需自行鉴权。避免用 GET 执行有副作用的操作。
- 注册 `/omls/` 下的具体路径。路由按方法和路径精确匹配，忽略大小写和末尾斜杠。查询串不参与匹配。`/omls/` 和 `/omls/mcp` 的所有方法均由宿主保留，同一方法和路径只保留首个注册。建议在路径中包含插件 ID，减少冲突。
- 处理器在线程池运行。通过 `context.RequestServices` 解析本次请求的服务，使用 `Request.QueryString`、`Request.Headers`、`Request.Body` 读取输入。响应可以一次写出，也可以先设置状态码和响应头，再向 `Response.Body` 写入流。首次写入后不能修改响应头。
- 处理器返回前应完成所有读写。将 `context.RequestAborted` 传给异步操作，以便客户端断开或服务停止时及时退出。不要在请求结束后保留上下文、流或作用域服务。

## MCP 工具与应用内 Agent（可选）

使用这些接口时，清单的 `apiVersion` 至少为 `1.4.0.0`。在 UWP 入口的 `Initialize` 中调用 `services.AddMcpTools<CalendarTools>()`，扩展方法位于 `OhMyLockScreen.Shared.Extensions.Mcp`。

```csharp
using System.ComponentModel;
using ModelContextProtocol.Server;

[McpServerToolType]
public sealed class CalendarTools
{
    [McpServerTool(Name = "calendar_is_weekend", ReadOnly = true,
        Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("判断给定日期是否为周六或周日。")]
    public bool IsWeekend(DateOnly date) =>
        date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
}
```

宿主发现公开的 `[McpServerTool]` 方法，按调用创建工具实例和依赖注入作用域。可用构造函数注入插件服务，异步方法应传递 `CancellationToken`。工具名区分大小写，建议加插件前缀。重名时保留先注册的工具，内置工具优先。

注册的工具同时面向应用内 Agent 和开启本地 MCP 服务后的外部客户端。不要注册只供插件内部使用的方法。工具应自行检查输入、权限及是否需要用户确认。只读和破坏性注解用于描述行为，不会自动限制调用。进程内调用没有远程客户端，不应依赖客户端采样或交互请求。

在主应用桌面窗口打开后，可通过构造函数注入 `OhMyLockScreen.Shared.Abstractions.Services.Mcp` 中的两个接口。独立桌面预览、屏保和 FutariNo 不提供这些服务。

```csharp
using Microsoft.Extensions.AI;
using ModelContextProtocol.Protocol;
using OhMyLockScreen.Shared.Abstractions.Services.Mcp;

public sealed class AgentTools(IMcpToolService mcp, IAgentToolProvider agent)
{
    public IReadOnlyList<Tool> Discover() => mcp.GetTools();

    public Task<CallToolResult> GetVersionAsync(CancellationToken token) =>
        mcp.CallToolAsync("get_app_version", cancellationToken: token);

    public ChatOptions CreateOptions() => new() { Tools = [.. agent.GetTools()] };
}
```

`IMcpToolService` 提供原生 MCP Schema、注解和调用结果，调用方应检查 `IsError`。工具名不存在时会抛出 `McpProtocolException`。

`IAgentToolProvider` 返回可直接调用的 `AIFunction`，可从 `AdditionalProperties["mcp.tool"]` 读取原始工具描述。适配器将工具错误转为 `McpException`，将结构化结果作为 `JsonElement` 返回，将截图等多模态结果转换为 `AIContent` 列表。Agent 可以先筛选工具再交给模型。需要自动调用时，请在插件中配置支持工具调用的 `IChatClient` 和对应中间件。

应用内调用无需开启 HTTP 监听。没有活动桌面窗口时，发现结果为空，执行会抛出 `InvalidOperationException`。最后一个窗口关闭会请求取消进行中的调用。

## 全信任入口（可选）

可选的全信任入口使用独立的项目，引用同版通用 SDK。将 `futarinoAssemblyEntrance: Week.FutariNo.dll` 添加到清单，在 UWP 项目中添加以下构建依赖。两端均可引用同一个 RPC 契约项目。

```xml
<ProjectReference Include="../Week.FutariNo/Week.FutariNo.csproj"
                  ReferenceOutputAssembly="false"
                  OmlsFutariNo="true" />
```

FutariNo 默认不加载全信任入口。插件在桌面主动调用 `IFutariNoPluginRpc.RequestFutariNoPluginAsync` 申请使用系统集成权限。用户允许并完整重启主应用后，FutariNo 才会加载该入口。
