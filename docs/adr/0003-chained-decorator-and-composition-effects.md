# ADR-0003：采用链式装饰器 `ChainedDecorator` 与纯 Composition 合成视觉特效

## 状态

已采用

## 背景

场景、图层与组件需要按确定层级自由组合背景、边框、描边、阴影、不透明度/混合模式、视差与编辑态隐藏遮罩等视觉包装层，同时保持高刷新率交互流畅并兼容 UWP XAML 树重挂与 DWM 合成行为。

## 决策

- `ScenePresenter`、`LayerPresenter` 与 `ComponentPresenter` 统一实现 `IDecoratorHost`，由单子节点链式装饰器 `ChainedDecorator` / `DecoratorChain` 按优先级升序（值越小越靠外）动态组合，更新时保留外层未变前缀，支持 `AcquireShared` 引用计数复用。
- 视差、阴影、描边、不透明度与 21 种混合模式均通过 `Windows.UI.Composition` 管线在合成线程实现：
  - 视差动画重设时显式写入解析计算的 `0.0f` 关键帧，避免连续输入打断时隐式 `this.StartingValue` 引发的 DWM 重锁卡死；
  - 描边采用线性（`K=1`）迭代高斯阈值形态学与纯色快速路径，按 `Compositor` 缓存 `CompositionEffectFactory`；
  - 不透明度/混合模式在全不透明正常与全透明走零表面直设快路径，其余走高 DPI `CompositionVisualSurface` 编组合成，并以 `Blend(Content, Backdrop) - DestinationOut(Backdrop, Content)` 保持前景轮廓 Alpha（对调 D2D `BlendEffect` 输入对齐 Photoshop/W3C 语义）；
  - 阴影通过 `CompositionVisualSurface` 在局部坐标取得独立轮廓，由 `SpriteVisual` 承载投影，避免放大平移时整层被裁剪。亚克力前景保留原位 XAML 渲染，在其上方合成扣除前景轮廓的阴影，避免背景采样依赖自身投影和三维视差期间重复绘制内容。任何路径都不在投影位置重绘亚克力子树。
  - 通过 `IVisualOutsetProvider` 汇总外扩边距，通过 `IVisualRedirectSourceProvider` 让外层阴影取到编辑器条纹遮罩之前的内容。

## 后果与约束

- 位于装饰器链子树内的装饰器、呈现器与组件必须在 `Unloaded` 中检查 `IsLoaded`，防护 UWP 同帧重挂投递的过期卸载事件。
- Windows 10 1809+ 的 `UIElement.TransformToVisual` 已包含 `Visual.Translation`/`Scale`/`CenterPoint`，编辑器直接读取该矩阵而不得重复叠加图层视差矩阵。
