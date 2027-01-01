# 内置组件、共享服务与规则引擎

## 跨视图共享服务原则

- 多视图共享的数据服务（媒体、系统状态、天气、音频频谱、加速度计传感器）的共享快照**仅包含纯数据**，UI 图像、画刷、模板与字体等 XAML 对象必须在各自使用视图的 UI 线程上创建或解析，不跨视图共享。
- 异步回调结果显式切回所属 `Dispatcher`，控件卸载后丢弃过期结果。
- 传感器服务（`IAccelerometerService`）按引用计数租约在多视图间共享单个底层硬件监听，并在释放最后一个租约或宿主停止时归还默认采样间隔；能力检测（`IsSupported`）不触发高频采样。
- 启用调试菜单并打开「传感器调试」时，全屏场景预览的主视图使用独立的加速度计服务模拟姿态。3D 设备模型和模拟读数共用设备旋转与屏幕方向，观察模型的相机角度不计入重力。模拟遵循原场景的姿态视差强度和采样生命周期，转向或从失效中恢复时由首帧重新定基准。开关仅本次运行有效，关闭调试菜单会一并关闭模拟。共享硬件服务、实际锁屏及其他视图不受影响。

## 内置组件机制

文本、媒体、天气、系统状态和音频频谱通过 `GeneratedComponentSettingsControl` 从托管属性生成面板。使用枚举选项时，显示文案与实际枚举值成对提供，避免把选中索引当作持久化值。

