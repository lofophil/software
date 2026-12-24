# Changelog / 更新记录

## 1.3.0 · December 2026

**English**

- New: OBS output. Add the subtitles to any OBS scene as a transparent browser source, without a plugin.
- New: run the program on the OBS computer, or on another computer over the local network. Local network access is off by default and uses an access code.
- New: separate size, width and position for OBS subtitles.
- New: connection status for Sunflower and OBS, and a test subtitle.
- New: desktop and OBS subtitles can be turned on or off separately.
- New: portable version for 64-bit Windows.
- Improved: when several lines arrive together, the newest ones appear sooner.
- Fixed: if only the translation disconnects, the program now says so and reconnects it.
- Fixed: a room code you type is no longer replaced by the one in the browser.
- Fixed: old subtitles could appear again when Sunflower removed earlier sentences.
- Known issue: if the connection to Sunflower stalls without closing, the status stays green, and old sentences are shown quickly when it recovers.
- Tested only with simulated captions on 64-bit Windows Server 2022. Not yet confirmed with OBS, Zoom or a live Sunflower session.

**中文**

- 新增：OBS 输出。字幕可以作为透明的浏览器来源加到任何 OBS 场景，不需要插件。
- 新增：软件可以装在 OBS 电脑上，也可以在另一台电脑上运行，通过局域网读取。局域网访问默认关闭，需要访问码。
- 新增：OBS 字幕的字号、宽度和位置单独设置。
- 新增：显示 Sunflower 和 OBS 的连接状态，可发送测试字幕。
- 新增：桌面字幕和 OBS 字幕可以分别开关。
- 新增：64 位便携版。
- 改进：几行字幕同时到达时，更快显示最新的内容。
- 修正：只有翻译断开时，会明确提示并重新连接。
- 修正：手动填写的房间号不再被浏览器中的房间号改掉。
- 修正：Sunflower 删去前面的句子时，旧字幕可能重复出现。
- 已知问题：与 Sunflower 的连接卡住但没有断开时，状态仍为绿色；恢复后，旧句子会快速显示一遍。
- 只在 64 位 Windows Server 2022 上用模拟字幕测试过，尚未在 OBS、Zoom 和真实的 Sunflower 会场中确认。

## 1.2.0 · 4 December 2026 / 2026 年 12 月 4 日

Download / 下载：[64-bit / 64 位](https://github.com/ozatlas/ozatlas.github.io/releases/download/subtitle-display-v1.2.0/SubtitleDisplay-Setup-1.2.0.exe) · [32-bit / 32 位](https://github.com/ozatlas/ozatlas.github.io/releases/download/subtitle-display-v1.2.0/SubtitleDisplay-Setup-1.2.0-x86.exe)

- Reads Sunflower's live caption page, so the browser can be minimised. / 读取 Sunflower 实时字幕页面，浏览器可以最小化。
- Faster updates. / 字幕更新更快。
- Runs in the notification area and can start with Windows. / 在托盘运行，可开机启动。
- Stays above full-screen slideshows. / 始终显示在全屏放映之上。

## 1.1.0 · November 2026 / 2026 年 11 月

- English interface alongside Chinese. / 增加英文界面。
- Separate 32-bit version. / 单独的 32 位版本。

## 1.0.0 · November 2026 / 2026 年 11 月

- First version: reads the open browser page. / 第一版：读取打开的浏览器页面。
