# 架构与子系统文档索引

本目录记录 OhMyLockScreen 各子系统的设计、运行机制与平台兼容性知识。

- [应用宿主、多视图与导航](app-lifecycle.md)：通用主机、多视图激活与 UI 线程调度、页面路由、设置页与抽屉、日志与未处理异常。
- [锁屏交互与 NativeHost 协作](lockscreen-and-nativehost.md)：锁屏与预览页退场手势/按键路由、NativeHost 一次性解锁与延迟统计、锁屏启用检测及桌面编辑器恢复。
- [场景模型、存储与场景包](scene-and-storage.md)：场景树拷贝与 `NodeId`、SHA-256 Blob 资产存储、`.omls` 导入导出与文件关联、场景管理与壁纸模式。
- [渲染管线、装饰器链与特性系统](rendering-and-features.md)：特性挂载规则、主题继承、`ChainedDecorator` 链式装饰器，以及视差、阴影、描边、不透明度与混合模式。
- [动态视频背景](video-background.md)：LibVLC 集成、自有 `BackgroundVideoView`/`VideoSwapChain` 生命周期、D3D11/DPI 约束与循环播放兼容处理。
- [场景编辑器](scene-editor.md)：逻辑分辨率与固定画幅缩放、组件树与画布拖放、显隐与锁定状态、变换把柄交互。
- [内置组件、共享服务与规则引擎](components-and-services.md)：网页、媒体、系统状态、天气、音频频谱组件与跨视图数据隔离、编辑态行为及规则系统。
- [本地 MCP 服务与脚本引擎](mcp-and-scripting.md)：HTTP.sys Split-Queue 架构、安全边界、MCP 工具集、Jint 脚本托管与遥测指标。
- [遥测、诊断与应用内更新](diagnostics-and-updates.md)：Sentry 遥测与脱敏、诊断信息与反馈入口、Microsoft Store 应用内更新生命周期。
- [构建、版本与打包](build-and-packaging.md)：构建环境依赖、Git 标签版本生成、AppX 部署布局同步、框架引用剥离与 LibVLC 插件白名单裁剪。
- [Wallpaper Engine 导入](wallpaper-engine-import.md)涵盖内容库发现、预览暂存、按需打包与场景提交。
