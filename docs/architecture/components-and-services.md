# 内置组件、共享服务与规则引擎

## 跨视图共享服务原则

- 多视图共享的数据服务（媒体、系统状态、天气、音频频谱）的共享快照**仅包含纯数据**，UI 图像、画刷、模板与字体等 XAML 对象必须在各自使用视图的 UI 线程上创建或解析，不跨视图共享。
- 异步回调结果显式切回所属 `Dispatcher`，控件卸载后丢弃过期结果。

## 内置组件机制

### 网页组件

- 使用 WinUI 2 `WebView2` 呈现网页，支持「网站（HTTP/HTTPS）」与「本地网页（ZIP 资源包）」两种来源模式。
- 本地网页包以场景 SHA-256 Blob 资产存储（随 `.omls` 导出/导入及场景复制迁移）；运行时映射为虚拟地址 `https://{ComponentNodeId:N}.webview-component/{路径}`，通过 `CoreWebView2.WebResourceRequested` 全量拦截请求，按需将对应 ZIP 条目以内容 **SHA-512** 原子解压至 `TemporaryFolder/wvc` 缓存后返回磁盘流（支持 HTTP `Range` 分片响应）。
- 兼容 Wallpaper Engine 网页壁纸格式：导入 ZIP 时自动检测 `project.json`（`type == "web"`）并设置入口 HTML；运行时通过 `AddScriptToExecuteOnDocumentCreatedAsync` 将 `general.properties` 默认值派发给 `window.wallpaperPropertyListener` 并提供 `window.wallpaperRegisterAudioListener` 占位垫片。
- 网页与外层 Presenter 默认禁用输入与命中测试，可按组件开关启用交互；启用交互时无论远程网站或本地网页均保留 `WebView2SecurityOverlay` 安全提示层（本地网页显示友好本地标识）。
- 在编辑器中通过组件树访问设置，在完整预览与锁屏中接收已启用的网页输入。

### 媒体组件

- 通过共享 `IMediaStateService` 读取系统当前 SMTC 会话；默认仅在无会话时隐藏。
- 编辑态无媒体会话时展示隔离的占位数据，但仍按真实状态判定隐藏（显示斜条纹遮罩）；完整预览恢复真实行为。

### 系统状态组件

- 通过共享 `ISystemStatusService` 按已加载组件实例订阅的状态类型按需启停监听。

### 天气组件

- 沿用 ClassIsland 的共享 `IWeatherService`、五分钟 `DispatcherTimer`、`Settings.LastWeatherInfo` 与按 ID 选择的图标模板注册表（注册表仅存资源键）。
- 锁屏视图仅使用已保存的位置；Windows 定位权限只在桌面前台请求。

### 音频频谱组件

- 通过共享 `IAudioSpectrumService` 按租约连接 `NativeHost`，规避锁屏 UWP 宿主下 loopback 音频静音的平台限制。
- 经当前会话的包内管道传递频谱快照；所有客户端释放租约后，`NativeHost` 释放采集并自动退出。

## 规则引擎

- 规则类型由宿主与插件注册，规则集由调用方持有。
- `Rule` 继承 `SettingsWithClientSettingsBase<IRuleSettings>`，通过 `[AutoJsonPolymorphic]` 自动多态持久化；`RuleJsonConverter` 兼容读取缺少 `$type` 的旧格式 JSON。
- 规则编辑器可独立托管；运行时判定状态不序列化，也不触发场景保存。
- 「按规则隐藏」在编辑态同样求值，与组件自身的隐藏意图合并，但不改变组件内部显示项。
