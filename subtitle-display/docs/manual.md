# Subtitle Display 1.3.0 user manual

Subtitle Display reads the English transcript and translation of a Sunflower session and shows them as desktop subtitles. It can also add them to OBS as a transparent source. Sunflower does the speech recognition and translation; this program only displays the text.

This is an independent tool. It is not affiliated with, or an official product of, Sunflower AI, OBS or Zoom.

**Before you rely on it:** version 1.3.0 has only been tested with simulated captions on 64-bit Windows Server 2022. The following have not yet been confirmed on real equipment: live Sunflower sessions, OBS, Zoom, two computers on a local network, Windows 10 and 11, the 32-bit version, and installing, upgrading and uninstalling. Go through section 7 in full before a real broadcast.

## 1 Choose a setup

| | Setup 1: this computer (preferred) | Setup 2: local network (backup) |
|---|---|---|
| Where the program runs | On the OBS computer | On another computer (computer A below) |
| OBS computer (computer B) | Install the program | Nothing to install |
| Firewall | No change | Opens one port on computer A |
| Steps | Section 3 | Section 4 |

## 2 Install

**You need:** Windows 10 (1809 or later), Windows 11, or Windows Server 2019 or later; access to app.sunflowerai.io; and a running Sunflower session. You arrange your own Sunflower account; its cost has nothing to do with this program.

| File | For |
|---|---|
| `SubtitleDisplay-Setup-1.3.0.exe` | 64-bit Windows, recommended |
| `SubtitleDisplay-Setup-1.3.0-x86.exe` | 32-bit Windows |
| `SubtitleDisplay-Portable-1.3.0-x64.zip` | 64-bit Windows, no installation |

Install only one version on a computer. To check which you need: Settings → System → About → System type.

### With the installer

1. Check the file. Run this in PowerShell and compare the result with `SHA256SUMS.txt` on the download page (upper or lower case does not matter):

   ```powershell
   Get-FileHash .\SubtitleDisplay-Setup-1.3.0.exe
   ```

2. Double-click the installer. It is not digitally signed, so Windows may show “Unknown publisher” or “Windows protected your PC”. If the checksum matches, choose **More info** → **Run anyway**. If it does not match, do not run the file; download it again.
3. Choose a language and follow the steps. Administrator permission is required.
4. If the Microsoft WebView2 runtime is missing, the installer downloads and installs it.

Upgrading from 1.2.0: run the new installer. Your settings are kept, and OBS output starts turned off. Afterwards, check that **Start automatically in the notification area**, at the bottom left of the settings window, is still set the way you want.

### With the portable version

1. Extract the zip to a permanent folder, such as `D:\Apps\SubtitleDisplay`. Do not run it from inside the zip, and do not move the folder later if you use the local network.
2. Double-click `SubtitleDisplay.exe`.
3. If it shows **Missing part**, install the WebView2 runtime from [Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/) and open the program again.

## 3 First use · Setup 1: program and OBS on the same computer

### Connect to Sunflower

1. Open Subtitle Display and go to the **Sunflower** tab.
2. Make sure **Read Sunflower's live captions directly** is ticked.
3. Type the room code and press Enter. It is the letters and numbers after `/speaker/` in the Sunflower session address. With a Chinese input method turned on, you may need to press Enter twice.
4. Choose the translation language, for example Chinese (Simplified).
5. Wait for the green dot and **Connected**. You do not need to keep the session page open on this computer.

A room code you type yourself stays in use, even if the browser opens a different session.

### Turn on OBS output

1. Go to the **OBS output** tab and tick **OBS output**.
2. Choose **This computer** and click **Copy**. The address looks like `http://127.0.0.1:28150/overlay`.
3. If you do not need desktop subtitles, click **Turn off desktop subtitles**.

### Add it to OBS

1. In OBS, select a scene. Under **Sources**, click **+** → **Browser**, create a new source and name it “Bilingual subtitles”.
2. Paste the address. Set the width and height to match your OBS canvas, such as 1920 and 1080, or 1280 and 720. The OBS default of 800×600 is not suitable.
3. Leave **Shutdown source when not visible** and **Refresh browser when scene becomes active** **unticked**. Leave the custom CSS as it is.
4. Click **OK** and drag the source to the top of the source list.
5. Subtitle Display should now show **OBS connected**. Click **Send test subtitle**: “Test / 测试” appears in OBS for about 10 seconds. Viewers see it too, so use it before going live.
6. Add the same source to your other scenes, as described in section 5.

