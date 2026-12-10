# OhMyLockScreen 开发约定

本文件记录主 UWP 应用项目（`OhMyLockScreen.csproj`）的专属开发约定。子系统运行机制与架构决策详见 `docs/architecture/` 与 `docs/adr/`。

## 宿主、DI 与多视图

- 服务统一在 `App.Services.cs` 中注册，业务服务优先使用构造函数注入。
- 应用设置通过 `SettingsService` 统一管理，依靠 MVVM 属性变更通知自动保存。
- 激活与异步回调必须先捕获目标窗口的 `Dispatcher`，完成后显式切回所属 UI 线程，不依赖 `SynchronizationContext`；窗口关闭、控件卸载或应用退出后跳过更新。
- 场景序列化/反序列化（含 `ISceneService.Initialize()`、`Load()`、`Reload()`）会创建或访问 UWP XAML `Brush`（`DependencyObject`），必须在 UI 线程调用，禁止放到后台线程执行。
- 桌面激活时显式关闭 `ExtendViewIntoTitleBar`。
- 禁止引入或依赖 WPF/WinForms 调度器（构建默认剥离 `Microsoft.WindowsDesktop.App`）。

## 锁屏与桌面视图隔离

- 事件解锁后进程会保留已退场的 `MainPage`，锁屏再次激活时必须替换该页面，禁止复用已开始退场的视图。
- 锁屏按键退场不得使用 `CoreWindow` 或全局加速键抢占组件输入，必须保留 `Tab` 与修饰键给焦点导航和组合键。
- MCP 服务、应用内更新提示与 Windows 定位权限请求仅限桌面视图，不得在锁屏视图中触发。

## 设置页与抽屉

- 设置页通过 `SettingsPageInfoAttribute` 与 `AddSettingsPage<T>` 注册，继承 `SettingsPageBase` 并提供公开无参构造函数。
- 设置抽屉通过 `SettingsPageBase.OpenDrawer` / `CloseDrawer` 使用 `DrawerHost`，返回键按「关闭抽屉 → 设置内容 Frame → 根 Frame」顺序处理。

## 编辑器与渲染约束

- 编辑器画布通过 `UIElement.TransformToVisual` 获取画布变换矩阵，不得在其上重复叠加 `TryGetLayerParallaxMatrix`。
- `ResizeOverlay` 及变换把柄保持 `AllowFocusOnInteraction="False"`，防止 `DrawerHost` 抢占属性输入框焦点。
- 场景管理器顶部导航条复用 UWP 原生 `Pivot`。

## 动态视频背景约束

- 固定使用 GPL 维护版 `LibVLC.UWP`，禁止换回旧版 `VideoLAN.LibVLC.UWP`；通过 `TrimLibVlc.targets` 维持插件白名单裁剪。
- 使用自有 `BackgroundVideoView` / `VideoSwapChain`，禁止使用 `LibVLCSharp.VideoView`。
- `BackgroundVideoView` 仅监听 `SizeChanged` 与 `DpiChanged`，不得监听 `SwapChainPanel.CompositionScaleChanged`。
- 订阅 `LibVLCSharp` 回调时在闭包中捕获播放器实例，不得通过 `sender` 识别播放器。

## 遥测与 MCP 安全

- MCP 遥测仅记录规范工具名（未匹配归一化为 `unknown`）、成功/失败状态与错误分类，严禁记录参数、输出或异常文本。
- AppContainer 内不创建 HTTP.sys Server Session，MCP 服务不得引入 ASP.NET Core 依赖。
