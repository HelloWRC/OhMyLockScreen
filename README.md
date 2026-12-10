> [!caution]
> 本应用还在早期实验阶段，可能会出现不稳定的情况，请谨慎在主力设备上使用。

<div align="center">

# <img height="28" src="./OhMyLockScreen/Assets/Logo@64w.png" width="28"/> OhMyLockScreen

![banner](image/README/OMLS_Banner.webp)

[![Stars](https://img.shields.io/github/stars/HelloWRC/OhMyLockScreen?label=Stars)](https://github.com/HelloWRC/OhMyLockScreen)
[![正式版 Release](https://img.shields.io/github/v/release/HelloWRC/OhMyLockScreen?style=flat-square&color=%233fb950&label=正式版)](https://github.com/ClassIsland/ClassIsland/releases/latest)
[![测试版 Release](https://img.shields.io/github/v/release/HelloWRC/OhMyLockScreen?include_prereleases&style=flat-square&label=测试版)](https://github.com/ClassIsland/ClassIsland/releases/)<br/>
![.NET 版本](https://img.shields.io/badge/.NET-10-512bd4?style=flat-square)
![WinUI 2](https://img.shields.io/badge/WinUI%202-0078D4?style=flat-square&logo=windows&logoColor=white)
![GitHub Repo size](https://img.shields.io/github/repo-size/HelloWRC/OhMyLockScreen?style=flat-square&color=3cb371)
[![GitHub Repo Languages](https://img.shields.io/github/languages/top/HelloWRC/OhMyLockScreen?style=flat-square)](https://github.com/ClassIsland/ClassIsland/search?l=c%23)

**你的锁屏，如你所想。**

OhMyLockScreen 是一款适用于 Windows 的锁屏自定义工具，可以实现在不替换系统文件和注入系统进程的前提下干净地自定义系统锁屏界面。本应用基于 .NET 10 + UWP 构建。

OhMyLockScreen 不能——且以后也不会——替换或修改锁屏后的登录界面。

**[🚀 软件下载](https://get.microsoft.com/installer/download/9pnh2x9k2v25?referrer=appbadge&cid=gh-directlink) | [💬 QQ群](https://qm.qq.com/q/deGCj77jv)**


</div>

## 功能

- [x] 直观的编辑界面
- [x] 自定义锁屏页面为你喜欢的样子
- [x] 设置动态锁屏壁纸
- [x] 通过组件系统自由组合锁屏界面的元素
- [x] 通过特性系统为界面元素应用各种各样的样式
- [x] 分享和导入锁屏场景
- [ ] 更多功能正在开发中……

## 开始使用

首先确保您的系统满足以下要求：

- Windows 11 或更新系统，x64 架构
- 用户没有禁用 UAC[^1]
- 用户不能以未受 UAC 筛选的内置 Administrator 账户登录[^1]

不满足以上要求的平台不受开发者的支持，应用也可能无法在这些平台上正常工作。

<a href="https://get.microsoft.com/installer/download/9pnh2x9k2v25?referrer=appbadge" target="_self" >
	<img src="https://get.microsoft.com/images/zh-cn%20dark.svg" width="200"/>
</a>

下载并安装后需要参考文档[激活锁屏](./docs/activating-lockscreen.md)中的指引将应用设置为锁屏提供方。

你也可以在 [Actions](https://github.com/HelloWRC/OhMyLockScreen/actions/workflows/build_release.yml) 找到基于最新提交的构建。

> [!warning]
> **Actions 构建可能包含严重缺陷或高度未完成的功能，不建议大多数用户日常使用。** 考虑到这些构建主要面向技术群体，我鼓励你自行探索部署方式，在此不做详细介绍。
>
> 此外，Actions 构建使用自签名证书签署，请在测试完成后尽快卸载自签名证书，以减少安全风险。

## 开发

### 开发环境

- 在 Windows 上安装 Git 和 .NET 10 SDK，并开启开发人员模式。
- 安装 Visual Studio 2026，选择「WinUI 应用程序开发」工作负载，并勾选以下组件。安装详情请参阅[微软 UWP 开发环境文档](https://learn.microsoft.com/zh-cn/windows/uwp/dotnet-native/modernize-uwp-apps-with-dotnet)。
  - UWP 工具
  - Windows 11 SDK（`10.0.26100.0`）
  - C++ UWP 工具（含 VC++ v14 UWP 运行库及 x86/x64 MSVC 工具）

### 运行项目

1. 克隆仓库后，用 Visual Studio 打开 `OhMyLockScreen.slnx`，将 `OhMyLockScreen` 设为启动项目。
2. 选择 `Debug | x64`（也支持 `x86`），按 `F5` 部署并运行。
3. 如果部署提示缺少签名证书，请在主项目的打包设置中创建并选择本地测试证书，证书主题须与 `Package.appxmanifest` 中的 `Publisher` 一致。
4. 如需测试系统锁屏，请在应用的【设置】→【通用】中开启「替换系统锁屏实现」，再按 `Win + L`。修改代码后，请重新部署再测试。

## 常见问题

### 1. 可以修改登录界面吗？就是要我输密码/PIN 的那个？

答：不能。Windows 提供的接口能且仅能修改登录前的锁屏页面。修改系统登录认证界面不是本应用的开发目标，以后也不会加入到本应用中，

### 2. 我被卡在锁屏进不了登录界面了怎么办？

答：按 <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Del</kbd> 以强制解锁，进入登录界面。

### 3. 怎么恢复系统锁屏？

答：使用[LockScreenSwitcher](https://github.com/HelloWRC/LockScreenSwitcher/releases/latest)切换回 Windows 默认锁屏即可。

### 4. 怎么彻底卸载？卸载后会有残留吗？

答：首先按上一问的方法恢复系统锁屏，然后在系统设置直接卸载即可。由于本应用对系统的修改仅限于用户注册表中声明的锁屏提供者值，所以在按此步骤操作的情况下，一般不会留下残留。

> [!note]
> 由于直接卸载不会清除注册表，且 explorer 存在缓存特性，在没有恢复系统锁屏的情况下卸载应用可能会导致在注销前锁屏均无法使用，一般重启后就会回退到默认锁屏。如果您被困在了锁屏界面，可按照第二问的方式脱困。

> [!warning]
> 卸载应用将抹除包括但不限于场景配置等所有应用数据文件。

### 5. 应用占用大吗？

答：通常情况下，在锁屏页面生命周期下，应用仅会在进入锁屏时由系统拉起，并在解锁不久后退出，不会在电脑正常使用的情况下在后台驻留并持续占用资源。 

此外，在显示锁屏时，可能会总共占用约 100~300 MB 的内存（包含任务管理器中看到的物理内存占用和提交内存占用），且随着场景复杂度的增加，占用可能会更高。我们在后续会尝试持续改进应用的资源占用情况。

## 许可证

本项目基于 [GPLv3](./LICENSE) 获得许可。

[^1]: Windows 的神秘限制，虽然很奇葩，但确实是这样的。在不满足这两点的情况下系统不会激活含系统内置锁屏和 OMLS 在内的任何 UWP 锁屏实现，这种情况下系统会回退到回退锁屏。且由于这个回退锁屏和系统默认锁屏外观十分相似，所以大多数用户在未使用 OMLS 时难以察觉此差异。