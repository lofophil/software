# OmniPilot

[中文](README.zh-CN.md) · [Website](https://ozatlas.github.io/tools/omnipilot/) · [Manual](docs/manual.md) · [Changes](CHANGELOG.md)

A desktop assistant for Windows. Type or say what you want done. OmniPilot looks at the window, uses the mouse and keyboard, and checks the result. The interface is in Chinese and English.

![OmniPilot main window, with permission, source and limits on the right](screenshots/main-en.png)

*Screenshots come from testing with simulated accounts.*

## Download

[OmniPilot 1.1.1 release page](https://github.com/lofophil/software/releases/tag/omnipilot-v1.1.1)

- `OmniPilot-1.1.1-setup.exe`: installer, for the current user, no administrator rights needed
- `OmniPilot-1.1.1-portable.zip`: portable version, extract and run
- `SHA256SUMS.txt`: checksums

**The installer has no digital signature, so Windows may show "Unknown publisher".** Check the file against `SHA256SUMS.txt` before running it.

## Features

- **Operates your PC**: opens apps and files, clicks, types, drags, scrolls and arranges windows. It checks every step and stops when there is no progress.
- **Fixed commands without a model**: "open Notepad", "D drive", "volume 30%" or "scroll down" run directly and use none of your limits.
- **Uses windows that are already open** and opens another one only when you ask for it.
- **Stops when you say so**: press `Esc` twice, move the mouse or click **Stop**.
- **Asks first**: sending, deleting, installing, changing settings and shutting down always need your confirmation, in a small strip at the corner of the screen. Payments, passwords and verification codes are left to you.
- **Screen access**: asked once on first use, and you can switch it off in Settings. When off, no screenshots are taken and windows are not read.
- **Shows you where to click**: marks the place on screen without touching the mouse.
- **Search, translate, solve**: answers with sources, Chinese–English translation, and problems or plans you can save as Markdown or Word.
- **To-do list and reminders**: turns a sentence into tasks.
- **Finds Codex and Claude Code by itself**, including Codex from the Microsoft Store. One of them, or an API key, is enough. The floating button tells you when it switches to the API.
- **Voice**: hold to talk or hold a conversation, and interrupt at any time. You can have it respond only to its name. Without Codex, Windows recognizes speech on your PC, so basic actions still work.
- **Game help** (not yet confirmed in real games): guidance, and key presses for single-player keyboard games. It does not press keys in online games with anti-cheat.
- **MCP plugins**: off after installation until you turn them on.

Confirming an action. The test window and its button have Chinese names; "删除" means "delete":

![Small strip with a red border: Click the "删除" button? Confirm, Cancel, 60 s left, Details](screenshots/confirm-en.png)

Screen access, permission levels and the list of blocked apps:

![Permission settings](screenshots/permission-en.png)

Showing where to click, here with the Chinese interface ("Step 1 of 2: click this button"):

![Calculator with a red box around the 7 key and an arrow](screenshots/guide.png)

## Requirements

- Windows 10 version 2004 (build 19041) or later, or Windows 11, 64-bit (x64)
- One of: Codex signed in on this PC, Claude Code signed in on this PC, or an API key for OpenAI, Claude, Qwen or DeepSeek
- For voice: a microphone and Microsoft Edge WebView2

Without any of these sources, only fixed commands work, such as opening apps and changing the volume.

The API is charged by use. By default it stops at $1 per task and $5 per day (estimated). Before using a subscription, check that your plan's terms allow use from another app.

## Known issues

- "No worries, thanks" and "no problem, thanks" count as yes when OmniPilot asks for confirmation. To refuse, say "no" or "cancel".
- A few casual remarks in Chinese, such as "输入卡住了" ("typing is stuck"), may be typed into a document. You can undo it. Switching on **Respond only to its name** makes it less likely.
- After you ask to open something, a window that another program minimized may occasionally stay minimized.
- When recipients are written as "Smith, John <address>" and separated by commas, the number shown for confirmation may be too high.
- In apps that respond slowly, long text may keep appearing for a few seconds after you stop.

## Not yet confirmed on a real PC

Tests used simulated models, APIs and sound. Voice through Codex was tried on one laptop only, with version 1.1.0. Not yet confirmed: installing 1.1.1, upgrading, uninstalling and starting at sign-in; calling it by name, confirming and refusing with a real voice; the Windows 11 versions of Notepad, Calculator and File Explorer; screens with different scaling and remote desktop; use from a standard user account (1.1.1 was tested with administrator rights); the Microsoft Store version of Codex in such an account or after a real update; finding Codex and Claude Code installed in other ways; operating apps with the real Codex; conversations with the real Claude Code; the real APIs; real shutdown, restart and screen lock; the layout of exported Word files; real games and real plugins. Details are in the [manual](docs/manual.md#not-yet-confirmed-on-a-real-pc).

## Privacy

- Window contents or screenshots are sent to the model source you chose, only when a task needs them. Audio is sent to the voice service you chose after speech is heard; when speech is recognized on your PC, audio stays there.
- With **Respond only to its name** on, nothing you say is sent until you say the name.
- Screenshots and audio are not saved. History stays on your PC and can be deleted.
- API keys are kept in Windows Credential Manager.
- There is no tracking or reporting.

## Build from source

Needs the .NET SDK 10.0.4xx on Windows, and Python and Inno Setup for the packages.

```
dotnet build OmniPilot.sln -c Release
dotnet test tests/OmniPilot.Core.Tests -c Release --no-build --filter "Kind!=Desktop"
dotnet publish src/OmniPilot.App/OmniPilot.App.csproj -c Release -r win-x64 --self-contained true -o <publish folder>
python installer/make_portable.py <publish folder> <output folder>/OmniPilot-1.1.1-portable.zip
iscc installer/OmniPilot.iss /DSource=<publish folder> /O<output folder>
```

Tests use simulated services and need no API key. Tests marked `Kind=Desktop` move the real mouse and keyboard; run them one project at a time.

## License

OmniPilot's own code is released under the [MIT License](LICENSE). Third-party components keep their own licenses; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

OmniPilot is independent software. It is not affiliated with OpenAI, Anthropic, Alibaba Cloud, DeepSeek or Microsoft.
