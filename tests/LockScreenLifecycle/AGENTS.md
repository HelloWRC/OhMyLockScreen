# LockScreenLifecycle 测试项目约定

本文件记录自动化测试项目（`tests/LockScreenLifecycle/LockScreenLifecycle.csproj`）的专属约定。

- 自动检查使用模拟宿主与独立临时目录，避免修改真实锁屏配置或本地应用状态。
- `TestEnvironment` 显式置空 `App.SentryDsnOverride` 与 `App.CurrentSentryUid`，确保测试过程不产生外部遥测上报。