时钟、日期、倒计时、视频、网页、容器和缩放容器在专用 XAML 中组合[托管属性编辑器](scene-editor.md#托管属性配置界面)。时区 ID 解析、日期与时长合并、视频和网页包导入、网页地址校验、壁纸动态选项及网格行列编辑由专用逻辑负责。资产 ID、配套文件名和壁纸属性字典不能作为普通输入项展示。

UWP 的 `TextBlock.CharacterSpacing` 可读到父级的继承值，但字形布局可能保持原样，单独调用 `InvalidateMeasure` 也无效。「文本」特性直接向组件通过 `ITextStyleTarget` 声明的文本元素写入字距和换算所需的字号。分段文本要将字距传给各段，连续文字跨段处还需按 1/1000 em 补齐间隔。验证时应检查实际排版宽度。

### 倒计时组件

- 沿用 ClassIsland 的倒计时格式变量，使用本地时间。今天和本周按自然日、自然周计算，周起始日可配置。周期次数包含第一轮，周期后间隔显示零。
- 事件名和倒计时分别控制加粗。开启时使用独立字号和可选的强调画刷，倒计时未指定字号时随单行、多行布局切换。关闭后该段文字跟随上级「文本」「字体」和「前景」特性，保留独立字号供重新开启时使用。连接词和进度的强调设置不受加粗开关影响。
- UWP 的亚克力前景可能在加载后才继承到组件。各段文字需要独立的亚克力画刷副本，避免共享连接断开导致文字透明。其他前景沿用原生继承。
- 单行进度条填满文字右侧的剩余宽度，按内容自动测量时预留 220 DIP。多行进度条横跨底部整行。
- 进度环以整个内容区域的高度为直径，不参与自动高度测量。WinUI 2 动画进度环用于纯色，其他画刷由 XAML 圆弧呈现。

### 网页组件

- 使用 WinUI 2 `WebView2` 呈现网页，支持「网站（HTTP/HTTPS）」与「本地网页（ZIP 资源包）」两种来源模式。
- [WinUI 2 的 WebView2 底色](https://learn.microsoft.com/en-us/microsoft-edge/webview2/platforms/winui2-uwp#setting-transparency)由创建控制器时的进程环境决定，仅将 HTML 背景设为透明仍可能露出不透明底色。插件说明与场景网页通过 `WebView2Initialization` 协调初始化，仅在创建说明视图期间设置透明底色，随后恢复原值。
- 本地网页包以场景 SHA-256 Blob 资产存储（随 `.omls` 导出/导入及场景复制迁移）；运行时映射为虚拟地址 `https://{ComponentNodeId:N}.webview-component/{路径}`，通过 `CoreWebView2.WebResourceRequested` 全量拦截请求，按需将对应 ZIP 条目以内容 **SHA-512** 原子解压至 `TemporaryFolder/wvc` 缓存后返回磁盘流（支持 HTTP `Range` 分片响应）。
- 兼容 Wallpaper Engine 网页壁纸格式：导入 ZIP 时自动检测 `project.json`（`type == "web"`）并设置入口 HTML，同时完整解析 `general.supportsaudioprocessing`、`general.properties`（含分组、排序、`condition` 条件显隐）与 `general.localization`；
  - 设置面板检测到 Wallpaper Engine 网页壁纸时，以分割线区分组件基础设置与壁纸附加选项，提供报告运行模式（默认 `Screensaver`，可选 `Wallpaper`）、FPS 限制、壁纸语言以及基于 XAML `DataTemplateSelector` 动态渲染的自定义壁纸属性（`file` 属性复用 `BlobPicker` 存入场景 Blob 并经虚拟主机 `__omls_blob__/` 与垫片 `file:///` 重写访问，`directory` 属性提供只读提示与占位 API）；
  - 运行时仅对检测到 Wallpaper Engine 的本地虚拟主机源启用受限 `WebMessage`（外部源与普通网页继续禁用），通过 `AddScriptToExecuteOnDocumentCreatedAsync` 与双向消息桥提供 `window.wallpaperGetUtilities()`、`window.wallpaperPropertyListener`（`applyUserProperties` / `applyGeneralProperties` / `setPaused` / `userDirectoryFiles*`）、复用 `IAudioSpectrumService` 原始功率谱并按线性幅值映射为 128 长度镜像数组的 `window.wallpaperRegisterAudioListener`、复用 `IMediaStateService` 的 `window.wallpaperMediaIntegration` 及 5 个媒体监听注册 API，以及 `wallpaperRequestRandomFileForProperty` / `wallpaperPluginListener` / `wpPlugins.led` / `cue` 等未实现接口的安全占位符；为对齐 Wallpaper Engine（CEF `OnLoadEnd`），垫片延后至 `window.load` 及页面同步 `onload` 监听执行完毕后的下一个宏任务再派发初始属性、媒体与音频回调，避免壁纸在初始化完成前执行回调出错或阻塞。
- 网页与外层 Presenter 默认禁用输入与命中测试，可按组件开关启用交互；启用交互时无论远程网站或本地网页均保留 `WebView2SecurityOverlay` 安全提示层（本地网页显示友好本地标识）。
- 在编辑器中通过组件树访问设置，在完整预览与锁屏中接收已启用的网页输入。

### 媒体组件

- 通过共享 `IMediaStateService` 读取系统当前 SMTC 会话；默认仅在无会话时隐藏。
- 部分 SMTC 会话只提供歌曲信息和播放控制，时间轴为空且更新时间为 WinRT 零值（1601-01-01 UTC）。此时隐藏进度条和时间文字，不推算进度。直播有有效播放位置但缺少总时长时仍可显示已播放时间；能否拖动由会话控制能力和可跳转范围单独决定。
- 编辑态无媒体会话时展示隔离的占位数据，但仍按真实状态判定隐藏（显示斜条纹遮罩）；完整预览恢复真实行为。

### 系统状态组件

- 通过共享 `ISystemStatusService` 按已加载组件实例订阅的状态类型按需启停监听。
- 电池监听同时跟踪外部供电和节电状态。网络变化时立即刷新，仅在当前连接为 Wi-Fi 或蜂窝网络时每 5 秒补查信号格数。信号不可读时保留网络类型和名称，最后一个网络订阅释放时停止补查。
- FluentIcons 2.1.339.1 的 Wi-Fi 和蜂窝信号图标从强到弱编号，方向与 Windows 信号格数相反。

### 天气组件

- 沿用 ClassIsland 的共享 `IWeatherService`、五分钟 `DispatcherTimer`、`Settings.LastWeatherInfo` 与按 ID 选择的图标模板注册表（注册表仅存资源键）。
- 停止服务时立即使旧的定时回调和查询结果失效。定时器由创建它的视图异步解除订阅并停止，主机退出不等待已关闭窗口的调度队列。
- 锁屏视图仅使用已保存的位置；Windows 定位权限只在桌面前台请求。
- 连接失败或超时时保留最近成功的天气，Windows 报告互联网可用后仅补查一次。收到 HTTP 错误状态码时仍按正常周期刷新。新查询和服务停止都会撤销旧的补查。

### 视频组件

- 复用 `OhMyLockScreen.VideoSurface.VideoSurface` 播放场景 SHA-256 Blob 视频资产，支持缩放模式（`Stretch`）、声音开关、仅播放一次与可选「与背景同步时钟」。
- 开启「与背景同步时钟」且所属 `ScenePresenter`（`ISceneVideoHost`）当前存在活跃视频背景时，组件挂载至背景的 `VideoPlaybackClock`，播放进度与播放/暂停状态（含挂起、空闲边界停播与恢复重播）完全跟随背景，且组件侧不主动调用共享时钟的 `Play()`/`Pause()`/`Seek()`；当背景切至非视频或无有效背景视频时自动回退为独立时钟播放，背景恢复视频后再重新同步。
- 独立时钟模式遵循 `ScenePresenter` 空闲暂停与输入唤醒、应用挂起/恢复及窗口可见性/退场静音；离屏截图模式（`SkipVideoPlayback == true`）不启动实时解码，通过 `IComponentLoadState` 与 `VideoFrameExtractor` 提取首帧静态图供 `RenderTargetBitmap` 捕获。

### 音频频谱组件

- 共享的 `IAudioSpectrumService` 按需通过 RPC 向 FutariNo 订阅频谱，规避锁屏 UWP 宿主下 loopback 音频静音的平台限制。频谱快照走当前会话中独立的包内二进制管道。
- 挂起时暂停采集，恢复后按需重新订阅。最后一个订阅释放后停止采集，FutariNo 继续为其他服务处理请求。

## 规则引擎

- 规则类型由宿主与插件注册，规则集由调用方持有。
- `Rule` 继承 `SettingsWithClientSettingsBase<IRuleSettings>`，通过 `[AutoJsonPolymorphic]` 自动多态持久化；`RuleJsonConverter` 兼容读取缺少 `$type` 的旧格式 JSON。
- 规则编辑器可独立托管；运行时判定状态不序列化，也不触发场景保存。
- 「按规则隐藏」在编辑态同样求值，与组件自身的隐藏意图合并，但不改变组件内部显示项。

## Wallpaper Engine 导入

`WallpaperEngineImportService` 将视频写入场景 Blob，或将网页项目完整压缩为 ZIP Blob，并创建全尺寸本地 WebView2 图层；网页入口和 Wallpaper Engine 配置复用现有网页包检测机制。
