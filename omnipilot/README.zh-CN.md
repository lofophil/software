# OmniPilot

[English](README.md) · [网页](https://ozatlas.github.io/zh/tools/omnipilot/) · [使用手册](docs/manual.zh-CN.md) · [更新记录](CHANGELOG.md)

Windows 桌面助手。打字或说出要做的事，它查看窗口、操作鼠标和键盘，并检查结果。界面有中文和英文。

![OmniPilot 主界面，左侧是功能，中间是任务和步骤，右侧是权限、来源和额度](screenshots/main-zh.png)

*截图来自测试，账号和额度是模拟的。*

## 下载

[OmniPilot 1.1.1 发布页](https://github.com/lofophil/software/releases/tag/omnipilot-v1.1.1)

- `OmniPilot-1.1.1-setup.exe`：安装包，只为当前用户安装，不需要管理员权限
- `OmniPilot-1.1.1-portable.zip`：便携版，解压后直接运行
- `SHA256SUMS.txt`：校验值

**安装包没有数字签名，Windows 可能显示“未知发布者”。** 运行前请用 `SHA256SUMS.txt` 核对文件。

## 功能

- **操作电脑**：打开软件和文件、点击、输入、拖动、滚动、排列窗口。每一步都检查，没有进展就停下。
- **固定操作不用模型**：“打开记事本”“打开 D 盘”“音量调到 30%”“鼠标移到左边”等直接执行，不用额度。
- **先用已打开的窗口**：说“记录……”会写进刚才的记事本，说“再打开一个”才新开。
- **随时停止**：连按两次 `Esc`、移动鼠标或点“停止”。
- **先问你**：发送、删除、安装、修改设置、关机等始终要确认，在屏幕角落显示一个小提示条。付款、密码和验证码由你自己做。
- **屏幕权限**：第一次使用时询问，以后可以在设置中关闭。关闭后不截图，也不读取窗口。
- **教我点哪里**：在屏幕上标出位置，不动鼠标。
- **检索、翻译、解题**：答案带来源；中英互译；题目和方案可以保存为 Markdown 或 Word。
- **任务清单和提醒**：把一句话整理成任务。
- **自动找到 Codex 和 Claude Code**：包括微软商店版 Codex。有其中一种，或一个 API 密钥，就够了。额度用完改用 API 时，浮标会写明。
- **语音**：按住说话或连续对话，可以随时插话。可以设置为叫名字才响应。没有 Codex 时由 Windows 在本机识别，仍然可以做基本操作。
- **辅助打游戏**（真实游戏尚未确认）：看画面指导；单机键盘游戏可以代替按键。有反作弊的网络游戏不按键。
- **MCP 插件**：安装后默认停用，由你打开。

发送前的确认提示条：

![红色边框的小提示条，写着“发送 读书会？收件人 4 人：wang@example.com 等”，有确认、取消、剩余时间和详情](screenshots/confirm-zh.png)

屏幕权限、三种权限和禁止操作的软件名单：

![权限设置页](screenshots/permission-zh.png)

教我点哪里：

![计算器的 7 键被红框和箭头标出](screenshots/guide.png)

## 系统要求

- Windows 10 2004（19041）或以上，或 Windows 11，64 位（x64）
- 以下任意一种：本机已登录的 Codex、本机已登录的 Claude Code，或 OpenAI、Claude、千问、DeepSeek 的 API 密钥
- 语音需要麦克风和 Microsoft Edge WebView2

以上来源都没有时，只能做固定操作，例如打开软件、调音量。

API 按用量收费，默认每次任务最多 1 美元、每天最多 5 美元（估算），到上限就停。使用订阅前，请确认你的套餐条款允许由其他软件调用。

## 已知问题

- 少数随口的话可能被写进文档，例如“输入卡住了”“记录删了”。可以撤销；打开“只有叫名字才响应”可以减少。
- 用英文说“no worries, thanks”或“no problem, thanks”会算同意。要拒绝时请说“no”或“cancel”。
- 说“打开……”后，被其他程序最小化的窗口偶尔不会显示出来。
- 收件人写成“Smith, John <地址>”并用逗号分隔时，确认时显示的人数可能偏多。
- 在反应慢的软件中，停止后可能还会继续出现几秒文字。

## 尚未在真机上确认

测试使用模拟的模型、API 和声音。Codex 语音只在一台笔记本上用 1.1.0 试用过。尚未确认的有：1.1.1 的安装、升级、卸载和登录后自动启动；真人说话时叫名字、确认和取消；Windows 11 的新版记事本、计算器和文件资源管理器；不同缩放的屏幕和远程桌面；在普通用户账户中使用（1.1.1 测试时以管理员权限运行），包括使用微软商店版 Codex；商店真的更新 Codex 以后；自动找到用其他方式安装的 Codex 和 Claude Code；用真实的 Codex 操作软件；真实的 Claude Code 对话；真实 API；真实的关机、重启和锁屏；导出的 Word 文件的版面；真实游戏和真实插件。详见[手册](docs/manual.zh-CN.md#尚未在真机上确认)。

## 隐私

- 只有任务需要时，窗口内容或截图才会发给你选择的模型来源；听到说话后，声音会发给你选择的语音服务；由本机识别时，声音不离开电脑。
- 打开“只有叫名字才响应”后，没有叫名字的话不上传。
- 截图和声音不保存。历史保存在本机，可以删除。
- API 密钥保存在 Windows 凭据管理器中。
- 没有统计和上报。

## 从源代码编译

需要 Windows 和 .NET SDK 10.0.4xx；制作安装包还需要 Python 和 Inno Setup。

```
dotnet build OmniPilot.sln -c Release
dotnet test tests/OmniPilot.Core.Tests -c Release --no-build --filter "Kind!=Desktop"
dotnet publish src/OmniPilot.App/OmniPilot.App.csproj -c Release -r win-x64 --self-contained true -o <发布文件夹>
python installer/make_portable.py <发布文件夹> <输出文件夹>/OmniPilot-1.1.1-portable.zip
iscc installer/OmniPilot.iss /DSource=<发布文件夹> /O<输出文件夹>
```

测试使用模拟服务，不需要 API 密钥。标有 `Kind=Desktop` 的测试会移动真实的鼠标、使用键盘，要一个项目一个项目地运行。

## 许可

OmniPilot 自己的代码使用 [MIT 许可](LICENSE)。第三方组件保留各自的许可，见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

OmniPilot 是独立软件，与 OpenAI、Anthropic、阿里云、DeepSeek 和微软没有隶属关系。
