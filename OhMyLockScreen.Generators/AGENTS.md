# 托管属性与 JS 驱动器转换器源生成器

- 生成器由编译器加载，保持 `netstandard2.0` 和 `AnyCPU`，不引用宿主、Core、Shared 或 UWP 程序集。Roslyn 依赖不随生成器分发。
- 变更生成成员时，同时检查基类与派生类是否共用基础值视图，以及 UWP 的 XAML 预编译和正式编译。新增或修改诊断时同步维护分析器发布记录。
- 通过[插件 SDK 验证脚本](../tests/PluginSample/Verify-Sdk.ps1)检查本地 NuGet 包中的生成器、示例插件绑定和增量构建。
