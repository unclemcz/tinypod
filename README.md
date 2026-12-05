# tinypod

**tinypod** 是一个用Avalonia开发的理论上是跨平台的播客客户端，通过本地whisper模型**把播客音频转成带时间戳的文字**，再通过兼容OpenAI接口把文字**翻译成目标语言**。

**当前只在Ubuntu2604下开发测试，默认提供linux-x64.deb包，其他平台请自行编译。**

> **运行依赖**：播放单集需要机器上装有 ffplay，语音转写需要 ffmpeg。安装方式见下文「外部依赖（ffmpeg）」。


---
## 演示视频
<p align="center">
  <img src="ReadMeImages/Kooha-2026-12-01-15-15-57.gif" alt="tinypod 功能演示" width="880">

<br>
播放支持键盘操作，空格键-播放/暂停，左右方向键-快退/进30秒
</p>

## 界面功能

### 已订阅

左栏是订阅的播客，右栏是它的单集，支持搜索。未听完的节目会记住播放位置：切换到其他节目或退出应用后再播放，会从上次的位置继续。点击播放条右侧的总时长，可以切换显示剩余播放时间。

<p align="center">
  <img src="ReadMeImages/2026-11-10%2020-35-08.png" alt="已订阅" width="880">
</p>

### 转写与翻译

左边是whisper识别出来的原文，右边是译文，支持滚动。顶部的播客与节目选择以已下载的音频文件为准：即使播客已取消订阅、或节目已从 feed 中消失，只要音频还在下载文件夹里，就能在这里选到。顶部可以切「原文 / 双语 / 译文 / 导语 / 总结」，字号用 A− / A+ 调。导语是节目简介，保留 feed 里的 HTML 格式（段落、加粗、链接、列表），其中的单词同样可以查词；取词默认使用词典接口，也可以在「设置 → 取词」中改用已配置的 AI 翻译接口，由模型返回音标和目标语言解释。总结按需生成——第一次点击会询问是否调用翻译所用的 AI 模型把原文提炼成概要，生成后保存在音频旁边，下次打开直接显示。

<p align="center">
  <img src="ReadMeImages/2026-11-10%2020-45-11.png" alt="转写与翻译" width="880">
</p>

### 批量转译

以已下载的音频为基础，所有播客的节目按「未转写」「未翻译」等状态筛选，「批量转写」「批量翻译」一次性处理；播客更新后从 feed 里消失的节目，只要音频还在下载文件夹里，也照样列出来。

<p align="center">
  <img src="ReadMeImages/2026-11-10%2020-46-50.png" alt="批量转译" width="880">
</p>

### 订阅管理

按关键词通过iTunes接口搜播客，支持批量刷新和批量取消订阅。

<p align="center">
  <img src="ReadMeImages/2026-11-10%2020-47-35.png" alt="订阅管理" width="880">
</p>

### 订阅统计

一些统计数据。

<p align="center">
  <img src="ReadMeImages/2026-11-10%2020-47-45.png" alt="订阅统计" width="880">
</p>

### 订阅设置

配置whisper模型、翻译接口，以及取词使用词典接口还是 AI 翻译接口。

<p align="center">
  <img src="ReadMeImages/2026-11-10%2020-36-02.png" alt="订阅设置" width="880">
</p>

---

## 外部依赖（ffmpeg）

tinypod 本身**不包含播放器，也不包含音频处理工具**，运行时依赖机器上安装的 **ffmpeg**（它同时提供 `ffplay`）：

| 功能 | 需要的程序 | 说明 |
|---|---|---|
| 播放单集 | `ffplay`（优先）、`mpv`、`vlc` | 任意一个在 PATH 上即可播放；`ffplay` 和 `mpv` 会上报播放位置，进度条更准确 |
| 语音转写 | `ffmpeg` | 必备 |

- `apt install ./tinypod.deb` 会自动安装（`ffplay` 也在 ffmpeg 包里）；自行编译或其它平台请按下面的方式安装。
- 应用只认 PATH。仅通过 Flatpak 安装的播放器不会出现在 PATH 中，应用找不到。

### Ubuntu / Debian 

```bash
sudo apt update
sudo apt install ffmpeg
```

Ubuntu 桌面版通常已经预装（可用 `ffplay -version` 确认）。

### 其它 Linux

用发行版自己的包管理器安装 `ffmpeg` 即可。

### Windows

Windows **不自带 ffmpeg**，需要手动安装。任选一种方式：

```powershell
# winget
winget install Gyan.FFmpeg

# Chocolatey
choco install ffmpeg

# Scoop
scoop install ffmpeg
```

