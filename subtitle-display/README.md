# Subtitle Display

[中文说明](README.zh-CN.md)

**Bilingual Sunflower captions for OBS.** Subtitle Display is a free Windows program that shows the English transcript and translation of a Sunflower session (app.sunflowerai.io) as desktop subtitles, and adds them to OBS as a transparent source. Put that source in every scene, and the subtitles stay when you switch between a camera, another computer and slides.

This is an independent tool. It is not affiliated with, endorsed by, or an official product of Sunflower AI, OBS or Zoom. You need your own Sunflower session; Sunflower does the speech recognition and translation.

![OBS output settings](screenshots/obs-output-en.png)

## Tested so far

Version 1.3.0 has been tested only on 64-bit Windows Server 2022, with simulated captions and a headless Edge browser standing in for OBS.

| Tested with simulated captions | Not yet confirmed on real equipment |
|---|---|
| Two 120-minute runs, one with planned disconnections: no missing, repeated or out-of-order sentences outside the planned disconnections | Live Sunflower sessions |
| Up to 52 ms from text arriving to appearing on the page, when one or two lines are added on the same computer | OBS, the OBS virtual camera and Zoom |
| Transparent page at 1920×1080 and 1280×720 | Two computers on a local network, and real firewall changes |
| Local network rules and access codes, using simulated network adapters and a simulated firewall | Windows 10 and 11, the 32-bit version, and installing, upgrading and uninstalling |

## Features

- A transparent subtitle page for the OBS browser source; no OBS plugin needed
- English, the translation, or both, in either order
- Desktop and OBS subtitles share the same text and style, and can be turned on or off separately
- Separate size, width and position for OBS
- Two setups: on the OBS computer, or on another computer over the local network
- Local network access is off by default. The address contains a random access code, and the program opens one port only after you agree
- Connection status, test subtitle, notification-area operation, English and Chinese interface
- Subtitle text is not saved to disk

## Requirements

- Windows 10 (1809 or later), Windows 11, or Windows Server 2019 or later
- Internet access to app.sunflowerai.io and a running Sunflower session
- Microsoft WebView2 runtime; the installer adds it if it is missing
- OBS, if you want subtitles in your broadcast

## Download

Get version 1.3.0 from the [release page](https://github.com/lofophil/software/releases/tag/subtitle-display-v1.3.0).

| File | For |
|---|---|
| `SubtitleDisplay-Setup-1.3.0.exe` (59.0 MB) | 64-bit Windows, recommended |
| `SubtitleDisplay-Setup-1.3.0-x86.exe` (53.5 MB) | 32-bit Windows |
| `SubtitleDisplay-Portable-1.3.0-x64.zip` (76.4 MB) | 64-bit Windows, no installation |

The files are not digitally signed, so Windows may show “Unknown publisher”. Compare the file with `SHA256SUMS.txt` before running it:

```powershell
Get-FileHash .\SubtitleDisplay-Setup-1.3.0.exe
```

## Quick start

1. Enter the room code on the **Sunflower** tab.
2. Turn on **OBS output** and copy the address.
3. In OBS, add a **Browser** source with that address, the same size as your canvas.
4. Click **Send test subtitle**, then add the same source to your other scenes.

The [user manual](docs/manual.md) covers both setups, common problems and a checklist before going live.

![Content and style settings](screenshots/style-en.png)

## Known limitations

- If the connection to Sunflower stalls without closing, the status stays green, and old sentences are shown quickly when it recovers.
- After a reconnection, one old sentence may appear, or the first one or two new sentences may be missing.
- The program depends on Sunflower's web pages and may need an update if they change.
- The local network address is plain HTTP and is not encrypted. Use it only on a network you trust.
- It uses .NET 8, which Microsoft stopped supporting in November 2026.

## Build from source

Install the .NET 8 SDK, then run in this folder:

```powershell
dotnet build SubtitleDisplay.sln -c Release
dotnet test SubtitleDisplay.sln -c Release
```

## Licence

Our own code is released under the [MIT License](LICENSE). It does not cover third-party components, which keep their own licences; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

See the [changelog](CHANGELOG.md) for earlier versions. When you report a problem, please leave out room codes, subtitle addresses and access codes.
