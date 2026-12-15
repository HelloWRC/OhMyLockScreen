# 视频播放库约定

- 播放库不依赖场景模型或主应用服务。跨窗口仅共享纯数据、时钟与音源所有权，XAML、交换链和解码会话归各自控件所有。
- 播放热路径不回读硬解纹理。预乘 Alpha 仅执行一次。尺寸只跟踪布局与 DPI，禁止监听 `CompositionScaleChanged` 重建视频缓冲。
- FFmpeg 原生版本与绑定一起维护，升级时验证 x86、x64 的字段布局、原生依赖和透明视频输出。详见 [动态视频背景](../docs/architecture/video-background.md)。
