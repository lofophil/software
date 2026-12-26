# Subtitle Display

[中文说明](README.zh-CN.md)

**Show Sunflower's English transcript and translation on your desktop or in OBS.** This free Windows tool provides a transparent caption page for the built-in OBS Browser source. Reuse one source across camera, computer and slide scenes.

**Current version: 1.3.1.** In 1.3.0, direct reading could leave both languages blank. If you cleared **Read Sunflower's live captions directly** because of this, select it again after upgrading and check live speech.

This independent tool is unaffiliated with Sunflower AI, OBS and Zoom. Sunflower provides the session, speech recognition and translation.

![OBS output settings](screenshots/obs-output-en.png)

## Features and test coverage

- Choose English, the translation or both. Set the order, font, edges and background. By default, each language shows up to two lines, hidden after two seconds without updates.
- Turn desktop and OBS output on or off separately. Adjust OBS text size, width and position independently.
- The **Sunflower** tab shows when each language last received text. If both feeds stop, the app can read a visible session page. Keep that tab visible while **Backup source** is shown.
- Local network access is off by default and requires the full address with its access code. The app does not save caption text to files.

Version 1.3.1 was tested with simulated captions and Edge on one 64-bit Windows Server 2022 computer. Two 120-minute runs, made on the previous build, which differs only in its version number, showed no missing, repeated or out-of-order lines outside planned interruptions. The page reconnected after simulated outages. Areas outside the caption boxes were transparent at 1920×1080 and 1280×720.

**Untested on real equipment.** In a real session both languages connected, but no text arrived during the check. Live speech, minimising or switching tabs, OBS scene changes, virtual camera output, Zoom, two-computer delay, firewall changes, Windows 10 and 11, 32-bit operation, installation, upgrading and removal still need confirmation.

## Requirements

- Windows 10 (1809 or later) or Windows 11
- Internet access to app.sunflowerai.io and a running Sunflower session
- Microsoft WebView2 runtime; the installer adds it if it is missing
- OBS, if you want subtitles in your broadcast

## Download and installation

Download one file from the [1.3.1 release](https://github.com/lofophil/software/releases/tag/subtitle-display-v1.3.1):

| Windows | File |
|---|---|
| 64-bit (recommended) | `SubtitleDisplay-Setup-1.3.1.exe` |
| 32-bit | `SubtitleDisplay-Setup-1.3.1-x86.exe` |
| 64-bit, no installation | `SubtitleDisplay-Portable-1.3.1-x64.zip` |

Earlier downloads are in the [changelog](CHANGELOG.md).

The installers are not digitally signed, so Windows may show **Unknown publisher**. Use PowerShell `Get-FileHash` to compare the full SHA-256 with the matching entry in `SHA256SUMS.txt` from the same release. Do not run the file if they differ. Extract the entire portable zip before running `SubtitleDisplay.exe`.

## First use

1. On **Sunflower**, select **Read Sunflower's live captions directly**. Enter the room code, press Enter and choose Simplified Chinese. Check that both “last text” timers reset as someone speaks.
2. Turn on **OBS output**. Prefer **This computer** on the OBS machine with no firewall change. For the alternative, select **Local network** on the other computer, choose its adapter and review the private network permission. Copy the complete address.
3. Add a **Browser** source in OBS, paste the address, match the canvas size and move it to the top. Click **Send test subtitle** before going live. Turn off desktop captions on captured screens.
4. Use **Add Existing** in each remaining scene. Switch scenes and check the program output on a second device in Zoom.

The [user manual](docs/manual.md) covers both setups, common problems and a checklist before going live.

![Sunflower connection settings](screenshots/sunflower-en.png)

![Content and style settings](screenshots/style-en.png)

The screenshots use simulated captions and a placeholder room code. Your port number may differ.

## Known limitations

- A network stall of up to about 9 seconds may go unnoticed; the sentences from those seconds are then shown quickly.
- If only Sunflower's caption channel stalls while its website still answers, the status stays green and old sentences are shown quickly when it recovers. Watch “last text … s ago”, not only the green status. If it keeps counting up while someone speaks, untick direct reading and tick it again, or restart the program.
- If only the translation stops arriving, the program does not switch to the browser; English continues.
- After a reconnection, one old sentence may appear, or the first one or two new sentences may be missing.
- The program depends on Sunflower's web pages and may need an update if they change.
- The local network address is plain HTTP and is not encrypted. Use it only on a network you trust.
- The program uses .NET 8, which Microsoft stopped supporting in November 2026.

## Build from source

Install the .NET 8 SDK, then run in this folder:

```powershell
dotnet build SubtitleDisplay.sln -c Release
dotnet test SubtitleDisplay.sln -c Release
```

## Licence

Our own code is released under the [MIT License](LICENSE). It does not cover third-party components, which keep their own licences; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

See the [changelog](CHANGELOG.md) for earlier versions. When you report a problem, please leave out room codes, subtitle addresses and access codes.