When you close the settings window, the program stays in the notification area and the subtitles keep working. To quit, right-click its icon and choose **Exit**.

Another computer can run the program with the same room code at the same time. The two do not affect each other.

## 4 First use · Setup 2: OBS on another computer

Both computers must be on the same local network. The subtitle address is not encrypted, and anyone who has it can read the subtitles, so use it only on a network you trust. Do not post the address in public or show it on stream.

### On computer A

1. Install Subtitle Display and follow “Connect to Sunflower” in section 3.
2. In Windows, set the current network to Private: Settings → Network & internet → properties of the current network → Private network.
3. On the **OBS output** tab, tick **OBS output** and choose **Local network**.
4. Select the adapter that connects to computer B and click **Use selected adapter**. If there are several, pick the one whose address starts like computer B's, for example both with `192.168.1.`.
5. Read the explanation. The program opens one TCP port, for the local subnet on private networks only. Click **Continue**. Windows then asks for permission; the program it names is Windows' own netsh. If you click **Cancel**, local network access stays off.
6. When you see “TCP … open”, click **Copy**. The address looks like `http://computer-A-address:port/s/access-code/overlay`. The access code is hidden on screen, but **Copy** always copies the full address.

### On computer B

1. There is nothing to install. Move the full address to computer B, for example on a USB stick or in a private message.
2. Follow “Add it to OBS” in section 3, using this address.
3. On computer A, check that it shows **OBS connected** and computer B's address. Then click **Send test subtitle**.

### Things to watch for

- **Computer A's address changes:** the program shows **New URL**, and you must update the address in OBS. The program cannot change OBS for you. Reserving a fixed address for computer A on your router avoids this.
- **The address may have leaked:** click **Change access code…**. The old address stops working at once. Then put the new one in OBS.
- **You no longer need the local network:** choose **This computer**. Click **Delete firewall rule…** if you want to remove the rule as well.
- **OBS also shows computer A's screen:** turn off desktop subtitles, or move them to a screen that is not captured. Otherwise viewers see two sets.
- **Fonts:** choose a font installed on both computers. If computer B does not have it, Microsoft YaHei is used and lines may break differently.

## 5 Use one subtitle source in several OBS scenes

The program does not add subtitles to every scene for you. Add the source once to each scene:

1. Switch to another scene, such as Camera, Computer A or PowerPoint.
2. Under **Sources**, click **+** → **Browser**, choose **Add Existing**, select “Bilingual subtitles” and click **OK**. Do not create a new one.
3. Drag it to the top of the source list.
4. Repeat for the other scenes, then switch through them all to check.

There is then only one subtitle source. If the address changes, you update it once and every scene follows.

## 6 Adjust the subtitles

| To change | Go to | Affects |
|---|---|---|
| OBS font size, width, horizontal position, distance from bottom | Bottom of **OBS output** | OBS only |
| Desktop font size, screen, position, width | **Desktop** | Desktop only |
| Languages, order, maximum lines, hold time, font, colours, background, edges | **Content & style** | Both |

- By default, each language shows at most two lines, hidden 2 seconds after speech stops.
- OBS subtitles scale with the picture, so 1920×1080 and 1280×720 do not need separate settings.
- Changing the desktop size, width or style shows sample text on the desktop for 3 seconds. If OBS is capturing that screen, viewers see it, so make changes before going live.
- The more transparent the background, the harder the text is to read. If the program warns about low contrast, raise the background opacity.

## 7 Checklist before going live

- [ ] Subtitle Display was opened first, then OBS
- [ ] The room code is for today's session
- [ ] **Sunflower** shows **Connected**
- [ ] **OBS output** shows a connection and, for setup 2, does not show **New URL**
- [ ] The test subtitle appears in OBS
- [ ] Someone says a few sentences, and both English and the translation appear
- [ ] Every scene (camera, computer A, PowerPoint) shows exactly one set of subtitles
- [ ] The subtitle source is at the top of every scene
- [ ] The computers are plugged in and will not go to sleep
- [ ] The OBS virtual camera output type is **Program**
- [ ] The subtitles are readable on another device that has joined the Zoom meeting
- [ ] The backup address from section 9 is ready

During the broadcast, watch that the subtitles keep updating. Do not rely on the green status alone; section 10 explains why.

## 8 Common problems

### No subtitles in OBS

