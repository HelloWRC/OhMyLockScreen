---
name: omls-uiux-design
description: >-
  在 OhMyLockScreen 中新增或调整界面，且需要自行决定布局、控件组合、视觉样式或交互时使用。
  已有部分设计参考时，仅对尚未规定的部分应用此技能。
---

# OMLS 项目级 UI/UX 设计规范

OMLS 的界面基于 Fluent 2，使用 UWP、WinUI 2 和 Community Toolkit。用户提供的设计参考优先。

**遵循以下核心准则：**

- 遵循 Fluent 2 规范，除非用户另有要求。
- 复用现有组件
- 少即是多

## 遵循 Fluent 2 规范

按当前任务选择参考资料。

- [Windows 设计原则](./references/design/design-principles.md)涵盖颜色、层级、形状、材质和排版。
- 调整窗口大小或内容布局时，参阅[响应式布局](./references/design/layout/responsive-design.md)和[断点](./references/design/layout/screen-sizes-and-breakpoints-for-responsive-design.md)。
- 设计状态变化或页面切换时，参阅[动效](./references/design/signature-experiences/motion.md)。

指南中的示例涵盖多个 Windows UI 平台。采用示例中的控件、API 或主题资源前，核对项目当前引用的 UWP、WinUI 2 和 Toolkit 版本。

## 复用现有组件

先找应用中最接近的页面或控件，沿用其 XAML 结构、样式和主题资源。例如，[常规设置页](../../../OhMyLockScreen/Views/SettingsPages/GeneralSettingsPage.xaml)使用 `SettingsCard` 呈现单项设置，并用 `SettingsExpander` 组合相关项。

优先直接复用项目或已引用控件库提供的组件。单个控件无法满足需求时，先尝试用 XAML 组合已有控件；组合仍无法表达所需行为时，再实现新控件。

## 少即是多

界面上仅应该包含用户真正关心的内容。遵循以下原则：

- 界面文案应该面向用户，不应出现用户无需关心的内部细节和实现注释。
- 当且仅当界面的操作方法和预期效果不能直接从界面内容看出时，才添加说明文本。如果说明内容仅作为补充，优先添加到 ToolTip 中。
- 除非用户明确要求，不要添加标语。
- 不要添加只有装饰作用的文字。