也可以从 [gyan.dev](https://www.gyan.dev/ffmpeg/builds/) 或 [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds/releases) 下载压缩包，解压后把其中的 `bin` 目录加入 PATH。

安装后**新开一个命令行窗口**验证：

```powershell
where ffplay
ffplay -version
```

### macOS

```bash
brew install ffmpeg
```

---

## 构建与运行

```bash
dotnet build            # 调试版
dotnet build -c Release # 发布版
dotnet run              # 运行
```

> **所有构建都包含 CUDA**：`dotnet build`、`dotnet run`、`dotnet publish -r …` 和 `dotnet deb` 的产物都带着 Whisper 的全部后端（`cpu;noavx;vulkan;openvino;cuda;coreml`）。有 NVIDIA 显卡和 CUDA 运行时的机器直接就能用上显卡，没有显卡的机器自动回退到 CPU 后端。

> **关于 NuGet 源**：`nuget.config` 把包源固定成了华为云镜像，国内拉包快很多。想用官方 nuget.org 或别的镜像，把那个 `<add key="huaweicloud" .../>` 换掉即可。


| 目标平台 | 发布命令 | publish 出来 |
| --- | --- | --- |
| ‌Windows x64‌ | dotnet publish -c Release -r win-x64 --self-contained true | 961 MB |
| ‌macOS Intel‌ | dotnet publish -c Release -r osx-x64 --self-contained true | 113 MB |
| ‌macOS Apple Silicon‌ | dotnet publish -c Release -r osx-arm64 --self-contained true | 121 MB |
| ‌Linux x64‌ | dotnet publish -c Release -r linux-x64 --self-contained true | 877 MB |
| ‌Linux ARM64‌ | dotnet publish -c Release -r linux-arm64 --self-contained true | 113 MB |

> 产物里只有目标平台的 Whisper 原生库（见下面「打包为deb」一节）。`--self-contained true` 写不写都行：csproj 里 `SelfContained` 对带 `-r` 的构建已经打开了。

---
## 打包为deb （dotnet-deb）

### 关于 Whisper.net.AllRuntimes

| 目录 | 内容 | 大小 |
|---|---|---|
| `runtimes/cuda12/` | CUDA 12（linux-x64 + win-x64） | 1.1 GB |
| `runtimes/cuda/` | CUDA 13（linux-x64 + win-x64） | 312 MB |
| `runtimes/vulkan/` | Vulkan（linux-x64 + win-x64） | 116 MB |
| `runtimes/noavx/`、`runtimes/openvino/` | 无 AVX 的 CPU、OpenVINO | 12 MB |
| `runtimes/coreml/` | CoreML（只有 macOS） | 5.3 MB |
| `runtimes/linux-*`、`runtimes/macos-*`、`runtimes/win-*` | CPU 和其它平台 | 22 MB |



### 命令

```bash
# 一次性的准备
dotnet tool install --global dotnet-deb
dotnet deb install          # 生成 Directory.Build.props（Packaging.Targets）

# 打包（这个工具要 .NET 9，机器上只有 .NET 10 时要这一行）
# 有如下提醒时执行下面一句命令 You must install or update .NET to run this application.
export DOTNET_ROLL_FORWARD=Major

dotnet deb -c Release -r linux-x64
dotnet deb -c Release -r linux-arm64
```

产物：
- `bin/Release/net10.0/linux-x64/tinypod.*.*.*.linux-x64.deb`（约 261 MB，含 CUDA 12 / CUDA 13 后端）
- `bin/Release/net10.0/linux-arm64/tinypod.*.*.*.linux-arm64.deb`（约 30 MB，arm64 没有 CUDA 后端）

---
## 打包为dmg
待补充
## 打包为exe
待补充
---
## 数据存储路径

| 数据类型 | Windows | Linux / macOS |
|---|---|---|
| 设置 | `%APPDATA%\tinypod\settings.json` | `~/.config/tinypod/settings.json` |
| 订阅列表 | `%APPDATA%\tinypod\subscriptions.json` | `~/.config/tinypod/subscriptions.json` |
| 收听记录 | `%APPDATA%\tinypod\history.json` | `~/.config/tinypod/history.json` |
| 音频文件 | `%LOCALAPPDATA%\tinypod\media\` | `~/.local/share/tinypod/media/` |
| 语音模型 | `%LOCALAPPDATA%\tinypod\models\` | `~/.local/share/tinypod/models/` |

---

## 开源许可

MIT
