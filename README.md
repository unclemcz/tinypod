# tinypod

**tinypod** 是一个用Avalonia开发的理论上是跨平台的播客客户端，通过本地whisper模型**把播客音频转成带时间戳的文字**，再通过兼容OpenAI接口把文字**翻译成目标语言**。

**当前只在Ubuntu2604下开发测试**

---
## 演示视频
<p align="center">
  <video src="ReadMeImages/Kooha-2026-11-11-14-37-57.mp4" width="880" height="500" controls>
</video>
<br>
播放支持键盘操作，空格键-播放/暂停，左右方向键-快退/进30秒
</p>

## 界面功能

### 已订阅

左栏是订阅的播客，右栏是它的单集，支持搜索。

<p align="center">
  <img src="ReadMeImages/2026-11-10%2020-35-08.png" alt="已订阅" width="880">
</p>

### 转写与翻译

左边是whisper识别出来的原文，右边是译文，支持滚动。顶部可以切「原文 / 双语 / 译文」，字号用 A− / A+ 调。

<p align="center">
  <img src="ReadMeImages/2026-11-10%2020-45-11.png" alt="转写与翻译" width="880">
</p>

### 批量转译

播客可以按状态筛选，「批量转写」「批量翻译」一次性处理。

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

配置whisper模型，翻译接口等。

<p align="center">
  <img src="ReadMeImages/2026-11-10%2020-36-02.png" alt="订阅设置" width="880">
</p>

---

## 构建与运行

```bash
dotnet build            # 调试版
dotnet build -c Release # 发布版
dotnet run              # 运行
```

> **本地构建默认包含 CUDA**：`dotnet build` / `dotnet run` 不带 `-r`，会把 Whisper 的所有后端都放进产物（`cpu;noavx;vulkan;openvino;cuda;coreml`），有 NVIDIA 显卡和 CUDA 运行时（驱动不够，还要 `libcudart`）的机器直接就能用上显卡。只有带 `-r` 的构建（`dotnet publish -r …`、`dotnet deb`）才换成不含 CUDA 的小集合，见下面「打包为deb」一节。

> **关于 NuGet 源**：`nuget.config` 把包源固定成了华为云镜像，国内拉包快很多。想用官方 nuget.org 或别的镜像，把那个 `<add key="huaweicloud" .../>` 换掉即可。


| 目标平台 | 发布命令 | publish 出来 |
| --- | --- | --- |
| ‌Windows x64‌ | dotnet publish -c Release -r win-x64 --self-contained true | 272 MB |
| ‌macOS Intel‌ | dotnet publish -c Release -r osx-x64 --self-contained true | 113 MB |
| ‌macOS Apple Silicon‌ | dotnet publish -c Release -r osx-arm64 --self-contained true | 121 MB |
| ‌Linux x64‌ | dotnet publish -c Release -r linux-x64 --self-contained true | 171 MB |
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
export DOTNET_ROLL_FORWARD=Major
# 生成默认的包，不含cuda，包含cuda的完整包见后面
dotnet deb -c Release -r linux-x64
dotnet deb -c Release -r linux-arm64
```
产物：`bin/Release/net10.0/linux-x64/tinypod.0.1.0.linux-x64.deb`（39 MB）

**带 CUDA 后端的包**（仅限于NVIDIA显卡的用户）：
linux-x64
```bash
dotnet msbuild /t:CreateDeb /p:RuntimeIdentifier=linux-x64 /p:TargetFramework=net10.0 \
  /p:Configuration=Release "/p:WhisperBackends=cpu%3Bnoavx%3Bvulkan%3Bopenvino%3Bcuda"
```
linux-arm64
```bash
dotnet msbuild /t:CreateDeb /p:RuntimeIdentifier=linux-arm64 /p:TargetFramework=net10.0 \
  /p:Configuration=Release "/p:WhisperBackends=cpu%3Bnoavx%3Bvulkan%3Bopenvino%3Bcuda"
```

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
