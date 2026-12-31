# OhMyLockScreen 开发约定

本文件记录共用主模块（`OhMyLockScreen.csproj`）的专属开发约定。子系统运行机制与架构决策详见 `docs/architecture/` 与 `docs/adr/`。

## 宿主、DI 与多视图

- 服务统一在 `App.Services.cs` 中注册，业务服务优先使用构造函数注入。
- 场景、主设置与插件安装状态由 UWP 端写入。Desktop 只读打开已保存的场景；所有删除路径须经过场景服务的占用检查。
- 激活与异步回调必须先捕获目标窗口的 `Dispatcher`，完成后显式切回所属 UI 线程，不依赖 `SynchronizationContext`；窗口关闭、控件卸载或应用退出后跳过更新。
- 场景序列化/反序列化（含 `ISceneService.Initialize()`、`Load()`、`Reload()`）会创建或访问 UWP XAML `Brush`（`DependencyObject`），必须在 UI 线程调用，禁止放到后台线程执行。
- 桌面激活时显式关闭 `ExtendViewIntoTitleBar`。
- 禁止引入或依赖 WPF/WinForms 调度器（构建默认剥离 `Microsoft.WindowsDesktop.App`）。

## 锁屏与桌面视图隔离

- 事件解锁后进程会保留已退场的 `MainPage`，锁屏再次激活时必须替换该页面，禁止复用已开始退场的视图。
- 锁屏按键退场不得使用 `CoreWindow` 或全局加速键抢占组件输入，必须保留 `Tab` 与修饰键给焦点导航和组合键。
- 本地 HTTP 服务（含 MCP 和插件路由）、应用内更新提示与 Windows 定位权限请求仅限桌面视图，不得在锁屏视图中触发。

## 设置页与抽屉

- 设置页通过 `SettingsPageInfoAttribute` 与 `AddSettingsPage<T>` 注册，继承 `SettingsPageBase` 并提供公开无参构造函数。
- 设置抽屉通过 `SettingsPageBase.OpenDrawer` / `CloseDrawer` 使用 `DrawerHost`，返回键按「关闭抽屉 → 设置内容 Frame → 根 Frame」顺序处理。

## 编辑器与渲染约束

- [托管属性](../docs/architecture/scene-and-storage.md#托管属性)的编辑绑定、订阅和联动计算使用 `BaseValues`，保留原设置对象。渲染与画布命中使用普通属性的生效值。
- 内置编辑器面板和插件共用 `AddEditorPanel<T>()`。面板按瞬态注册，由场景编辑会话缓存和释放。导航页缓存与会话的边界见[场景编辑器](../docs/architecture/scene-editor.md)。
- 编辑器画布通过 `UIElement.TransformToVisual` 获取画布变换矩阵，不得在其上重复叠加 `TryGetLayerParallaxMatrix`。
- `ResizeOverlay` 及变换把柄保持 `AllowFocusOnInteraction="False"`，防止 `DrawerHost` 抢占属性输入框焦点。
- 场景管理器顶部导航条复用 UWP 原生 `Pivot`。

## 动态视频背景约束

- 动态背景和截图使用 `OhMyLockScreen.VideoSurface`。播放策略保留在场景层，音频遵循当前窗口可见性、挂起和退场状态。

## 遥测与 MCP 安全

- MCP 遥测仅记录规范工具名（未匹配归一化为 `unknown`）、成功/失败状态与错误分类，严禁记录参数、输出或异常文本。
- AppContainer 内不创建 HTTP.sys Server Session，本地 HTTP 服务不得引入 ASP.NET Core 依赖。
