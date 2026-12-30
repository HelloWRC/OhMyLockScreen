# 架构决策记录（ADR）索引

本目录记录项目中的重要架构决策及其背景、原因与约束。

- [ADR-0001：以统一 Full-Trust `NativeHost` 承接特权与会话级能力](0001-nativehost-for-privileged-and-session-operations.md)
- [ADR-0002（已被 ADR-0006 取代）：固定使用 GPL 维护版 `LibVLC.UWP` 并自建 `VideoSwapChain`](0002-libvlc-uwp-and-custom-video-swapchain.md)
- [ADR-0003：采用链式装饰器 `ChainedDecorator` 与纯 Composition 合成视觉特效](0003-chained-decorator-and-composition-effects.md)
- [ADR-0004：本地 MCP 服务采用 HTTP.sys Split-Queue 与无状态 Streamable HTTP](0004-http-sys-split-queue-mcp-server.md)
- [ADR-0005：使用 NativeHost 读取 Wallpaper Engine 内容库](0005-wallpaper-engine-library-nativehost.md)
- [ADR-0006：使用 FFmpeg 和独立 D3D11 视频控件](0006-ffmpeg-video-surface.md)
- [ADR-0007：以 FutariNo 统一全信任服务和双向 RPC](0007-futarino-rpc-host.md) 部分取代 ADR-0001、ADR-0004 和 ADR-0005。
- [ADR-0008 独立桌面预览与共享 FutariNo 服务宿主](0008-desktop-scene-lifetime.md)（含屏保冷启动） 更新 ADR-0007 的单客户端约定。
- [ADR-0009 托管属性分离生效值与基础值](0009-managed-properties.md)
