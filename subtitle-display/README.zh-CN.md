# 字幕显示器

[English](README.md)

**把 Sunflower 的英文和翻译放到桌面或 OBS 画面上。** 字幕显示器是免费的 Windows 工具，为 OBS 自带的浏览器来源提供透明字幕页面。把同一个来源加到摄像头、电脑 A 和 PPT 场景，就能逐个检查切换时的字幕。

**当前版本 1.3.1。** 1.3.0 在勾选“直接读取 Sunflower 实时字幕”后可能没有文字。以前为此取消过勾选的，升级后请重新勾选并试讲。

本软件为独立工具，与 Sunflower AI、OBS 和 Zoom 没有隶属关系。会场、识别和翻译由 Sunflower 提供。

![OBS 输出设置](screenshots/obs-output-zh.png)

## 功能和测试范围

- 选择英文、翻译或双语，调整顺序、字体、描边和背景。默认每种语言最多两行，停止更新两秒后隐藏。
- 桌面和 OBS 输出可分别开关。OBS 的字号、宽度和位置可单独调整。
- “Sunflower”分别显示上次收到英文和译文的时间。两路都没有文字时，可自动改读可见的会场页面。显示“备用读取”时请保持该标签页可见。
- 局域网默认关闭。启用时需要带访问码的完整网址。字幕文字不写入文件。

1.3.1 在一台 64 位 Windows Server 2022 电脑上用模拟字幕和 Edge 测试。两轮 120 分钟测试在上一次构建上完成，它与 1.3.1 只有版本号不同；测试中，计划中断以外未发现漏句、重复或错序。1920×1080 和 1280×720 下字幕框外透明。模拟断线后页面能重连。

**未测试，尚未在真机上确认**　在真实会场，英文和翻译都能连接，但检查时没有收到文字。仍需核对真实讲话、浏览器最小化和切换标签、OBS 场景切换、虚拟摄像头、Zoom、双机延迟和防火墙，以及 Windows 10 / 11、32 位版运行、安装、升级和卸载。

## 系统要求

- Windows 10（1809 及以上）或 Windows 11
- 能访问 app.sunflowerai.io，并有正在使用的 Sunflower 会场
- Microsoft WebView2 运行库；缺少时由安装程序安装
- 需要在直播画面中显示字幕时，另需 OBS

## 下载与安装

在 [1.3.1 发布页](https://github.com/lofophil/software/releases/tag/subtitle-display-v1.3.1)下载一个文件：

| Windows | 文件 |
|---|---|
| 64 位（推荐） | `SubtitleDisplay-Setup-1.3.1.exe` |
| 32 位 | `SubtitleDisplay-Setup-1.3.1-x86.exe` |
| 64 位，免安装 | `SubtitleDisplay-Portable-1.3.1-x64.zip` |

旧版下载见[更新记录](CHANGELOG.md)。

安装包没有数字签名，Windows 可能显示“未知发布者”。请用 PowerShell 的 `Get-FileHash` 核对同一发布页 `SHA256SUMS.txt` 中对应文件的完整 SHA-256。校验不符时不要运行。便携版须完整解压后打开 `SubtitleDisplay.exe`。

## 第一次使用

1. 在“Sunflower”中勾选“直接读取 Sunflower 实时字幕”，填写房间号并按 Enter，选择简体中文。请人讲话，确认两路“最近收到文字”都在更新。
2. 打开“OBS 输出”。首选在 OBS 电脑上选“本机”，无需修改防火墙。备用方案是在另一台电脑选“局域网”，选择网卡，核对专用网络权限后复制完整网址。
3. 在 OBS 添加“浏览器”来源，粘贴网址，尺寸与画布一致，拖到最上层。开播前点“发送测试字幕”。若采集屏幕已有桌面字幕，请关闭桌面字幕。
4. 在其他场景用“添加现有”选同一来源。切换场景，另用一台设备加入 Zoom 检查节目画面。

两种用法的分步设置、常见问题和直播前检查清单见[用户手册](docs/manual.zh-CN.md)。

![Sunflower 连接设置](screenshots/sunflower-zh.png)

![内容与样式设置](screenshots/style-zh.png)

截图使用模拟字幕和占位的房间号。您的端口号可能不同。

## 已知限制

- 网络停住不足约 9 秒时可能识别不出来，恢复后，这几秒的句子会快速显示一遍。
- Sunflower 网站能打开、只有字幕通道停住时，状态仍为绿色，恢复后旧句子会快速显示一遍。请看“最近收到文字：几秒前”，不要只看绿色状态。有人讲话而秒数一直增加时，取消勾选“直接读取”再重新勾选，或重启软件。
- 只有翻译没有送来时，不会改读浏览器；英文继续显示。
- 重新连接后，可能多显示一句旧话，或少显示最先的一两句新话。
- 依赖 Sunflower 的网页，对方改版后可能需要更新。
- 局域网网址是普通 HTTP，没有加密，请只在可信的网络中使用。
- 软件使用 .NET 8，微软已在 2026 年 11 月停止支持。

## 从源代码构建

安装 .NET 8 SDK，在本文件夹中运行：

```powershell
dotnet build SubtitleDisplay.sln -c Release
dotnet test SubtitleDisplay.sln -c Release
```

## 许可

自己编写的代码采用 [MIT 许可](LICENSE)。第三方组件不在其内，保留各自的许可，见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

以前的版本见[更新记录](CHANGELOG.md)。反馈问题时，请不要附上房间号、字幕网址或访问码。
