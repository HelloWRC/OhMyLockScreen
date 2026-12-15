# ADR-0002：固定使用 GPL 维护版 `LibVLC.UWP` 并自建 `VideoSwapChain`

## 状态

已由 [ADR-0006](0006-ffmpeg-video-surface.md) 取代。以下记录仅说明历史决策。

## 背景

动态视频背景需要长期稳定播放并安全释放 D3D11 与播放资源，而旧版依赖与官方封装存在两个已知泄漏问题：
- 旧版 `VideoLAN.LibVLC.UWP` 内含的 VLC 3.0.16 存在 WinRT D3D11 设备重复 `AddRef` 泄漏；
- `LibVLCSharp.VideoView` 内部存在全局匿名事件引用，会导致视图无法回收。

## 决策

- 固定使用 GPL 维护版 `LibVLC.UWP`，禁止换回旧版 `VideoLAN.LibVLC.UWP`。
- 使用自有的 `BackgroundVideoView` / `VideoSwapChain` 管理交换链与播放生命周期，按「停止并销毁播放器 → 解绑面板与交换链 → D3D `ClearState`/`Flush` → 释放上下文和设备」顺序释放。
- 通过 `TrimLibVlc.targets` 仅按白名单打包本地视频/音频/D3D11/截图所需插件，剔除 `sdk`/`lua`/网络/字幕/推流插件。

## 后果与约束

- 交换链宽高私有数据 GUID 必须持续匹配 VLC WinRT 输出协议。
- 仅监听 `SizeChanged` 与 `DpiChanged`（不监听 `SwapChainPanel.CompositionScaleChanged`），避免画布缩放时与 LibVLC 异步 `ResizeBuffers` 失步抖动。
- VLC 3 不将负数 `input-repeat` 视为无限循环，循环播放需通过 `EndReached` 切回 UI 线程执行 `Stop`/`Play` 并在有效输出建立后重设裁剪比例。
