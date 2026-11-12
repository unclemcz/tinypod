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

> **关于 NuGet 源**：`nuget.config` 把包源固定成了华为云镜像，国内拉包快很多。想用官方 nuget.org 或别的镜像，把那个 `<add key="huaweicloud" .../>` 换掉即可。


| 目标平台 | 发布命令 |
| --- | --- |
| ‌Windows x64‌ | dotnet publish -c Release -r win-x64 --self-contained true |
| ‌macOS Intel‌ | dotnet publish -c Release -r osx-x64 --self-contained true |
| ‌macOS Apple Silicon‌ | dotnet publish -c Release -r osx-arm64 --self-contained true |
| ‌Linux x64‌ | dotnet publish -c Release -r linux-x64 --self-contained true |
| ‌Linux ARM64‌ | dotnet publish -c Release -r linux-arm64 --self-contained true |

---
## 打包为deb （dotnet-deb）
```
dotnet tool install --global dotnet-deb
dotnet deb install

-- export DOTNET_ROLL_FORWARD=Major
dotnet deb -c Release -r linux-x64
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
