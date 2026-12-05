<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/logo-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="docs/images/logo-light.svg" />
  <img alt="FGO Auto Logo" src="docs/images/logo-light.svg" width="160" />
</picture>

# FGO Auto

**基于图像识别与 ADB 的 Windows 端 FGO 自动点击助手**

解放双手，专注享受游戏

<p>
  <a href="https://github.com/Maplelanyan/FGOAUTO/releases">
    <img alt="GitHub Release" src="https://img.shields.io/github/v/release/Maplelanyan/FGOAUTO?include_prereleases&style=flat-square&color=007AFF" />
  </a>
  <a href="https://github.com/Maplelanyan/FGOAUTO/releases">
    <img alt="GitHub Downloads" src="https://img.shields.io/github/downloads/Maplelanyan/FGOAUTO/total?style=flat-square&color=34C759" />
  </a>
  <a href="https://github.com/Maplelanyan/FGOAUTO/stargazers">
    <img alt="GitHub Stars" src="https://img.shields.io/github/stars/Maplelanyan/FGOAUTO?style=flat-square&color=FF9500" />
  </a>
  <img alt="Platform" src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D6?style=flat-square" />
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" />
  <a href="LICENSE">
    <img alt="MIT License" src="https://img.shields.io/github/license/Maplelanyan/FGOAUTO?style=flat-square&color=AF52DE" />
  </a>
</p>

[核心功能](#核心功能) · [界面预览](#界面预览) · [快速开始](#快速开始) · [规则模式](#规则执行模式) · [下载发行版](https://github.com/Maplelanyan/FGOAUTO/releases/latest)

</div>

---

<div align="center">
  <img src="docs/images/preview-light.png" alt="FGO Auto 浅色主界面" width="96%" />
</div>

## 核心功能

- **零配置设备发现**：启动自动扫描本机模拟器端口并识别 USB 设备，内置 `adb.exe`，退出时自动清理拉起的 ADB 进程，不留后台残留。
- **60fps 实时预览 & 原图框选**：基于 `scrcpy` 的纯视频流实时预览（最小化自动暂停渲染以节省 CPU）；框选时定格原始分辨率画面，松手即可命名并一键加入套装。
- **灵活的规则与多套装管理**：支持多套装自由切换与复制、单条规则临时启停、独立触发次数上限（任一达限自动停机）、实时搜索过滤，所有修改即时生效并自动保存。
- **智能选卡与宝具优先**：上半屏自动识别可用宝具从左到右优先施放，下半屏按 5 卡位合并普通指令卡随机补齐三张，逐张复核防误点。
- **可视化测试匹配**：点「测试匹配」直接在预览图上高亮绘制命中框、匹配分数与点击中心点，调阈值直观高效。
- **防误触快速点击**：复用设备端长连接组件完成高速截图与点击前二次采样校验，切屏或画面超时自动取消点击。
- **现代双色外观**：支持浅色 / 深色主题一键切换、可拖拽/折叠右侧工作台（专注挂机视图）及矢量路径开屏动画。

## 界面预览

### 深色专注预览（收起侧栏）

<div align="center">
  <img src="docs/images/preview-dark-compact.png" alt="深色专注预览" width="96%" />
</div>

### 矢量路径开屏动画

| 浅色外观 | 深色外观 |
| :---: | :---: |
| <img src="docs/images/splash-light.png" alt="浅色开屏动画" /> | <img src="docs/images/splash-dark.png" alt="深色开屏动画" /> |

## 快速开始

### 方式一：直接下载运行（推荐）

1. 前往 [Releases](https://github.com/Maplelanyan/FGOAUTO/releases/latest) 下载最新的 `FgoAuto-vX.X.X-win-x64.zip`。
2. 解压到任意文件夹，双击运行 `FgoAuto.exe`（独立自包含版，无需安装 .NET 运行时或额外配置 ADB）。

### 方式二：从源码运行

需要安装 [.NET 10 SDK](https://dotnet.microsoft.com/)：

```bash
git clone https://github.com/Maplelanyan/FGOAUTO.git
cd FGOAUTO
dotnet run
```

### 上手四步走

1. **连接设备**：开启模拟器或 Android 设备的 USB 调试，启动程序后在顶部选择设备即可开启实时预览。
2. **框选目标**：点击预览栏 **「框选目标」**，拖选游戏按钮或图标，命名后一键加入当前套装或设为宝具卡。
3. **配置参数**：在右侧 **「规则套装」** 中选中规则，调节执行方式、匹配阈值（默认 `0.82`）、触发次数上限或单独开关，修改自动保存。
4. **开始执行**：点击右上角 **「开始执行」** 即可自动监控点击；期间可随时停止或点击右上角折叠按钮进入专注预览模式。

## 规则执行模式

| 模式 | 默认命名识别 | 行为说明 |
| --- | --- | --- |
| **普通单点** | 默认 | 画面唯一匹配命中时点击中心；未跳转场景时自动复核补点 |
| **列表首项** | 以 `助战` 结尾或 `Support` | 全屏多处匹配时选择最上方一项，适合好友助战列表 |
| **宝具优先** | 以 `宝具` / `大招` 结尾或 `NP` | 仅匹配上半屏，从左到右优先选用可用宝具 |
| **普通指令卡** | `红卡` / `蓝卡` / `绿卡` 等 | 仅匹配下半屏 5 卡位，在选中宝具后随机补齐三张，逐张复核点击 |
| **2 秒后触发** | 手动选择 | 目标持续唯一匹配满 2 秒后再复核点击 |

> 💡 **框选建议**：尽量包含目标的独特边缘或固定文字，避开动态光效、纯色区域以及会变化的数字。

<details>
<summary><b>本地数据目录与快捷键说明（点击展开）</b></summary>

### 本地数据目录

所有配置、模板与日志均保存在本机 `%LOCALAPPDATA%\FgoAuto`（可在右上角设置面板一键打开）：

| 路径 | 用途 |
| --- | --- |
| `templates/` | 共享图片模板库（所有套装共用） |
| `rule-sets.json` | 规则套装配置 |
| `ui-settings.json` | 外观主题、侧栏与启动动画偏好 |
| `logs/` | 运行日志（启动时自动清理，保留最近 20 份 / 7 天内） |

### 常用快捷键

- `Esc`：跳过开屏动画 / 取消框选 / 关闭测试匹配标注 / 取消套装重命名或删除确认
- `Ctrl + S`：立即保存全部套装配置
- `Enter`：确认框选命名 / 确认规则或套装改名

</details>

## 技术栈与致谢

- [.NET 10](https://dotnet.microsoft.com/) / [Avalonia 12](https://avaloniaui.net/) / [CommunityToolkit.Mvvm](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/) / [OpenCvSharp4](https://github.com/shimat/opencvsharp)
- 实时视频预览采用 [scrcpy 5.0.1](https://github.com/Genymobile/scrcpy/releases/tag/v5.0.1) 官方服务端（Apache 2.0，见 [Assets/scrcpy-LICENSE.txt](Assets/scrcpy-LICENSE.txt)），仅用于只读视频流，不安装 APK。
- 随程序提供预编译的 `Assets/fgo-capture.jar`（通过 `app_process` 临时运行，停止后自动退出）。

## 开源协议与声明

- 本项目基于 [MIT License](LICENSE) 开源。
- 本工具仅用于个人学习与减少重复性操作，所有图像识别与点击均在本地完成，不修改游戏客户端与网络数据包；使用本工具产生的任何后果请自行承担。
