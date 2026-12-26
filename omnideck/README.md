# OmniDeck

[中文](README.zh-CN.md) · [Manual](docs/manual.md) · [Changelog](CHANGELOG.md)

A Windows desktop app that shows the official web pages of X, Facebook, Instagram, Truth Social and TikTok side by side, saves your layouts as workspaces, and keeps your favorites on your own computer.

![Five platforms in columns](screenshots/main.png)

*The interface starts in Chinese and can be switched to English in Settings.*

## Features

- **Columns**: the five platforms, or any `https` address. Reorder, resize, maximize, zoom and mute each one.
- **Several accounts**: use two accounts of the same platform side by side. Their sign-ins are kept apart and can be cleared one at a time.
- **Three layouts**: Columns, Main and Grid. Pages do not reload when you switch.
- **Workspaces**: each keeps its own columns, widths, zoom and accounts, and comes back after a normal close or a crash. Different workspaces can be open in separate windows.
- **Favorites**: save a page, a link or selected text with tags and a note. Search in Chinese or English, export to CSV, and restore deleted items from the recycle bin.
- **Saves resources**: workspaces you cannot see are paused. If one page crashes, the others keep running.
- **Chinese and English, light and dark.**

| Main layout | Favorites, dark theme |
|---|---|
| ![Main layout with test pages](screenshots/layout-en.png) | ![Favorites panel with test pages](screenshots/favorites-en.png) |

## Requirements

- 64-bit Windows 10 or 11
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/consumer/), included in Windows 11 and already on most Windows 10 computers
- .NET is included; you do not need to install it
- Memory: about 470 MB with five simple test pages open for 2 hours. Real platform pages may use more

## Download

Get the files from the [1.0.0 release](https://github.com/lofophil/software/releases/tag/omnideck-v1.0.0):

- `OmniDeck-1.0.0-setup.exe`: installer
- `OmniDeck-1.0.0-win-x64-portable.zip`: portable version, keeps its data next to the program
- `SHA256SUMS.txt`: checksums

The installer is not digitally signed, so Windows may show an "Unknown publisher" warning. [Check the download](docs/manual.md#check-the-download) before you run it.

## Not yet confirmed on a real PC

Testing used test pages and signed-out public pages on 64-bit Windows Server 2022. These points are still open:

- Windows 10 and 11
- Signing in to the five real platforms and playing their videos
- Installing, installing over an older copy and uninstalling
- Three screens at once, and use over remote desktop
- Zooming with `Ctrl` and the mouse wheel, the tray icon with its menu, and the line that marks the new position while you drag a column

## Known issues

- Google is likely to refuse "Sign in with Google" in embedded pages. Use the platform's own password, or open the page in your browser.
- The Favorites button failed to respond once in testing, for an unknown reason. It did not happen again in the next 56 tries. If a button does not respond, click it again.

## Privacy

OmniDeck does not collect passwords or upload your data. It does not scrape platforms, click or post for you, block ads, or change platform pages.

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

OmniDeck is not affiliated with X, Facebook, Instagram, Truth Social or TikTok. Their names and logos belong to their owners.
