# AGENT.md

## 工作规则

- 除非用户明确要求，不要动项目根目录的 README.md。
- 项目采用 .NET 10 + 自包含发布，优先按照 .NET 10 的编码规范写入格式化、人类可读的代码。不要写入压缩代码。
- 界面优先使用 XAML 实现。XAML 可实现的情况下禁止通过 C# 代码声明界面。
- 当且仅当代码的含义不能直接从代码看出，或代码的实现有特殊用意时，添加简短的注释。
- 遵循项目和框架现有约定，优先复用和组合现有组件，尽可能不要重复造轮子或重新实现可通过组合和复用实现的解决方案，尽可能减少修改面。
- 被要求修复缺陷时，请尽可能在能干净实现的情况下修复其根因，而不是做表面修复。
- 如果有不能确定的地方，请询问用户。
- 界面统一使用 XAML 声明；C# 只负责数据、交互逻辑和运行时计算，不在代码中拼装控件树。
- 当被要求通过 Figma 设计稿实现界面时，优先复用和组合控件库和应用中已有可复用的组件。控件属性若使用了主题值，也应该使用对应控件库提供的主题资源，而不是硬编码。
- Figma 设计稿中呈现的 Fluent System Icon 等字体图标版本可能与项目当前安装的不符，此时按字体位点名称的语义匹配，而不是位点本身或外观。
- 在 OhMyLockScreen 中新增或调整界面，且需要自行决定布局、控件组合、视觉样式或交互时使用技能 $omls-uiux-design。已有部分设计参考时，仅对尚未规定的部分应用此技能。
- 当计划使用 `OnPropertyChanged` / `OnPropertyChanging` 实现属性变化监听比较繁复、会产生较多模板代码时，考虑用 ReactiveUI 和 DynamicData 简化。
- 每轮对话完成前尽最大努力验证用户要求的工作是否全部实现。若检出缺陷，请修复。未验证的地方请如实告知用户。
- 严格遵守用户的要求，禁止随意发挥，禁止扩大改动范围，禁止偷工减料。要扩大或舍弃某些设计和实现时，预先和用户沟通确认，说明为什么要这么做，代价和收益有什么，禁止擅自行动。

## 项目知识系统

项目的相关知识和约定存储在以下区域，在进行任务前需要阅读并遵循其中的约定和事实。

- 项目事实：docs/architecture
- 重要架构决策及其原因：docs/adr/
- 项目级开发约定：项目级 AGENTS.md，即 */AGENTS.md；项目级 AGENTS.md 通常位于 `.csproj` 的同级目录下
- 全局开发约定：本 AGENTS.md 文件

在完成任务后，检查是否产生了值得长期保留的项目知识。

- 当项目事实与约定更新时，请同步更新 AGENTS.md 中的内容。AGENTS.md 中应包含且仅包含长期有效的事实与规则，且应保持精简。
- 全局开发约定：更新根目录 AGENTS.md。
- 模块专属约定：更新对应目录的 AGENTS.md。仅为每个有 `.csproj` 的 C# 项目根目录创建其专属 AGENTS.md。
- 子系统设计、运行机制和兼容性知识：更新 docs/architecture/ 中的相关文档。
- 重要架构决策及其原因：记录到 docs/adr/。
- 可复用的操作流程：更新相关 Skill。
- 对于 docs/architecture/** 和 docs/adr/**，每级目录下（含其根目录）都应该维护一个简要的 README.md 索引。

优先更新既有知识，而不是不断追加新条目。发现过时或互相矛盾的知识时，应核实并修正。

不要记录能够直接从代码推导出的实现细节、临时任务进度或未经确认的推测。

## 全局项目事实与构建约定

- 本项目是 Windows UWP 自定义锁屏应用，负责锁屏页面与系统解锁请求；账户凭据验证由 Windows 完成。
- 构建需要 UWP/XAML 构建工具、MSVC x86/x64 编译工具、对应 Windows SDK（含 C++/WinRT 头文件）和 VC++ 14 UWP 运行库 SDK，沿用项目现有签名配置；默认剥离 `Microsoft.WindowsDesktop.App` 框架引用（主应用与 `FutariNo` 均不得依赖 WPF/WinForms 调度器）。
- 正式项目默认从当前 `HEAD` 可达的最近本地 Git 标签（四段无前导零十进制数字，每段 `0`–`65534`）设置程序集与 MSIX 版本，无可达标签时使用 `0.0.0.0`。
- 插件 SDK 的两个 NuGet 包保持同版，分支推送发布测试包到 GitHub Packages，版本标签推送通过 Trusted Publishing 发布正式包到 NuGet.org。详见[构建、版本与打包](docs/architecture/build-and-packaging.md)。
- 两个插件 SDK（含构建任务与源生成器）、Core、Shared 和 VideoSurface 采用 LGPLv3。宿主保留 GPLv3 与独立插件链接例外。引入第三方代码时须核对相应授权，详见[许可范围](LICENSING.md)。
- UWP 和 Desktop 启动器复用 `OhMyLockScreen` 主模块。两个客户端和 FutariNo 各自拥有独立的通用主机，通过 `OhMyLockScreen.Core` 共享平台无关的模型、配置和双向 RPC 接口。UWP 专属框架与序列化扩展保留在 `OhMyLockScreen.Shared`。
- 详细子系统设计、运行机制与兼容性知识见 [docs/architecture/README.md](docs/architecture/README.md)；重要架构决策及其原因见 [docs/adr/README.md](docs/adr/README.md)；模块专属约定见对应 C# 项目根目录的 `AGENTS.md`（`OhMyLockScreen.Uwp/`、`OhMyLockScreen.Desktop/`、`OhMyLockScreen/`、`OhMyLockScreen.Core/`、`OhMyLockScreen.Generators/`、`OhMyLockScreen.Shared/`、`OhMyLockScreen.VideoSurface/`、`OhMyLockScreen.FutariNo/`、`tests/LockScreenLifecycle/`）。

## 验证原则

- 自动检查使用模拟宿主与独立临时目录，避免修改真实锁屏配置。
- 开发锁屏实际运行已注册包的 AppX 布局；命令行 Build 不会同步该布局，实机复测前需部署或按构建流程同步，并核对运行目录中的程序集版本。
- 构建或模拟测试通过不代表 Windows 锁屏集成通过验收；宿主授权、系统解锁及系统兼容性需要实机验证。
