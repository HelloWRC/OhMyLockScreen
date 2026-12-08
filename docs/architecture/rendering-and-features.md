# 渲染管线、装饰器链与特性系统

## 特性系统

- 特性按目标类型应用原生属性，不递归修改子元素；卸载时恢复目标原有的绑定或本地值。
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
- 编辑器隐藏条纹遮罩（`StripeMaskDecorator`）通过实现 `IVisualRedirectSourceProvider` 配合外层 `ShadowDecorator`，避免嵌套 `RedirectVisual` 丢失。
- 需要外扩渲染区域的装饰器通过 `IVisualOutsetProvider` 向上同步渲染边距。

## Composition 视觉特性

### 图层视差（`omls.features.layout.parallax`）

- 通过 `ISceneParallaxHost.Register(UIElement, double?)` 共享 `ScenePresenter` 的视差驱动，直接观察 `LayerPresenter.ParallaxHost` 并在 `LayerPresenter.Decorators` 注册包装 `Border`（优先级 `DecoratorPriorities.Parallax`），与 `TransformFeature` 独立叠加且不受 `SuppressParallaxWithoutBackground` 抑制。
- 背景与图层视差均在 `Windows.UI.Composition` 合成线程执行（`CompositionPropertySet` + `KeyFrameAnimation` + `ExpressionAnimation` 驱动 `Visual` 的 `Translation`/`Scale`/`CenterPoint`）。
- 重设 `Offset`/`Scale` 动画时显式写入解析计算的 `0.0f` 关键帧（而非依赖隐式 `this.StartingValue`），避免高刷新率或高回报率输入连续打断时 DWM 反复重锁起点导致画面卡死。
- Windows 10 1809+ 的 `UIElement.TransformToVisual` 已包含 `ElementCompositionPreview` 的 `Visual.Translation`/`Scale`/`CenterPoint`，`SceneEditorPage` 直接使用 `TransformToVisual` 获取画布变换矩阵（不得重复叠加 `TryGetLayerParallaxMatrix`），仅在图层视差动画期间及随后约 100 ms 收敛宽限窗口内按需挂接 `CompositionTarget.Rendering`，确保捕获最终提交的 DWM 帧。

### 阴影（`omls.features.appearance.shadow`）

- 面向 `IDecoratorHost`（场景、图层与组件），在目标 `Decorators` 注册 `ShadowDecorator`（优先级 `DecoratorPriorities.Shadow`）并绑定 `ShadowSpec`。
- 在内容后方通过 `LayerVisual`、`RedirectVisual` 与 `AlphaMaskEffect` + `GaussianBlurEffect` 按内容轮廓投影，与 `TransformFeature`、视差包装层及编辑器隐藏条纹遮罩独立共存。

### 描边（`omls.features.appearance.stroke`）

- 面向 `IDecoratorHost`，在目标 `Decorators` 注册 `StrokeDecorator`（优先级 `DecoratorPriorities.Stroke`，位于编辑器遮罩之内、共享 `Border` 之外）并绑定 `StrokeSpec`（画刷、粗细、镂空与内部/中心/外部位置）。
- 使用纯 Composition 线性（`K=1`）迭代高斯阈值形态学（大半径内部降半分辨率并全分辨率抛光）、纯色 `CompositionColorBrush` 快速路径、分桶边距与按 `Compositor` 缓存的 `CompositionEffectFactory`（亚克力分支走 `LayerVisual` + `RedirectVisual`）。
- 通过 `IVisualOutsetProvider` 与 `StripeMaskDecorator`、`ShadowDecorator` 同步外扩边距。

### 不透明度与混合模式（`omls.features.appearance.opacity`）

- 面向 `IDecoratorHost`，在目标 `Decorators` 注册 `OpacityDecorator`（优先级 `DecoratorPriorities.Opacity`，位于视差之内、阴影之外）并绑定 `OpacityEffectSpec`（不透明度与 `Normal` 加 21 种 Composition 硬件混合方式）。
- 全不透明正常或全透明走零表面直设快路径；`Normal` 半透明与非正常混合均通过高 DPI `CompositionVisualSurface` + `SpriteVisual` 实现整组编组合成。
- 混合分支使用按 `Compositor` 缓存的 `Blend(Content, Backdrop) - DestinationOut(Backdrop, Content)` 保持前景轮廓 Alpha，并显式对调 D2D `BlendEffect` 输入以对齐 Photoshop/W3C 语义。
- 通过 `IVisualOutsetProvider` 汇总并转发含 `ShadowDecorator` 非对称外扩在内的渲染边距。
