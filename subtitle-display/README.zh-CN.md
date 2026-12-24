# 字幕显示器

[English](README.md)

**把 Sunflower 双语字幕叠加到 OBS 画面。** 字幕显示器是免费的 Windows 软件，把 Sunflower 会场（app.sunflowerai.io）的英文识别和翻译显示成桌面字幕，也可以作为透明来源加到 OBS。把这个来源加到每个场景后，在摄像头、另一台电脑和幻灯片之间切换，字幕都在。

本软件是独立工具，与 Sunflower AI、OBS 和 Zoom 没有隶属或合作关系，也不是它们的官方产品。您需要有自己的 Sunflower 会场；语音识别和翻译由 Sunflower 完成。

![OBS 输出设置](screenshots/obs-output-zh.png)

## 目前的测试范围

1.3.0 只在 64 位 Windows Server 2022 上测试过，使用模拟字幕，并用无界面的 Edge 浏览器代替 OBS。

| 已用模拟字幕测试 | 尚未在真机上确认 |
|---|---|
| 两轮各 120 分钟，其中一轮包含计划内的断开；计划内断开以外没有缺少、重复或错序 | 真实的 Sunflower 会场 |
| 在同一台电脑上新增一两行时，从收到文字到页面显示最长 52 毫秒 | OBS、OBS 虚拟摄像头和 Zoom |
| 1920×1080 和 1280×720 下页面背景透明 | 两台电脑之间的局域网，以及真实的防火墙修改 |
| 局域网规则和访问码（使用模拟的网卡和防火墙） | Windows 10 / 11、32 位版，以及安装、升级和卸载 |

## 功能

- 透明字幕页面，用 OBS 自带的浏览器来源打开，不需要插件
- 只显示英文、只显示翻译，或双语；上下顺序可选
- 桌面字幕和 OBS 字幕的文字、样式相同，可以分别开关
- OBS 字幕的字号、宽度和位置单独设置
- 两种用法：装在 OBS 电脑上，或在另一台电脑上运行，通过局域网读取
- 局域网访问默认关闭；网址带随机访问码，经您同意后只开放一个端口
- 连接状态、测试字幕、托盘运行、中英文界面
- 字幕文字不写入磁盘

## 系统要求

- Windows 10（1809 及以上）、Windows 11，或 Windows Server 2019 及以上
- 能访问 app.sunflowerai.io，并有正在使用的 Sunflower 会场
- Microsoft WebView2 运行库；缺少时由安装程序安装
- 需要在直播画面中显示字幕时，另需 OBS

## 下载

在[发布页](https://github.com/lofophil/software/releases/tag/subtitle-display-v1.3.0)下载 1.3.0。

| 文件 | 适合 |
|---|---|
| `SubtitleDisplay-Setup-1.3.0.exe`（59.0 MB） | 64 位 Windows，推荐 |
| `SubtitleDisplay-Setup-1.3.0-x86.exe`（53.5 MB） | 32 位 Windows |
| `SubtitleDisplay-Portable-1.3.0-x64.zip`（76.4 MB） | 64 位 Windows，不需要安装 |

文件没有数字签名，Windows 可能显示“未知发布者”。运行前请与 `SHA256SUMS.txt` 核对：

```powershell
Get-FileHash .\SubtitleDisplay-Setup-1.3.0.exe
```

## 快速开始

1. 在“Sunflower”标签页填写房间号。
2. 打开“OBS 输出”，复制网址。
3. 在 OBS 中添加“浏览器”来源，粘贴网址，大小与画布相同。
4. 点“发送测试字幕”，然后把同一来源加到其他场景。

两种用法的分步设置、常见问题和直播前检查清单见[用户手册](docs/manual.zh-CN.md)。

![内容与样式设置](screenshots/style-zh.png)

## 已知限制

- 与 Sunflower 的连接卡住但没有断开时，状态仍为绿色；恢复后，旧句子会快速显示一遍。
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
