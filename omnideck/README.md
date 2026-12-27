# OmniDeck

[中文](README.zh-CN.md) · [Manual](docs/manual.md) · [Changelog](CHANGELOG.md)

A Windows desktop app that shows the official web pages of your social platforms side by side, saves your layouts as workspaces, and keeps your favorites on your own computer. With your own AI service, it can also summarize what your platforms say about a question, turn the news and events into a trend chart and a network diagram, and explain sentences in Chinese.

![Platforms in columns, signed out](screenshots/main.png)

*The interface starts in Chinese and can be switched to English in Settings.*

## Features

- **16 platforms**: X, Facebook, Instagram, Truth Social, TikTok, YouTube, WeChat, Qzone, Weibo, Xiaohongshu, Douyin, Bilibili, Zhihu, Threads, Reddit and LinkedIn, plus any `https` address.
- **Columns**: reorder, resize, maximize, zoom and mute each one.
- **Several accounts**: use two accounts of the same platform side by side. Their sign-ins are kept apart and can be cleared one at a time.
- **Three layouts**: Columns, Main and Grid. Pages do not reload when you switch. In Main and Grid you can also drag the line between upper and lower pages.
- **Workspaces**: each keeps its own columns, sizes, zoom and accounts, and comes back after a normal close or a crash. Different workspaces can be open in separate windows.
- **Favorites**: save a page, a link or selected text with tags and a note. Search in Chinese or English, export to CSV, and restore deleted items from the recycle bin.
- **Ask platforms** (optional AI): ask with a sentence, which the AI turns into keywords, or type your own keywords. OmniDeck searches the platforms you check in all workspaces and gives you an overall answer plus a summary for each platform.
- **Trends and network** (optional AI): made after each summary. One chart shows when platforms mention events. The network diagram uses color for time, dot size for influence, and line width and arrows for connections, in three layouts.
- **Translate and explain** (optional AI): right-click a sentence to get a Chinese translation with its structure, grammar and vocabulary.
- **Flexible panels**: make the Favorites, Assistant and Trends panels wider, or open them in their own windows. Each chart can have its own window too.
- **Saves resources**: workspaces you cannot see are paused. If one page crashes, the others keep running.
- **Chinese and English, light and dark.**

The AI features work with your own API key for ChatGPT, Claude, DeepSeek, Gemini, Kimi, Qwen, Zhipu GLM or a custom service that follows the OpenAI format. Your API account pays for their use.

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

*The pictures of Translate and explain and Favorites were taken with 2.0.0, before the Trends button and the button for a separate window were added.*

## Requirements

- 64-bit Windows 10 or 11
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/consumer/), included in Windows 11 and already on most Windows 10 computers
- .NET is included; you do not need to install it
- Memory: about 520–530 MB on average with five simple test pages open for 2 hours, measured with an earlier version. Real platform pages may use more

## Download

Get the files from the [2.1.1 release](https://github.com/lofophil/software/releases/tag/omnideck-v2.1.1):

- `OmniDeck-2.1.1-setup.exe`: installer
- `OmniDeck-2.1.1-win-x64-portable.zip`: portable version, keeps its data next to the program
- `SHA256SUMS.txt`: checksums

The installer is not digitally signed, so Windows may show an "Unknown publisher" warning. [Check the download](docs/manual.md#check-the-download) before you run it.

After an upgrade, 2.1.0 and older versions can no longer open your data. [Copy your data folder first](docs/manual.md#upgrade-from-an-older-version) if you may want to go back.

## Not yet confirmed on a real PC

Testing used test pages and signed-out public pages on 64-bit Windows Server 2022. The AI features were tested with a stand-in service only. These points are still open:

- Windows 10 and 11
- Signing in to the real platforms and playing their videos
- Every real AI company: connection, quality of answers and keywords, speed and cost
- The accuracy of the events, dates and connections in the charts
- How much the assistant can read from each platform once you are signed in
- Installing, installing over an older version and uninstalling
- Three screens at once, and use over remote desktop
- Zooming with `Ctrl` and the mouse wheel, the tray icon with its menu, and the line that marks the new position while you drag a column

## Known issues

- Google may refuse "Sign in with Google" in embedded pages. Use the platform's own password, or open the page in your browser.
- WeChat, Qzone and custom addresses can be summarized but not searched.
- A platform's own error page, such as the one TikTok sometimes shows, may be summarized as if it were content.
- With many dots in the network diagram, the text is very small when everything is shown, most of all in Clusters. Zoom in, or use a separate window.
- In Through time, the date range above a narrow column may be cut off.
- When the Trends panel is very narrow, it does not show which columns could not be read, and a date in the legend is cut off. Make the panel wider.
- After the AI has made keywords, changing the question also removes keywords you changed yourself.
- The charts are not kept when you close OmniDeck or summarize a new question.

## Privacy

OmniDeck does not collect the passwords of sites. It does not scroll, click or post for you, block ads, or change platform pages.

No AI service is set up at first. Once you set one up, text is sent to the company you chose only when you ask: your question, the text of the columns you checked, or the sentence you picked. Asking with a sentence takes one more request to make the keywords, and each summary is followed by one more to make the charts. Searching with your own keywords sends nothing to the AI company. API keys are encrypted by Windows on your computer. Some platforms may restrict reading their pages with software, so check their terms.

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

OmniDeck is not affiliated with the platforms it shows or the AI companies it can connect to. Their names and logos belong to their owners.
