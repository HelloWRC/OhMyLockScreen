# 场景模型、存储与场景包

## 场景树与节点标识

- 创建独立的场景树副本时，必须在深拷贝完成后为根节点及全部后代重新分配 `NodeId`。
- 保存、加载与预览快照必须保留原 `NodeId`。
- 图层（`LayerSettings`）与组件（`ComponentSettings`）持久化 `IsVisible`（默认 `true`）与 `IsLocked`（默认 `false`）：
  - `IsVisible` 优先级高于规则集（`HideByRulesFeature`）和组件运行时隐藏，隐藏后在编辑器与运行态均完全折叠（不显示编辑态斜条纹遮罩）并沿子树继承。
  - `IsLocked` 仅影响编辑器画布交互，不影响运行态呈现。

## SHA-256 Blob 资产存储

- 场景资产按内容 SHA-256 作为 Blob 存储；场景配置仅保存 Blob ID（包括预览图 `PreviewImageBlobId`），运行时按当前场景解析 URI。
- 无独立资产索引或自动清理机制，复制整个场景目录即可完整迁移资产。

## `.omls` 场景包与文件关联

- `.omls` 场景包为标准 ZIP 压缩包：
  - **导出**：统一以最高压缩级别打包 `scene.json` 及目录内全部 Blob 文件，不做裁剪；跳过临时/备份文件并拒绝符号链接。
  - **导入**：分配新 `SceneId`，校验路径穿越与 Blob SHA-256，验证通过后原子提交。
- 应用通过 `windows.fileTypeAssociation` 声明 `.omls` 文件关联与 `ScenePackageLogo` 图标集。
- 双击文件激活（`OnFileActivated`）会将桌面视图切换至 `SceneManagerPage`（切离编辑器前先落盘待保存变更），并与场景管理页拖拽导入共用按窗口的 `ScenePackageImportQueue`、`ScenePackageImport` 轻量元数据预览及确认弹窗串行导入流程。

## 场景管理与静态壁纸

- `SceneService` 采用场景列表懒加载：`Initialize()`、`Reload()` 与单场景按 ID 操作（锁屏加载活跃场景、资产目录解析等）在已配置有效 `ActiveSceneId` 路径时不扫描全部场景目录，仅在编辑器读取 `GetScenes()` / `LoadErrors` 或活跃场景缺失需兜底时才全量扫描并构建场景列表。
- 场景编辑项与启用的锁屏场景独立选择；已启用场景支持重命名或复制，删除前必须先启用另一个场景。
- 场景管理器顶部导航条复用 UWP 原生 `Pivot`。
- 静态壁纸模式未指定图片资产时，由 `ScenePresenter` 在加载及窗口重新激活时读取当前系统锁屏壁纸；静态壁纸与视频背景共用背景视口的退场与视差动画。

## Wallpaper Engine 场景导入

每个 Wallpaper Engine 项目独立生成一个场景。视频使用场景 Blob 作为动态背景；网页项目完整打包为 ZIP Blob，并在底部图层添加全尺寸本地 WebView2 组件。导入不自动启用新场景。
