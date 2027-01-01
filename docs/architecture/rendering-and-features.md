# 渲染管线、装饰器链与特性系统

## 特性系统

- 特性按目标类型应用原生属性，不递归修改子元素；卸载时恢复目标原有的绑定或本地值。
- 挂载方拥有特性实例，并在挂载失败或卸载时释放。构造函数依赖由所属宿主提供。直接从根容器解析可释放的瞬态特性会使宿主长期持有已卸载的设置和画刷，尤其是在频繁重建预览时。
- `FeatureInfo.IsEnabled` 默认为 `true`；禁用项由 `FeatureAttacher` 跳过挂载，在编辑器中保持半透明且可交互。
- 组件默认特性仅在新建配置时生成，加载或重建视图时不补齐。

## 主题继承

- 应用页面跟随系统应用主题。
- `ScenePresenter` 在 `Loading`/`Loaded` 阶段默认请求深色主题，**不得在 `ScenePresenter.xaml` 中声明 `RequestedTheme`**，否则外部浅色页面解析该 XAML 时会污染后续 `{ThemeResource}` 解析。
- 「颜色主题」特性可覆盖任意 `FrameworkElement` 的 `RequestedTheme`，子元素遵循 UWP 主题继承规则。

## 链式装饰器（`ChainedDecorator`）

- `ScenePresenter`、`LayerPresenter` 与 `ComponentPresenter` 均实现 `IDecoratorHost`，由通用单子节点链式装饰器 `ChainedDecorator` / `DecoratorChain` 按优先级升序（值越小越靠外）动态组合外部包装层。
- 链更新时保留外层未变化的前缀节点；位于其子树内的装饰器、呈现器与组件在 `Unloaded` 中通过 `IsLoaded` 检查，防护 UWP 同帧重挂投递的过期卸载事件。
- `AcquireShared` 按键引用计数复用同一装饰节点（例如 `ComponentPresenter` 上的 `BackgroundFeature` 与 `BorderFeature` 共享 `DecoratorKeys.Border`）。
- 编辑器隐藏条纹遮罩（`StripeMaskDecorator`）通过 `IVisualRedirectSourceProvider` 向外层 `ShadowDecorator` 提供未遮罩的内容，确保阴影保留完整轮廓。
- 需要外扩渲染区域的装饰器通过 `IVisualOutsetProvider` 向上同步渲染边距。

## Composition 视觉特性

### 图层锁屏动画（`omls.features.animation.lockScreen`）

- 面向 `LayerPresenter`，由 `LayerPresenter` 在非编辑态向 `ScenePresenter`（`ISceneTransitionHost`）注册位于 `DecoratorPriorities.LockScreenAnimation`（`-250`，最外层，位于视差之外）的包装 `Border`，与 `TransformFeature`、`ParallaxFeature`、`OpacityFeature` 等完全解耦。
- 未挂载或禁用该特性时统一使用默认规格（`LayerTransitionSpec.Default`：进场由放大到缩小 `1.08 → 1.0`、时长 `667 ms`、延迟 `0 ms`、Fluent 减速曲线；退场向上滑出 `-25%` 高度），兼容旧版本场景。
- 透明度统一由场景层控制（进场通过 `SceneRoot` 的 Composition `Opacity` 从 `0 → 1` 渐显，退场通过 `LayersLayer.Opacity` 与 `BackgroundViewport.Opacity` 渐隐），不分层设置不透明度。
- 背景层（`BackgroundViewport`）进场与图层默认规格保持完全一致的缩放幅度、时长与曲线；退场与先前版本一致，仅随退场进度渐隐并衰减视差倍率（带视差的图层同样在退场时随 `SceneMultiplier` 减小视差）。
- 当场景无自定义退场覆盖时沿用 `LayersTransform.Y` 快路径；存在自定义退场覆盖时由 `ScenePresenter` 的 Composition `ExitProgress` 标量统一驱动全部已注册图层，保证手势 1:1 跟随、回弹与 300 ms 解锁提交完全同步。

### 图层视差（`omls.features.layout.parallax`）

