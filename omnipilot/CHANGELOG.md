# Changes / 更新记录

## 1.1.1

- "Open Notepad", "open Calculator" and similar requests no longer open two windows.
- Apps that are already open are used again. In Chinese, "记录……" ("note down …") writes into the Notepad you just used. Ask for another one to open a second window.
- Drives such as "D drive" open directly. You can also move the mouse, type and press keys by command.
- The large card at the lower right is gone. A small floating button shows the state and has a **Stop** button.
- Confirmations are now a small strip at the corner of the screen. You can answer with everyday words such as "yes", "go ahead" or "cancel". If your answer is unclear, it asks again; exceptions are in the README.
- Several recipients are shown with their number before sending. Buttons for transferring files now ask first.
- New: OmniPilot can respond only to its name. The defaults are "小言" and "Kevin".
- New: a screen access switch. You are asked once.
- The floating button says when OmniPilot switches between your subscription and the API.
- After a lost connection, voice returns to the Codex service by itself.
- Requests worded as questions, such as "could the volume go down a bit?" in Chinese, are carried out.
- Closing a folder or window is no longer reported as not finished.
- The new voice features were tested only with simulated sound, and Windows 11 tabs have not been confirmed. Known issues are in the README.

中文：

- 说“打开记事本”“打开计算器”等，不会再打开两个窗口。
- 先用已经打开的软件。说“记录……”会写进刚才的记事本，说“再打开一个”才新开。
- “打开 D 盘”等磁盘名称直接打开。也可以用命令移动鼠标、输入文字和按键。
- 右下角不再弹出大卡片，改为小浮标显示状态，上面有“停止”按钮。
- 确认改为屏幕角落的小提示条。可以用平常的说法回答，例如“可以”“好的”“不要”。意思不清楚时会再问一次，例外见 README。
- 有几个收件人时，发送前先写明人数。“传输文件”等按钮会先问你。
- 新增：可以设置为叫名字才响应，默认名字是“小言”和“Kevin”。
- 新增：屏幕权限开关，只问一次。
- 在订阅和 API 之间切换时，浮标会写明现在用哪一种。
- 断网后，语音会自动换回 Codex 语音服务。
- “音量能不能调低一点？”这样的问句会照做。
- 关闭文件夹或窗口后，不再误报没有完成。
- 新的语音功能只用模拟声音测试过，Windows 11 的标签页尚未确认。已知问题见 README。

## 1.1.0

- Finds Codex and Claude Code by itself in more places, including Codex from the Microsoft Store. Ways other than the Store and the desktop apps were tested only with simulated folders.
- You can choose the Codex folder or program yourself. If it cannot be used, the reason is shown.
- Shows part of the account name in use. After changing accounts in Codex, choose **Check again**.
- One source is enough. If only Claude Code is installed, it is chosen the first time you start.
- Voice works without Codex: Windows recognizes speech on your PC, so you can open apps, change the volume and use other basic actions. Not yet confirmed with a real microphone.
- Known issue: the first action after starting still occasionally stops although you did not move the mouse.

中文：

- 能在更多位置自动找到 Codex 和 Claude Code，包括微软商店版 Codex。商店版和桌面版以外的安装方式，只用模拟的文件夹测试过。
- 可以自己选择 Codex 的文件夹或程序。不能使用时会说明原因。
- 显示正在使用的账号（只显示一部分）。在 Codex 中换账号后，点“重新检查”。
- 有一种来源就够。只装了 Claude Code 时，第一次启动自动选用。
- 没有 Codex 也能用语音：由 Windows 在本机识别，可以打开软件、调音量和做其他基本操作。尚未用真实麦克风确认。
- 已知问题：启动后的第一次操作，仍然偶尔会在没有动鼠标时自己停下。

## 1.0.0

First version.

- Type a request and OmniPilot operates Windows apps for you, checking each step.
- Common commands, such as opening apps, volume and scrolling, run directly without a model.
- Stop at any time with `Esc` twice, the mouse or the **Stop** button.
- Three permission levels. Risky actions always ask first; payments and passwords are left to you.
- Use a Codex or Claude Code subscription, or an OpenAI, Claude, Qwen or DeepSeek API key, with cost limits.
- On-screen guidance, search with sources, Chinese–English translation, problem solving, to-do list and reminders.
- MCP plugins, history, Chinese and English interface, light and dark colors.
- Voice and game help are included but not yet confirmed with a real microphone or real games.
- Known issue: the first action after starting occasionally stops although you did not move the mouse. More are listed in the README.

第一个版本。

- 打字提出要求，OmniPilot 帮你操作 Windows 软件，每一步都检查。
- 打开软件、音量、滚动等常用操作直接执行，不用模型。
- 连按两次 `Esc`、移动鼠标或点“停止”，随时停下。
- 三种权限。有风险的操作始终先问你，付款和密码由你自己做。
- 可以使用 Codex 或 Claude Code 订阅，或 OpenAI、Claude、千问、DeepSeek 的 API 密钥，并有费用上限。
- 屏幕指导、带来源的检索、中英互译、解题、任务清单和提醒。
- MCP 插件、历史、中英文界面、浅色和深色。
- 包含语音和辅助打游戏，但还没有用真实麦克风和真实游戏确认。
- 已知问题：启动后的第一次操作，偶尔会在没有动鼠标时自己停下。其他问题见 README。
