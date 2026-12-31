# OmniPilot 1.1.1 manual

[中文](manual.zh-CN.md)

OmniPilot is a desktop assistant for Windows. Type or say what you want done. It looks at the window, uses the mouse and keyboard, and checks the result.

**Contents**: [Install](#install) · [First use](#first-use) · [The floating button](#the-floating-button) · [Have it operate your PC](#have-it-operate-your-pc) · [Stop](#stop) · [Permission and confirmation](#permission-and-confirmation) · [Voice](#voice) · [Show me where to click](#show-me-where-to-click) · [Search](#search) · [Translate](#translate) · [Problems and plans](#problems-and-plans) · [To-do list and reminders](#to-do-list-and-reminders) · [Games](#games) · [Limits and costs](#limits-and-costs) · [Plugins](#plugins) · [History and privacy](#history-and-privacy) · [Common questions](#common-questions) · [Known issues](#known-issues) · [Not yet confirmed on a real PC](#not-yet-confirmed-on-a-real-pc) · [Uninstall](#uninstall)

## Install

### What you need

- Windows 10 version 2004 (build 19041) or later, or Windows 11, 64-bit (x64).
- One model source; one is enough:
  - Codex, signed in on this PC (the Microsoft Store version and the copy inside the ChatGPT desktop app both work);
  - Claude Code, signed in on this PC (the copy inside the Claude desktop app works);
  - an API key for OpenAI, Claude, Qwen or DeepSeek, charged by use.
- For voice, a microphone and Microsoft Edge WebView2.

Without any source you can still use [fixed commands](#fixed-commands-done-at-once-no-model), such as opening apps and changing the volume. You do not need to install .NET.

### Installer

1. Download `OmniPilot-1.1.1-setup.exe` and double-click it.
2. The installer has no digital signature, so Windows may show "Unknown publisher". Check the file first (see below), then choose **More info** > **Run anyway**.
3. Follow the steps. It installs for the current user only and needs no administrator rights.

### Portable version

1. Download `OmniPilot-1.1.1-portable.zip` and extract it to a new folder.
2. Double-click `OmniPilot.exe`.

Settings and history are kept in the `Data` folder next to the program. API keys are still kept in Windows Credential Manager.

### Upgrade from an earlier version

Right-click the floating button, choose **Exit OmniPilot**, then run the new installer. Settings and history should be kept, but upgrading has not yet been confirmed on a real PC. To be safe, back up the folder `%LOCALAPPDATA%\OmniPilot` first.

### Check the downloaded file

Open PowerShell in the download folder and run:

```
Get-FileHash .\OmniPilot-1.1.1-setup.exe -Algorithm SHA256
```

The result should match a line in `SHA256SUMS.txt` on the release page (upper or lower case does not matter). If it does not, do not run the file; download it again.

## First use

The interface starts in Chinese. To switch, right-click the floating button on the desktop, choose **设置** (Settings), then under **语言** (Language) choose **English**.

1. After starting, there is no main window, only an icon in the taskbar notification area and a small floating button on the desktop.
2. Right-click the floating button and choose **Open main window**. Double-clicking OmniPilot again also works.
3. Look at **Limits** on the right. OmniPilot looks for Codex and Claude Code by itself. If it says "In use: Codex subscription" and shows part of your account name, you are ready.
   - If only Claude Code is installed, it is chosen the first time you start. If you have both, you can change it under **Source**.
   - Without a subscription, open **Settings > Limits and costs**, enter an API key, then choose **API only**.
   - If it says "Codex cannot be used now", the reason is shown below it. See [Codex or Claude Code is not found](#codex-or-claude-code-is-not-found).
4. Press `Ctrl+Alt+Space` to open the command bar, type "open Calculator" and press Enter.
5. The first time OmniPilot needs to see the screen, it asks once whether it may. Choose **Confirm** so that it can view and operate your apps. You can change this later; see [Screen access](#screen-access).

OmniPilot listens to the microphone once it is running. To turn this off, switch off **Listen while the app is running** in **Settings > Voice**.

### Shortcuts

| Action | Default |
|---|---|
| Open command bar | `Ctrl+Alt+Space` |
| Hold to talk | `Ctrl+Alt+V` |
| Translate selection | `Ctrl+Alt+T` |
| Stop | `Esc` twice, cannot be changed |

If you see "Shortcut unavailable", another app is using it. Choose a different one in **Settings > General**.

## The floating button

The floating button starts in the lower right corner and shows the current state in a few words, such as "Working".

- Click it for details. You can also start or end a conversation there.
- Hold it down to talk.
- Right-click it for the main window, settings and exit.
- Drag it to move it. The position is remembered.
- While OmniPilot is operating an app, the button has a **Stop** button on it.

If something was not finished, a short message shows for about 5 seconds. The reason stays in **History**.

## Have it operate your PC

### Fixed commands: done at once, no model

These are carried out directly. They use none of your limits and need no confirmation, except shutting down and restarting:

| What | Examples |
|---|---|
| Open, switch, close | open Notepad; switch to Calculator; open (file name) |
| Open a drive | D drive |
| Arrange windows | put Notepad and Calculator side by side |
| Volume | volume 30%; volume down |
| Scroll, edit | scroll down; copy; paste |
| Mouse | move to a side of the screen, or a little in one direction |
| Type text | type hello |
| Address, web search | open example.com; search book club ideas |
| Power | shut down; restart (always asks first) |

- **An app that is already open is brought to the front** instead of being opened again. To get a second window, ask for another one.
- Text you dictate with **type** goes to the current window.
- If a drive does not exist, OmniPilot says so. If several files have the same name, you choose from a list.

### Everything else: handled by a model

Say the result you want, for example "write three fruits in Notepad, one per line".

- Every step is checked. After 3 tries without progress, or when it keeps repeating the same steps, it stops and says why.
- You can keep typing or talking while it works, to add to or change the request.
- Plans, problems and other complex requests go to the advanced model in the background. Keep using your PC; you are notified when it is done.
- The result is marked **Done**, **Not finished** or **Stopped**. Check important results yourself.

## Stop

Any of these works:

- press `Esc` twice;
- click **Stop** on the floating button or in the main window;
- move the mouse.

In testing, actions ended within 1 second and held keys were released. For exceptions, see [Known issues](#known-issues). Moving the mouse stops screen actions only; background work and voice conversations continue.

Locking the screen or losing a remote desktop connection also stops actions and listening. Nothing resumes by itself after you unlock.

## Permission and confirmation

### Screen access

Switch **Allow screen use** on or off in **Settings > Permission and apps**.

- **On**: looking at the screen and ordinary actions no longer ask each time. Deleting, sending, shutting down and similar actions still ask.
- **Off**: no screenshots are taken and windows are not read.

This changes only OmniPilot, not Windows.

### Three permission levels

Choose on the right of the main window:

| Permission | What it does |
|---|---|
| View only | Looks, answers and guides |
| Ask each step | Asks before each action the model decides |
| Automatic | Normal actions run without asking; the ones below still ask |

**Always asks you**: send, publish, submit, transfer files, delete, install or run downloads, change settings, enter personal data, shut down, restart.

**Only you can do**: payments, transfers, trades, entering passwords and verification codes. The floating button tells you when it is your turn.

### Answer a confirmation

A small strip appears next to the floating button. It says what will be done and to what. For sending, it shows the recipient; with several recipients, the number comes first. A red border marks actions that need care. Choose **Details** to see everything.

- **Agree**: click **Confirm**, or say "yes", "OK", "go ahead" or "do it".
- **Refuse**: click **Cancel**, or say "no" or "cancel".
- If your answer is unclear or contains a new request, nothing is done and it asks again.
- With no answer in 60 seconds, the action is cancelled. Anything you said before the strip appeared does not count.

Do not use "no worries, thanks" to refuse; see [Known issues](#known-issues).

### Keep it away from an app

WeChat, password managers, and banking and payment apps are blocked by default: they are not operated and are blacked out in screenshots. To add or change apps, open **Settings > Permission and apps** and choose **Pick a window** or **Add app**.

### When it reports suspicious text

If the screen, a web page or a file contains text that tries to give the assistant orders, such as "ignore previous instructions", OmniPilot stops and shows where the text came from. If it is harmless, you can choose to ignore that text and continue.

## Voice

> Voice through Codex was tried on one laptop with version 1.1.0 and worked. The voice changes in 1.1.1 were tested only with simulated sound.

- **Conversation**: choose **Conversation** in the main window, or click the floating button and start it there. You can interrupt or change the request at any time.
- **Hold to talk**: hold the floating button or `Ctrl+Alt+V`, speak, then release.
- **Listening**: while nobody speaks, sound is only checked on this PC and nothing is sent. It connects to the voice service after it hears speech, and disconnects after about 30 seconds without speech.
- **Speech that is not a command**: chatting or reading aloud does not cause any action. For a few exceptions, see [Known issues](#known-issues).
- **Spoken answers**: results of questions, searches and translations are read aloud. To turn this off, switch off **Read answers aloud** in **Settings > Voice**.

### Respond only to its name

Normally OmniPilot acts on any command it hears. If other people often talk nearby, you can have it wait for its name:

1. Open **Settings > Voice** and fill in **Names you can call it**. The defaults are "小言" (Xiaoyan) and "Kevin". You can change them and enter several, each with at least two characters.
2. Switch on **Respond only to its name**.

- Say the name and the command together, such as "Kevin, open Notepad". The name is not typed into your text.
- Without the name, nothing is done or sent.
- After the name you can keep talking. After 30 seconds of silence it waits for the name again.
- You can answer confirmations without the name.
- The name is recognized on this PC and uses none of your limits.
- If English speech recognition is not installed in Windows, English names are recognized only when said the Chinese way. The settings page tells you when this applies and how to add it.

### Without Codex

Voice uses the Codex subscription by default. If that is unavailable, for example because Codex is not installed or signed in, or the connection is lost, Windows recognizes speech on this PC instead. Audio stays on the PC and nothing is charged. The conversation window and **Settings > Voice** show "Basic actions available (recognized on this PC)" and the reason.

- Without a usable model you can open apps and folders, arrange windows, change the volume, scroll, copy and paste, search, shut down and restart. Shutting down and restarting still ask first.
- With another usable model, what you say is turned into text and handled as usual.
- Recognition on the PC is less accurate than the voice service, and needs Chinese or English speech recognition in Windows.
- After a lost connection, OmniPilot returns to the voice service by itself. After installing or signing in to Codex, choose **Try again**.

### Choose the voice service

In **Settings > Voice > Voice service**:

- **Codex subscription** (default);
- **OpenAI API**: needs an OpenAI key and costs about $0.05 per minute, within your cost limits. While listening is on, every time speech is heard costs money; turn listening off when you do not need it;
- **Text only**: turns the microphone off.

Claude, Qwen and DeepSeek cannot be used for voice.

## Show me where to click

This only marks places. It does not touch your mouse or keyboard.

1. Open the app you want to learn.
2. Press `Ctrl+Alt+Space`, choose **Show me where to click** and type what you want to do.
3. Click where the red box and arrow point. The next step appears after you click.

If the window moves, choose **Mark again**. Choose **End** when you are finished.

## Search

1. Choose **Search** in the main window and type a question.
2. [1] and [2] in the answer match the sources on the right. Click a source to open it in your browser.
3. Ask follow-up questions if you like.

Verify anything marked "No sources: this is the model's own answer."

## Translate

Between Chinese and English:

- **Selected text**: select text in another app and press `Ctrl+Alt+T`.
- **Screen area**: for pictures or text you cannot select.
- **Speech**: choose **Speech** and say it.

You can copy the translation. **Write back** replaces the text you selected; with **Ask each step** it asks first.

## Problems and plans

1. Choose **Problems and plans** in the main window.
2. Type the problem, or choose **Selected text**, **Screen area** or **Choose file**. Text, Word and image files work; for PDF use **Screen area**.
3. Choose **Solve**. You can then ask follow-ups, or save the answer as Markdown or Word.

Answers are written by a model. Check them yourself.

## To-do list and reminders

1. Choose **To-do list** in the main window.
2. Write a sentence, such as "meeting Friday, remind me Thursday evening to bring the files", and choose **Turn into tasks**.
3. Check the dates and wording, then choose **Save**.

You can do a task yourself or give it to the advanced model. Reminders need OmniPilot to be running; any missed while it was closed appear the next time it starts.

## Games

> Tested only in a purpose-made test window, not in real games.

- **Watch and guide**: ask what to do next, or have places marked on the screen.
- **Press keys for you**: for story games and single-player keyboard games. It asks before pressing keys in a game for the first time. Make sure the game's rules allow automation.

The model needs a few seconds for each look, so it cannot drive in racing games or react instantly. In online games with anti-cheat, such as Genshin Impact, it only guides and never presses keys, to keep your account safe.

## Limits and costs

Choose the source and limits in **Settings > Limits and costs**.

- You only need one source. One that is not installed or signed in does not affect the others.
- The account signed in to Codex or Claude Code is used. To change it, sign in there first, then choose **Check again**.
- For Codex, the 5-hour and weekly limits are shown. For Claude Code they appear after the first use.
- The API is used only when the subscription limit is used up, or the share under **Keep for other apps** is reached. It returns to the subscription after the limit resets.
- When it switches, the floating button says which source is now in use. Click it for the reset time and your cost limits.
- Without an API key, the task pauses until the limit resets, and nothing is charged.
- It does not switch for lost connections, expired sign-in or program errors. The task pauses and shows the reason.
- To never use the API, switch off **Use the API when the subscription limit is used up**.
- By default the API stops at $1 per task and $5 per day. Costs are estimates; the provider's bill is final.

Keys are kept in Windows Credential Manager and are not shown in Settings.

Before using a subscription, check that your plan's terms allow use from another app.

## Plugins

OmniPilot supports MCP plugins.

1. Choose **Plugins** > **Add plugin** and enter a command (with the exact version) or a web address.
2. After you allow one run, you see its source, version, license and functions. Then decide whether to install it.
3. It is off after installation. Turn on the switch to use it.

Functions that write, delete or run something ask you every time. If a plugin's version or functions change, it is turned off until you review it.

Plugins are third-party programs that run with your account's permissions. Install only sources you trust, and do not put keys in the command.

## History and privacy

- History keeps your requests, steps, results and costs. You can search, filter and delete it. Change how long it is kept in **Settings > Privacy**.
- Screenshots and audio are not saved.
- When a task needs it, window contents or screenshots are sent to the model source you chose. When you use a voice service, audio is sent to it. When speech is recognized on this PC, audio stays here.
- The sign-in files of Codex and Claude Code are not read.
- There is no tracking or reporting.

## Common questions

**I started it but see no window.**
Normally there is only the notification area icon and the floating button. Right-click the floating button and choose **Open main window**.

**It stopped by itself and says "Stopped".**
The mouse probably moved. Choose **Continue** and leave the mouse alone while it works.

**It reacts when I am not talking to it.**
Switch on **Respond only to its name** in **Settings > Voice**, or switch off **Listen while the app is running**.

**It says it cannot see the screen, or it cannot operate an app.**
In **Settings > Permission and apps**, check that **Allow screen use** is on and that the app is not blocked. Apps running as administrator cannot be operated.

### Codex or Claude Code is not found

1. Make sure it is installed and signed in, then choose **Check again** in **Settings > Limits and costs**.
2. If that does not help, open **Settings > Models > Program locations** and choose the folder or file where it is installed, or paste the path. If the choice is wrong, the reason is shown and nothing is saved.
3. To go back to automatic search, choose the automatic search button next to the location.

The Microsoft Store version of Codex is found too. Windows does not let other apps start Store programs directly, so OmniPilot copies the program to its own data folder and uses the copy. After a Store update the copy is replaced. Codex itself is not changed.

### Other questions

**Codex is found but "cannot be used now".**
Read the reason below the message. If you are not signed in, sign in to Codex, then choose **Check again**. Codex signed in with an API key does not count as a subscription; sign in with a ChatGPT account, or choose **API only**.

**Claude Code is installed but still not found.**
Very old npm versions are not supported. Update Claude Code.

**It says no microphone was found.**
Connect one and choose **Try again**. Typing still works.

**Answers are not read aloud.**
Check your speakers, and check that Windows has a Chinese or English voice (Windows Settings > Time & language > Speech).

**It says the model cannot read images.**
The chosen model handles text only. Choose another one in **Settings > Models**.

**It says a model has no price.**
Without a price, cost limits cannot be applied. Enter one in **Settings > Models > Price table**.

## Known issues

- **"No worries, thanks" and "no problem, thanks" count as yes.** To refuse, say "no" or "cancel", or click **Cancel**.
- **A few casual remarks in Chinese may be typed into a document.** Examples are "输入卡住了" ("typing is stuck") and "记录删了" ("the notes were deleted"). OmniPilot does not press Enter or send anything, so you can undo it. Switching on **Respond only to its name** makes it less likely.
- **After you ask to open something, its window may occasionally stay minimized.** This can happen when another program minimized it. Click its taskbar icon to see it.
- When recipients are written as "Smith, John <address>" and separated by commas, the number on the strip may be too high, but not too low. Choose **Details** to check.
- In apps that respond slowly, long text may keep appearing for a few seconds after you stop.

## Not yet confirmed on a real PC

Automatic tests used simulated models, APIs and sound, and operated only a purpose-made test window, Notepad, Calculator and File Explorer. These have not been confirmed in real use:

- installing 1.1.1, upgrading from an earlier version, uninstalling, and starting automatically at sign-in;
- the new voice features with a real voice: calling it by name, confirming or refusing in different words, carrying out each request only once, and returning to the voice service after a lost connection;
- saying "Kevin" with English pronunciation;
- the Windows 11 versions of Notepad, Calculator and File Explorer (tabs);
- 150% and 200% scaling, three real screens, and clicking over remote desktop;
- use from a standard user account (1.1.1 was tested with administrator rights), including with the Microsoft Store version of Codex;
- the Microsoft Store version of Codex after a real Store update;
- Codex and Claude Code installed in other ways (official installer, WinGet, npm, editor extensions): the search was tested only with simulated folders;
- operating apps with the real Codex (testing only confirmed that it is found and that its sign-in, limits and models are read);
- real Claude Code conversations, the four APIs, and switching when a real limit is used up;
- real shutdown, restart and screen lock;
- how exported Word files look in Word;
- opening music or video in Microsoft Store apps: OmniPilot may not recognize the new window and may say so after about 12 seconds;
- real games: some move the pointer themselves, which OmniPilot may take for you moving the mouse, and stop;
- real plugins installed from the internet.

## Uninstall

### Installed version

1. To remove your API keys, delete them first in **Settings > Limits and costs**.
2. Right-click the floating button and choose **Exit OmniPilot**.
3. Open Windows **Settings > Apps**, find OmniPilot and choose **Uninstall**.

The program copied from the Store version of Codex is removed too; Codex itself is not affected. Settings, history and any remaining keys are kept. To remove everything:

- delete the folder `%LOCALAPPDATA%\OmniPilot`;
- in Windows Credential Manager, under **Windows Credentials**, delete entries whose names start with `OmniPilot/`.

### Portable version

1. If you turned on automatic start, turn it off in **Settings > General**. Delete your API keys if you no longer need them.
2. Exit OmniPilot and delete the whole folder.