- 通过 `ISceneParallaxHost.Register(UIElement, double?)` 共享 `ScenePresenter` 的视差驱动，直接观察 `LayerPresenter.ParallaxHost` 并在 `LayerPresenter.Decorators` 注册包装 `Border`（优先级 `DecoratorPriorities.Parallax`），与 `TransformFeature` 独立叠加且不受 `SuppressParallaxWithoutBackground` 抑制。
- 背景与图层视差均在 `Windows.UI.Composition` 合成线程执行（`CompositionPropertySet` + `KeyFrameAnimation` + `ExpressionAnimation` 驱动 `Visual` 的 `Translation`/`Scale`/`CenterPoint`）。
- 重设 `Offset`/`Scale` 动画时显式写入解析计算的 `0.0f` 关键帧（而非依赖隐式 `this.StartingValue`），避免高刷新率或高回报率输入连续打断时 DWM 反复重锁起点导致画面卡死。
- Windows 10 1809+ 的 `UIElement.TransformToVisual` 已包含 `ElementCompositionPreview` 的 `Visual.Translation`/`Scale`/`CenterPoint`，`SceneEditorPage` 直接使用 `TransformToVisual` 获取画布变换矩阵（不得重复叠加 `TryGetLayerParallaxMatrix`），仅在图层视差动画期间及随后约 100 ms 收敛宽限窗口内按需挂接 `CompositionTarget.Rendering`，确保捕获最终提交的 DWM 帧。

### 阴影（`omls.features.appearance.shadow`）

- 面向 `IDecoratorHost`（场景、图层与组件），在目标 `Decorators` 注册 `ShadowDecorator`（优先级 `DecoratorPriorities.Shadow`）并绑定 `ShadowSpec`。
- 用 [`CompositionVisualSurface`](https://learn.microsoft.com/uwp/api/windows.ui.composition.compositionvisualsurface) 在内容局部坐标中取轮廓，作为 `SpriteVisual` 的 [`DropShadow.Mask`](https://learn.microsoft.com/uwp/api/windows.ui.composition.dropshadow.mask)。子级描边外扩同时计入取样范围和输出尺寸。画布放大、平移或发生三维视差时，内容和阴影一起变换。让带阴影的 `LayerVisual` 整体承担大画布的显示，会在内容移入裁剪视口时丢失像素。
- 亚克力前景会读取背后的画面。在偏移处重绘亚克力子树可能阻塞 DWM，直接在可见亚克力下方取样又可能引起闪烁或缺失笔画。装饰器的前景为 `AcrylicBrush` 时，保持 XAML 内容可见，只在内容上方合成外阴影。偏移、模糊和原位遮挡共用同一张局部表面，半透明区域按透光率进一步衰减投影，减少对已绘制前景的染色。视差变化时无需重绘整层副本。
- 其他前景由 `RedirectVisual` 在原位显示，原包装层只隐藏合成输出，保留布局和输入。偏移和模糊直接设在 `DropShadow` 上。显式轮廓源和生效中的编辑器隐藏条纹优先保留原始显示路径，阴影取未遮罩轮廓。

### 描边（`omls.features.appearance.stroke`）

- 面向 `IDecoratorHost`，在目标 `Decorators` 注册 `StrokeDecorator`（优先级 `DecoratorPriorities.Stroke`，位于编辑器遮罩之内、共享 `Border` 之外）并绑定 `StrokeSpec`（画刷、粗细、镂空与内部/中心/外部位置）。
- 使用纯 Composition 线性（`K=1`）迭代高斯阈值形态学（大半径内部降半分辨率并全分辨率抛光）、纯色 `CompositionColorBrush` 快速路径、分桶边距与按 `Compositor` 缓存的 `CompositionEffectFactory`（亚克力分支走 `LayerVisual` + `RedirectVisual`）。
- 通过 `IVisualOutsetProvider` 与 `StripeMaskDecorator`、`ShadowDecorator` 同步外扩边距。

### 不透明度与混合模式（`omls.features.appearance.opacity`）

- 面向 `IDecoratorHost`，在目标 `Decorators` 注册 `OpacityDecorator`（优先级 `DecoratorPriorities.Opacity`，位于视差之内、阴影之外）并绑定 `OpacityEffectSpec`（不透明度与 `Normal` 加 21 种 Composition 硬件混合方式）。
- 全不透明正常或全透明走零表面直设快路径；`Normal` 半透明与非正常混合均通过高 DPI `CompositionVisualSurface` + `SpriteVisual` 实现整组编组合成。
- 混合分支使用按 `Compositor` 缓存的 `Blend(Content, Backdrop) - DestinationOut(Backdrop, Content)` 保持前景轮廓 Alpha，并显式对调 D2D `BlendEffect` 输入以对齐 Photoshop/W3C 语义。
- 通过 `IVisualOutsetProvider` 汇总并转发含 `ShadowDecorator` 非对称外扩在内的渲染边距。
