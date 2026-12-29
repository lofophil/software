# OmniDeck

[中文](README.zh-CN.md) · [Manual](docs/manual.md) · [Changelog](CHANGELOG.md)

Use OmniDeck on Windows to view official platform pages side by side. Group columns into workspaces and keep favorites on your PC. Search public WeChat articles through Sogou, or connect an AI service to compare loaded results, chart events and explain sentences in Chinese.

![Platforms in columns, signed out](screenshots/main.png)

*The interface starts in Chinese and can be switched to English in Settings.*

## Features

- **Platform columns** include X, Facebook, Instagram, Truth Social, TikTok, YouTube, WeChat, WeChat Articles, Qzone, Weibo, Xiaohongshu, Douyin, Bilibili, Zhihu, Threads, Reddit and LinkedIn. Add a custom `https` address or use WeChat Files for file transfer only.
- **Dock WeChat for Windows**: keep the official WeChat, already signed in on your computer, on the right side of the window. Copy text in WeChat to translate, summarize or save it, add it to the trend charts, or open a link. Docking the real WeChat is not yet confirmed on a real PC.
- **Columns**: reorder, resize, maximize, zoom and mute each one.
- **Several accounts**: use two accounts of the same platform side by side. Their sign-ins are kept apart and can be cleared one at a time.
- **Three layouts**: Columns, Main and Grid. Pages do not reload when you switch. In Main and Grid you can also drag the line between upper and lower pages.
- **Workspaces**: each keeps its own columns, sizes, zoom and accounts, and comes back after a normal close or a crash. Different workspaces can be open in separate windows.
- **Favorites**: save a page, a link or selected text with tags and a note. Search in Chinese or English, export to CSV, and restore deleted items from the recycle bin.
- **Search across workspaces** using your own keywords or let AI turn a question into search terms. Choose **Only search** with keywords to skip AI. Choose **Search and summarize** for per-platform summaries and a comparison.
- **[WeChat Articles](docs/manual.md#3-search-wechat-articles)** is selected by default. It searches public articles through Sogou without signing in to WeChat. If prompted, complete verification, paste the keywords, search, select **微信** and wait for the list before clicking **Continue** once. Other sources can finish while you wait. Chats and Moments are excluded.
- **Trends and network** (optional AI): made after each summary. One chart shows when platforms mention events. The network diagram uses color for time, dot size for influence, and line width and arrows for connections, in three layouts.
- **Translate and explain** (optional AI): right-click a sentence to get a Chinese translation with its structure, grammar and vocabulary.
- **Flexible panels**: make the Favorites, Assistant and Trends panels wider, or open them in their own windows. Each chart can have its own window too.
- **Saves resources**: workspaces you cannot see are paused. If one page crashes, the others keep running.
- **Chinese and English, light and dark.**

For optional AI features, choose ChatGPT (OpenAI), Claude (Anthropic), DeepSeek, Gemini (Google), Kimi, Qwen (Alibaba), GLM (Zhipu) or a custom service compatible with the OpenAI format. [Set up your own API key](docs/manual.md#1-set-up-an-ai-service). Your provider bills your API account.

![Network diagram in its own window: events from left to right in the order of time, colored from purple to yellow, with larger dots for more influence](screenshots/network-window.png)

| Network in the panel | Over time |
|---|---|
| ![Trends panel with a small network, a time scale and a legend](screenshots/network-en.png) | ![Bars for each day colored by platform, with a timeline of events below](screenshots/trends-en.png) |

| Ask platforms | Translate and explain |
|---|---|
| ![Assistant panel with a box for a question or keywords and the columns of all workspaces](screenshots/ask-en.png) | ![Chinese translation, sentence structure, grammar and vocabulary of an English sentence](screenshots/translate.png) |

*The events, connections and explanation in these pictures are sample answers in Chinese from a stand-in service used for testing, not from a real AI company.*

| Main layout with a lower dividing line | Favorites |
|---|---|
| ![Main layout with test pages; the upper pages are taller than the lower ones](screenshots/layout.png) | ![Favorites panel with test pages](screenshots/favorites-en.png) |

*Some pictures are from earlier versions and do not show the WeChat button at the top: Translate and explain and Favorites are from 2.0.0; Network in the panel, Over time, Ask platforms and Main layout are from 2.1.1.*

## Requirements

- 64-bit Windows 10 or 11
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/consumer/), included in Windows 11 and already on most Windows 10 computers
- .NET is included; you do not need to install it
- Memory: about 520–530 MB on average with five simple test pages open for 2 hours, measured with an earlier version. Real platform pages may use more
- Platform pages require internet access. For AI summaries, charts and translation, use your own API key unless your custom service requires none.
- To dock WeChat: the official WeChat for Windows, installed and signed in by you

## Download

For personal use. This copy includes the following files. The [2.2.0 release link](https://github.com/lofophil/software/releases/tag/omnideck-v2.2.0) requires a published release.

- `OmniDeck-2.2.0-setup.exe`: installer
- `OmniDeck-2.2.0-win-x64-portable.zip`: portable version, keeps its data next to the program
- `SHA256SUMS.txt`: checksums

The installer is not digitally signed, so Windows may show an "Unknown publisher" warning. [Check the download](docs/manual.md#check-the-download) before you run it.

After an upgrade, 2.1.0 and older versions can no longer open your data. [Copy your data folder first](docs/manual.md#upgrade-from-an-older-version) if you may want to go back.

## Not yet confirmed on a real PC

Testing used test pages and signed-out public pages on 64-bit Windows Server 2022. The AI features were tested with a stand-in service only. These points are still open:

- Windows 10 and 11
- [Docking WeChat for Windows](docs/manual.md#use-wechat), switching windows, resizing, recovery, typing, file transfer, dock buttons, automatic copying and 125% or 150% display scaling
- Live Sogou searches, verification, blank or empty results, continuing after verification and opening articles. A direct result list was read once with summaries provided by a local test service.
- Signing in, staying signed in, using separate accounts and playing videos on real platforms
- Every real AI company: connection, quality of answers and keywords, speed and cost
- The accuracy of the events, dates and connections in the charts
- How much the assistant can read from each platform once you are signed in
- Installing, installing over an older version and uninstalling
- Three screens at once, and use over remote desktop
- Zooming with `Ctrl` and the mouse wheel, the tray icon with its menu, and the line that marks the new position while you drag a column

## Known issues

- Google may refuse "Sign in with Google" in embedded pages. Use the platform's own password, or open the page in your browser.
- WeChat does not allow its web version for every account. Dock WeChat for Windows instead.
- The web version of WeChat, WeChat Files, Qzone and custom addresses can be summarized but not searched.
- Some error pages of platforms, such as "access denied" on TikTok, may be summarized as if they were content.
- Adding WeChat Articles shows a sign-in hint, although no sign-in is needed.
- Unchecking WeChat Articles with a screen reader or a similar tool is not saved. Use the mouse instead.
- Clicking **Continue** to summarize WeChat articles incurs API charges. Clicking again while the list is loading may trigger another paid request.
- With many dots in a narrow Trends panel, the text in the network diagram is very small. Make the panel wider, zoom in, or use a separate window.
- The charts are not kept when you close OmniDeck or summarize a new question.

## Privacy

OmniDeck does not collect the passwords of sites. It does not scroll, click or post for you, block ads, or change platform pages.

Windows encrypts your API key and stores it on this PC. If you change PCs or Windows users, enter the key again.

Check the selected columns, including background workspaces, before requesting a summary. The provider receives your question and the loaded text from those columns. Translation sends the selected passage. Generating keywords and charts can add requests. With **Only search** and your own keywords, the search sites receive the keywords and AI is skipped.

Docking keeps the official WeChat window separate. OmniDeck does not read chats or operate WeChat. Each content button reads the clipboard once. Check the text and recipient before confirming an AI request. **Add to trends** also resends existing sources from **Trends**.

**By default, OmniDeck automatically copies keywords and replaces the clipboard contents when WeChat is docked or when Sogou requires a manual search.** To keep your clipboard intact, turn off **Copy the keywords after a search** in **Settings** before searching. With WeChat docked, click **To WeChat**, then paste the keywords and press Enter yourself.

Microsoft SmartScreen is on, so some addresses are sent to Microsoft to be checked. The WebView2 component also sends required diagnostic data to Microsoft.

## Build from source

You need the .NET SDK 10.0.405. From the source folder:

```powershell
dotnet build OmniDeck.sln -c Release
dotnet test OmniDeck.sln -c Release --no-build --filter "TestCategory!=Input"
dotnet publish src/OmniDeck.App/OmniDeck.App.csproj -c Release -r win-x64 --self-contained true -p:PortableMarker=true -o out/x64
```

The test command leaves out the tests that need a real mouse and keyboard; `tests/README.md` explains how to run those. The installer script is `installer/OmniDeck.iss`, built with Inno Setup.

## License

OmniDeck's own code is under the MIT License. Third-party components keep their own licenses; see `THIRD-PARTY-NOTICES.txt` and the `licenses` folder that come with the program.

OmniDeck is not affiliated with Tencent, Sogou, the other platforms it shows or the AI companies it can connect to. Their names and logos belong to their owners.
