# 架构与子系统文档索引

本目录记录 OhMyLockScreen 各子系统的设计、运行机制与平台兼容性知识。

- [应用宿主、多视图与导航](app-lifecycle.md)涵盖双启动器、独立桌面窗口、屏保安装与运行、通用主机、多视图激活与 UI 线程调度、页面路由、设置页与抽屉、日志与未处理异常。
- [锁屏交互与 FutariNo 协作](lockscreen-and-futarino.md)涵盖全信任服务宿主的生命周期、双向 RPC、锁屏退场与解锁、提供方切换及桌面编辑器恢复。
- [场景模型、存储与场景包](scene-and-storage.md)涵盖托管属性的基础值和临时值、场景树拷贝与 `NodeId`、SHA-256 Blob 资产存储、`.omls` 导入导出与文件关联、场景管理与壁纸模式。
- [渲染管线、装饰器链与特性系统](rendering-and-features.md)：特性挂载规则、主题继承、`ChainedDecorator` 链式装饰器，以及视差、阴影、描边、不透明度与混合模式。
- [动态视频背景](video-background.md)：FFmpeg 解码、D3D11 透明呈现、共享时钟、音频与循环策略。
- [场景编辑器](scene-editor.md)涵盖 Dock 面板注册、编辑会话与布局恢复、画幅缩放、组件树和画布拖放、显隐与锁定、变换把柄交互。
- [内置组件、共享服务与规则引擎](components-and-services.md)：网页、媒体、系统状态、天气、音频频谱组件与跨视图数据隔离、编辑态行为及规则系统。
- [本地 HTTP 服务、MCP 与脚本引擎](mcp-and-scripting.md)涵盖 HTTP.sys Split-Queue、插件路由与工具注册、应用内 Agent、Jint 脚本托管、JS 属性驱动器与遥测指标。
- [遥测、诊断与应用内更新](diagnostics-and-updates.md)：Sentry 遥测与脱敏、诊断信息与反馈入口、Microsoft Store 应用内更新生命周期。
- [构建、版本与打包](build-and-packaging.md)涵盖构建环境、UWP XAML 增量构建、托管属性源生成器、Git 标签版本生成、插件 API 兼容性与 SDK 发布、AppX 部署布局同步、框架引用剥离与 FFmpeg 原生依赖。
- [Wallpaper Engine 导入](wallpaper-engine-import.md)涵盖内容库发现、预览暂存、按需打包与场景提交。