1. Click **Send test subtitle**. If it appears, OBS is fine; look at the **Sunflower** tab.
2. If it does not, check that the address in OBS matches the one in the program, and that the source is visible and on top.
3. In OBS, double-click the subtitle source and click **Refresh cache of current page**. You may need to do this once if OBS was opened before Subtitle Display.

### What the status means

| Shown | What to do |
|---|---|
| No room code | Type the room code and press Enter |
| No translation | English continues while the program reconnects. If it does not recover, click **Retry** |
| Can't connect | Check the room code and the network, then click **Retry** |
| Backup source | The program is reading the session page in Chrome or Edge. Do not minimise the browser or switch tabs |
| Missing part | Install the WebView2 runtime; see section 2 |
| Waiting for OBS | Check the address in OBS, then click **Refresh cache of current page** |
| Reconnecting (OBS output) | OBS was connected and is not now. Check OBS and the network; the page reconnects by itself |
| New URL | Copy the address again and replace it in OBS |
| LAN unavailable | See the next question |
| Port in use | Click **Change port…** → **Find a free port**, then update the address in OBS. The address box says “Turn on OBS output to see the URL” in this state; ignore it |

### Local network unavailable

- **This is a public network:** click **Open network settings** and, if you trust the network, set it to Private.
- **The firewall is not open, or a rule blocks the program:** click **Set up again…** and follow the steps. A managed computer or other security software may not allow the change; ask your administrator.
- **The adapter is disconnected:** check the cable or Wi-Fi, then click **Refresh adapters**.
- If it still does not work, click **Use this computer** and follow setup 1 in section 3.

### Viewers see two sets of subtitles

OBS is capturing the screen with the desktop subtitles. Click **Turn off desktop subtitles**, or move them to another screen.

### Subtitles in OBS are too small or in the wrong place

First check that the source's width and height match the canvas. Then adjust the size and position on the **OBS output** tab. Do not stretch the source in OBS, because that blurs the text.

### After switching back to This computer, it still tells me to use the new URL on the other computer

That message is wrong. With **This computer** selected, copy the address shown into OBS on the same computer.

### Does it save what is said?

No. Subtitle text is kept in memory only and is not written to a file.

## 9 Backup: Sunflower's own caption address

If this program fails, you can use Sunflower's caption page directly:

1. In Sunflower, click Share → Caption View, choose a language and click Copy URL.
2. In OBS, create a new **Browser** source and paste the address.
3. Hide the “Bilingual subtitles” source.

These steps come from [Sunflower's tutorial](https://sunflowerai.io/blogs/overlay-sunflower-ai-captions-on-powerpoint-with-obs); we have not tried them. The style and number of lines will differ.

## 10 Known limitations

- **A stalled network may give no warning.** If the connection to Sunflower stays open but no text arrives, the status stays green and **Connected**. When it recovers, the sentences from that period are shown quickly. If the subtitles stop for a long time, untick **OBS output** to hide them from viewers, check the network, and tick it again once the latest text on the **Sunflower** tab is updating normally.
- **After a reconnection there may be one extra sentence, or one or two missing.** If only one sentence was spoken while disconnected, it may still appear. The first one or two new sentences afterwards may not. It then returns to normal.
- **Raising the maximum number of lines** can briefly bring back a desktop line that had scrolled away. Set this before going live.
- The program depends on Sunflower's web pages and may need an update if they change.
- It knows whether OBS has opened the subtitle page, not whether viewers can see it. Check on another device.
- macOS and Linux are not supported, and there is no 32-bit portable version.
- It uses .NET 8, which Microsoft stopped supporting in November 2026. Turn on local network access only on a network you trust.

## 11 Uninstall

1. If you used the local network, click **Delete firewall rule…** on the **OBS output** tab first.
2. Right-click the notification area icon and choose **Exit**.
3. **Installed version:** Settings → Apps, find “字幕显示器 (Subtitle Display)” and uninstall it.
   **Portable version:** untick **Start automatically in the notification area** before you exit, then delete the folder.
4. Delete the subtitle source in OBS.
5. To remove your settings too, delete these folders if they are still there: `%AppData%\SubtitleDisplay` and `%LocalAppData%\SubtitleDisplay`.

Other programs may use the WebView2 runtime, so leave it installed.

## 12 Licence and feedback

Our own code is under the MIT License. Third-party components keep their own licences; see `THIRD_PARTY_NOTICES.md`.

- Source code: <https://github.com/lofophil/software/tree/main/subtitle-display>
- Report a problem: <https://github.com/lofophil/software/issues>. Please leave out room codes, subtitle addresses and access codes.
