# 场景模型、存储与场景包

## 配置与多态发现

- Core 的配置读写可独立于应用主机运行。UWP 入口、预览与模拟测试通过 Shared 注册画刷转换器和空画刷默认值策略，场景读写与深拷贝仍在视图 UI 线程执行。
- 先发现 `SceneSettings` 所在程序集中的组件、特性和规则接口，再扫描应用程序集中的实现。`IAppHost` 位于 Core，不能用于定位场景接口。
- 类型发现会刷新序列化选项并重新应用进程内的转换器。未声明显式别名的多态类型以全名和程序集名组成 `$type`，迁移这类模型前须保证旧场景可读取。

## 场景树与节点标识

- 创建独立的场景树副本时，必须在深拷贝完成后为根节点及全部后代重新分配 `NodeId`。
- 保存、加载与预览快照必须保留原 `NodeId`。
- 图层（`LayerSettings`）与组件（`ComponentSettings`）持久化 `IsVisible`（默认 `true`）与 `IsLocked`（默认 `false`）：
  - `IsVisible` 优先级高于规则集（`HideByRulesFeature`）和组件运行时隐藏，隐藏后在编辑器与运行态均完全折叠（不显示编辑态斜条纹遮罩）并沿子树继承。
  - `IsLocked` 仅影响编辑器画布交互，不影响运行态呈现。

## SHA-256 Blob 资产存储

- 场景资产按内容 SHA-256 作为 Blob 存储；场景配置仅保存 Blob ID（包括自定义预览图 `PreviewImageBlobId`），运行时按当前场景解析 URI。
- 无独立资产索引或自动清理机制，复制整个场景目录即可完整迁移资产。

## `.omls` 场景包与文件关联

- `.omls` 场景包为标准 ZIP 压缩包：
  - **导出**：统一以最高压缩级别打包 `scene.json` 及目录内全部 Blob 文件，不做裁剪；跳过临时/备份文件并拒绝符号链接。
  - **导入**：分配新 `SceneId`，校验路径穿越与 Blob SHA-256，验证通过后原子提交。
- 应用通过 `windows.fileTypeAssociation` 声明 `.omls` 文件关联与 `ScenePackageLogo` 图标集。
- 双击文件激活（`OnFileActivated`）与场景管理页拖拽导入共用按窗口的 `ScenePackageImportQueue`、`ScenePackageImport` 轻量元数据预览及确认弹窗串行导入流程。常规激活切换至 `SceneManagerPage`（切离编辑器前先落盘待保存变更），[首次使用引导](app-lifecycle.md)期间则保留文件至引导结束。

## 场景管理与静态壁纸

- 场景元数据独立持久化在场景目录的 `metadata.json`（`SceneMetadata`），并与 `SceneSettings` 共同实现 `ISceneMetadata` 以保持兼容。写入场景（新建、保存、复制、导入及 `.omls` 导出）默认同步写入 `metadata.json`；读取时优先读取 `metadata.json`，不存在或损坏时回退读取 `scene.json` 并静默生成 `metadata.json`。
- `SceneService` 采用场景列表懒加载：`Initialize()`、`Reload()` 与单场景按 ID 操作（锁屏加载活跃场景、资产目录解析等）在已配置有效 `ActiveSceneId` 路径时不扫描全部场景目录，仅在管理器异步枚举、读取 `GetScenes()` / `LoadErrors` 或活跃场景缺失需兜底时才扫描场景列表。
- 桌面场景管理器采用两阶段异步刷新：阶段一后台异步枚举场景 ID 与预览索引并在内容区显示占位骨架屏；阶段二渲染卡片集合，未缓存卡片显示单卡骨架屏（禁用交互），后台限流并发异步加载 `SceneMetadata` 并在完成后逐卡展示真实信息。
- 场景编辑项与启用的锁屏场景独立选择；已启用场景支持重命名或复制，删除前必须先启用另一个场景。
- 桌面窗口展示场景时在场景目录外持有按场景 ID 区分的共享文件句柄，切换成功后才释放旧句柄。删除前须先获得独占句柄并持有至删除完成。RPC 断开不影响保护，进程退出会释放占用。Desktop 只读加载场景和主设置，不写回备份或迁移结果。
- 场景管理器顶部导航条复用 UWP 原生 `Pivot`。
- 静态壁纸模式未指定图片资产时，由 `ScenePresenter` 在加载及窗口重新激活时读取当前系统锁屏壁纸；静态壁纸与视频背景共用背景视口的退场与视差动画。
- **多显示器场景绑定与配置方案**：
  - 仅在检测到多个活动显示器（扩展模式）时启用多显示器模式与场景管理器顶部“显示器”选择面板；单显示器时保持单屏行为并原样保留 `Settings.MonitorSceneBindings` 与 `Settings.MonitorBindingProfiles`。
  - 显示器身份通过 Win32 CCD (`QueryDisplayConfig` / `DisplayConfigGetDeviceInfo`) 采集 `monitorDevicePath`、EDID 制造商/产品码、友好名与异步缓存的 EDID 序列号，由 `MonitorIdentityMatcher` 按 `DevicePath → EDID 序列号 → EDID 型号+名称 → 虚拟屏元数据` 四级独占匹配，避免跨重启、`\\.\DISPLAYn` 编号重排、同型号双屏与更换端口导致绑定错位。
  - 默认除主显示器外副显示器不显示任何场景；主显示器始终保留一个场景（未单独绑定时回退至 `ActiveSceneId`，禁止移除或删除主屏当前场景），仅绑定于副显示器的场景支持移除或在删除场景时自动解绑。支持在应用内保存、加载、覆盖与删除命名配置方案。

## 场景预览图

- 编辑器手动截图和选取图片都会设置自定义预览图，随场景复制和导出。清除后恢复自动生成。
- 自动截图可能包含系统壁纸、媒体等本机信息，图片和待生成标记单独保存在 `LocalState/ScenePreviews/`，不写入场景配置或场景包。管理器和编辑器优先显示自定义图。
- 没有自定义图的场景在新建、复制、导入或修改成功保存后登记任务。桌面场景管理器加载后按场景合并并串行处理，只发布仍对应最新保存内容的截图。取消或失败时保留待生成标记和上一张图，重新进入管理器时重试。仅浏览旧场景不会触发补图。
- 自动截图与编辑器共用 1920×1080 非编辑态布局并输出 1280×720 PNG。管理器没有实时播放器，视频背景从本地资产提取起始帧并与组件合成。
- 离屏截图以相机投影范围外、具有透明背景的固定尺寸外框为目标。直接截取启用了相机的 `ScenePresenter` 时，`RenderTargetBitmap` 可能返回零尺寸。场景内容层仍须按逻辑画幅裁剪，仅对截图根元素设置 `Clip` 会将越界图层计入取景范围，压缩画幅内的内容。
- 编辑器手动截图、管理器自动截图和 MCP `get_screenshot` 均并行等待实现 `IComponentLoadState` 的组件报告本次加载结果，最多等待 5 秒。全部结束后，按成功组件声明的最长 `ScreenshotDelay` 等待首帧绘制，默认无额外延迟。超时按当前画面截图。WebView2 以导航完成为加载信号，成功后预留 500 毫秒供网页脚本和 Wallpaper Engine 初始属性生效。

## Wallpaper Engine 场景导入

每个 Wallpaper Engine 项目独立生成一个场景。视频使用场景 Blob 作为动态背景；网页项目完整打包为 ZIP Blob，并在底部图层添加全尺寸本地 WebView2 组件。导入不自动启用新场景。
