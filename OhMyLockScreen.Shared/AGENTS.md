# OhMyLockScreen.Shared 开发约定

本文件记录共享库项目（`OhMyLockScreen.Shared.csproj`）的专属开发约定。子系统运行机制详见 `docs/architecture/`。

## 依赖边界

- 通过 Core 复用配置和多态发现。UWP 入口在首次读写配置前调用 `UwpConfiguration.Initialize()`，画刷相关操作在所属 UI 线程执行。
- 不得引入 Jint 依赖。编辑脚本和属性驱动器通过 `ScriptRegistryExtensions`、`JsDriverRegistryExtensions` 及其公开抽象扩展，脚本执行留在宿主。

## 场景树、特性与规则模型

- 组件、特性和图层的可编辑值使用[托管属性](../docs/architecture/scene-and-storage.md#托管属性)。节点标识与结构集合保持原有机制。画刷等可变默认值按实例创建。
- 创建独立场景树副本时，深拷贝完成后必须为根节点及全部后代重新分配 `NodeId`；保存、加载和预览快照保留原 `NodeId`。
- 特性按目标类型应用原生属性，不递归修改子元素，卸载时必须恢复目标原绑定或本地值。
- 组件默认特性仅在新建配置时生成，加载或重建视图时不补齐。
- 规则类型通过 `Rule`（`SettingsWithClientSettingsBase<IRuleSettings>`）与 `[AutoJsonPolymorphic]` 持久化；运行时判定状态不序列化，也不触发场景保存。

## XAML、主题与装饰器链约束

- 不得在 `ScenePresenter.xaml` 中声明 `RequestedTheme`，以免外部浅色页面解析 XAML 时污染后续 `{ThemeResource}` 解析；深色默认主题在 `Loading`/`Loaded` 阶段请求。
- 可位于 `ChainedDecorator` 子树内的装饰器、呈现器与组件，在 `Unloaded` 中必须检查 `IsLoaded`，防护 UWP 同帧重挂投递的过期卸载事件。
- 跨视图共享的服务快照只保存纯数据或资源键，不在多视图间共享 XAML 对象（图像、画刷、模板、字体等必须在各自视图线程解析/创建）。
- 涉及 `RedirectVisual` 嵌套或渲染区域外扩的装饰器，需正确实现 `IVisualRedirectSourceProvider` / `IVisualOutsetProvider`。
