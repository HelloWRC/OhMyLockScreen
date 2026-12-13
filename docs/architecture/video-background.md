# 动态视频背景

## LibVLC 依赖与生命周期

- 动态背景固定使用 GPL 维护版 `LibVLC.UWP`；**不得换回旧版 `VideoLAN.LibVLC.UWP`**，其内含的 VLC 3.0.16 存在 WinRT D3D11 设备重复 `AddRef` 泄漏。
- 视频呈现使用自有的 `BackgroundVideoView` / `VideoSwapChain` 管理生命周期，避免 `LibVLCSharp.VideoView` 的全局匿名事件引用导致内存泄漏。
- 释放顺序：先停止并销毁播放器 → 解绑面板与交换链 → 执行 D3D `ClearState` / `Flush` → 释放上下文与设备。

## 协议、DPI 缩放与播放兼容性

- 视频交换链的宽高私有数据 GUID 必须匹配 VLC WinRT 输出协议；原生检查使用独立协议常量，实际播放需在隔离 UWP 预览包中验证解码帧与输出像素。
- `BackgroundVideoView` 按面板 DIP 尺寸与 `DisplayInformation.RawPixelsPerViewPixel` 配置 DXGI 交换链：
  - 仅监听 `SizeChanged` 与 `DpiChanged`，**不监听 `SwapChainPanel.CompositionScaleChanged`**，避免画布缩放时同步修改 `MatrixTransform` 与 LibVLC 异步后缓冲 `ResizeBuffers` 失步抖动；
  - 将交换链像素长边限制在 `4096`，并按比例设置精确覆盖面板 DIP 的 `MatrixTransform`。
- VLC 3 不将负数 `input-repeat` 视为无限循环：背景通过 `EndReached` 调度到所属 UI 线程后执行 `Stop` / `Play` 重播，并在有效视频输出建立后重新应用裁剪比例。
- `LibVLCSharp` 回调的 `sender` 是内部事件管理器，订阅事件时必须在闭包中捕获对应的播放器实例，不得通过 `sender` 识别播放器。
- VLC 3 的 WinRT 音频输出在初始化前会忽略 `Mute`，初始化后静音又会影响整个音频会话。视频壁纸通过 `:audio-language=none` 禁止自动选轨，发现音轨后按当前场景设置单独选轨，循环重播也遵守这一规则。
- 主包声明 `backgroundMediaPlayback`，避免 Windows 按后台策略静音锁屏音频。该能力覆盖整个应用，因此窗口隐藏或页面退场时需主动关闭壁纸音轨。
- 视频背景与静态壁纸共用背景视口的退场与视差动画。

## 循环、单次播放与空闲暂停

- 锁屏、全屏预览与编辑器画布均遵循场景的「仅播放一次」，每次进入或换片后播放一遍，停在末帧。编辑器中取消勾选即可恢复循环。场景缩略图仍提取起始帧。
- 仅锁屏与全屏预览按应用设置决定循环视频是否在空闲后暂停，默认使用电池供电且无操作满 5 分钟时生效。电池状态不可用或没有电池时不视为电池供电。
- 每个视图独立使用单调时钟记录输入。页面监听包含组件已处理的指针、滚轮和按键事件，不改变输入路由。仅在本轮自然结束时检查空闲时长，超时后到片尾前的操作可以取消暂停。
- 暂停时保留播放器与交换链，不执行重播。输入或策略变化使空闲条件失效时从头重播。应用恢复时重新判断是否允许重播，避免唤醒已播完的单次视频。
- 可能停在末帧的视频在取得视频轨道尺寸后保留完整画幅，考虑像素宽高比和旋转方向，由合成层居中等比铺满。播完后 VLC 不再处理交换链尺寸请求，切换分辨率或 DPI 时按实际缓冲区尺寸更新显示矩阵，保留原像素。
- 末帧停留期间，仅修改 `MatrixTransform` 不会刷新已显示的画面。双缓冲 `FlipSequential` 交换链在进入停留状态时将上一帧复制到另一缓冲区，随后仅在布局或 DPI 变化时重新 `Present`，无需重启解码。
