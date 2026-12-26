# Subtitle Display user manual

Subtitle Display reads the English transcript and translation of a Sunflower session and shows them as desktop subtitles. It can also add them to OBS as a transparent source. Sunflower handles speech recognition and translation. Subtitle Display shows the text.

This is an independent tool. It is not affiliated with, or an official product of, Sunflower AI, OBS or Zoom.

**This manual covers version 1.3.1.** In 1.3.0, selecting **Read Sunflower's live captions directly** can leave both languages blank, so please upgrade. If you cleared the option because of this, select it again after upgrading and check both languages as described in section 3.

**Test coverage** Version 1.3.1 was tested on one 64-bit Windows Server 2022 computer with simulated captions and Edge in place of OBS. In a real session, both languages connected but no text arrived during the check. Real speech, minimising the browser or switching tabs during a live session, OBS, two computers, firewall changes, the virtual camera and Zoom are untested and have yet to be confirmed on real equipment. Rehearse using section 7.

## 1 Choose a setup

| | Setup 1: this computer (preferred) | Setup 2: local network (backup) |
|---|---|---|
| Where the program runs | On the OBS computer | On another computer (computer A below) |
| OBS computer (computer B) | Install the program | Nothing to install |
| Firewall | No change | Opens one port on computer A |
| Steps | Section 3 | Section 4 |

## 2 Install

Target systems are Windows 10 (1809 or later) and Windows 11. The computer running Subtitle Display needs access to app.sunflowerai.io and an active Sunflower session. Direct reading requires Microsoft WebView2. The broadcast computer also needs OBS.

**Installation, upgrades, removal, Windows 10 and 11 and running the 32-bit app are untested on real equipment.** Check **Settings → System → About → System type**, then choose one file from the [download page](https://ozatlas.github.io/tools/subtitle-display/). Install only one version per computer.

| System and use | Choose |
|---|---|
| 64-bit Windows (recommended) | `SubtitleDisplay-Setup-1.3.1.exe` |
| 32-bit Windows | `SubtitleDisplay-Setup-1.3.1-x86.exe` |
| 64-bit Windows without installation | `SubtitleDisplay-Portable-1.3.1-x64.zip` |

### Verify the file and install

1. Download the file and `SHA256SUMS.txt` from the same release into one folder. Open PowerShell there and find the downloaded file in the output of this command.

   ```powershell
   Get-FileHash -Path .\SubtitleDisplay-*.exe, .\SubtitleDisplay-*.zip -Algorithm SHA256 | Format-List Path, Hash
   ```

2. Compare the full SHA-256 value with the entry for that exact filename. Stop if the source is uncertain or the values differ. For the zip, continue with “With the portable version” below.
3. Double-click the installer. **It is not digitally signed. Windows may show “Unknown publisher” or “Windows protected your PC”.** Only if the values match, choose **More info → Run anyway** and allow administrator permission. Choose a language and follow the prompts. If WebView2 is missing, the installer needs internet access to obtain it.

### Upgrading

1. Exit from the notification area, then run the new installer for the same architecture. In a settings test, the 64-bit app retained the previous choices. When upgrading from 1.2.0, turn on **OBS output** manually.
2. **If you cleared “Read Sunflower's live captions directly” to work around missing subtitles, select it again.** Check the translation language, desktop subtitles and startup preference.
3. Check for fresh text in both languages while someone speaks, then test OBS. A green dot alone does not confirm that text is arriving.

### With the portable version

1. Extract the entire zip to a permanent folder. Run the extracted copy and keep it in that location if using the local network.
2. Double-click `SubtitleDisplay.exe`.
3. If it shows **Missing part**, install the WebView2 runtime from [Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/) and open the program again.

## 3 First use · Setup 1: program and OBS on the same computer

### Connect to Sunflower

1. Open Subtitle Display and go to the **Sunflower** tab.
2. Make sure **Read Sunflower's live captions directly** is ticked.
3. Type the room code and press Enter. It is the letters and numbers after `/speaker/` in the Sunflower session address. With a Chinese input method turned on, you may need to press Enter twice.
4. Choose the translation language, for example Chinese (Simplified).
5. Wait for the green dot and **Connected**.
6. Ask someone to say a few sentences. The English and translation rows below should both show “last text 0 s ago”, or a few seconds, and captions should appear on the desktop if enabled.

Direct reading uses WebView2. Try a few sentences with the external browser closed first. Test minimising and switching tabs as described in section 7. When **Backup source** appears, keep the session page visible.

A room code you type yourself stays in use, even if the browser opens a different session. To follow the browser instead, click **Use the browser's room code**, then click somewhere outside the room code box; it does not follow while the cursor is in the box.

### Turn on OBS output

1. Go to the **OBS output** tab and tick **OBS output**.
2. Choose **This computer** and click **Copy**. Use the address shown on this computer. The port can vary.
3. If you do not need desktop subtitles, click **Turn off desktop subtitles**.

### Add it to OBS

1. In OBS, select a scene. Under **Sources**, click **+** → **Browser**, create a new source and name it “Bilingual subtitles”.
2. Paste the address. Set the width and height to match your OBS canvas, such as 1920 and 1080, or 1280 and 720. The OBS default of 800×600 is not suitable.
3. Leave **Shutdown source when not visible** and **Refresh browser when scene becomes active** **unticked**. Leave the custom CSS as it is.
4. Click **OK** and drag the source to the top of the source list.
5. Subtitle Display should now show **OBS connected**. Click **Send test subtitle** and check the text in the OBS program output. Viewers see it too, so use it before going live.
6. Add the same source to your other scenes, as described in section 5.

When you close the settings window, the program stays in the notification area and the subtitles keep working. To quit, right-click its icon and choose **Exit**.

Rehearse first if you also want A to read the same session. Simultaneous reading on two computers is untested.

## 4 First use · Setup 2: OBS on another computer

Both computers must be on the same local network. The subtitle address is not encrypted, and anyone who has it can read the subtitles, so use it only on a network you trust. Do not post the address in public or show it on stream.

### On computer A

1. Install Subtitle Display and follow “Connect to Sunflower” in section 3.
2. Local network access is off by default. Use it only on a trusted private network. If in doubt, use the same computer instead.
3. On the **OBS output** tab, tick **OBS output** and choose **Local network**.
4. Choose the adapter connected to the same network as B and click **Use selected adapter**. Check which Ethernet or Wi-Fi connection you use.
5. Review the request. Choose **Continue** and approve the Windows prompt only if the rule covers one required TCP port on the local subnet of a private network. If unsure, choose **Cancel** and use setup 1.
6. Once the port is open, click **Copy**. The code is masked on screen but included in the copied address.

### On computer B

1. Computer B runs OBS and does not need Subtitle Display. Transfer the full address privately to B.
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

**Rehearsal on real equipment (untested).** Try the same computer first, then the local network. Check each row separately for each setup. Replace “Untested” with “Pass” or “Fail” only after checking. Send test captions, restart programs and interrupt the network only during rehearsal.

| Checks in order | Same computer | Local network |
|---|---|---|
| 1. Start Subtitle Display first. Check the session, Simplified Chinese and direct reading. Ask someone to speak several sentences. Both languages should change and both “last text” timers should reset | Untested | Untested |
| 2. Open the same session in Chrome or Edge. Keep speaking. Minimise the browser and check the next sentence. Restore it, switch tabs and check another sentence. Both languages should keep updating each time without switching to **Backup source** | Untested | Untested |
| 3. Start OBS and connect as in section 3 or 4. Click **Check connection**, then **Send test subtitle**. Wait for the test to clear and check live speech | Untested | Untested |
| 4. While someone speaks, switch through Camera, Computer A and PowerPoint. Check that the source is on top, the picture shows through outside the text boxes and each scene has just one set of bilingual subtitles | Untested | Untested |
| 5. In OBS set the virtual camera output to **Program** and start the virtual camera. In Zoom select **OBS Virtual Camera** and start video. Join on another muted device. Check all three scenes for complete, legible subtitles | Untested | Untested |
| 6. Restart OBS and Subtitle Display separately, then try a brief network interruption. After each test, look for new text without refreshing. Watch for repeated or missing sentences. Update the source first if its address changed | Untested | Untested |

**Extra network checks (untested).** Turn off local network access on A and check that B cannot read captions. Turn it back on. Check that an incorrect access code gives no captions, then repeat with the complete address from **Copy**. Check that only the selected TCP port is open to the local subnet on private networks. Also check both computers reading the same session independently. The target for a local network round trip is 0.5 seconds or less. Mark it untested unless measured.

**Before each broadcast**

- [ ] Check power and sleep settings. Start Subtitle Display before OBS.
- [ ] Repeat rows 1 to 5 for today's setup. If **Backup source** is active, keep the session tab visible.
- [ ] Turn off desktop subtitles on any captured screen. Keep settings, session details and subtitle addresses out of view.
- [ ] Wait for test captions to disappear. Prepare the emergency source in section 9 and hide it.

During speech, watch both “last text” timers. If they keep counting up, follow “The dot is green, but no new subtitles appear” in section 8.

## 8 Common problems

### Someone is speaking, but there are no subtitles at all

1. On the **Sunflower** tab, make sure **Read Sunflower's live captions directly** is ticked and the room code is for today's session.
2. Look at the English and translation rows. If they show “last text … s ago”, text is arriving; check that desktop subtitles or **OBS output** is turned on.
3. If they show “no text yet” or “No text received”, click **Retry**. If **Retry** is greyed out, right-click the notification area icon, choose **Exit**, and open the program again.
4. If neither language updates, open the same session in Chrome or Edge on this computer. Keep the tab visible. **Backup source** means the app has switched to reading it automatically. Keep that tab selected and the browser visible.
5. If that does not help either, untick direct reading and keep the browser page from step 4 visible, or use the backup address in section 9.

### The dot is green, but no new subtitles appear

1. Make sure someone is speaking, then look at both “last text” timers. If they keep counting up, no new text is arriving. **Retry** is greyed out in this state.
2. Untick **Read Sunflower's live captions directly**, then tick it again.
3. If there is still no new text, right-click the notification area icon, choose **Exit**, and open the program again.

### English is updating but Simplified Chinese is missing

Check **Bilingual** in **Content & style**, the translation language and whether the session page has Chinese text. A missing translation alone does not trigger automatic fallback. Click **Retry**. If the page has translations but the app still has none, temporarily clear direct reading and keep that page visible. Select direct reading again after recovery and check fresh speech.

### No subtitles in OBS

1. Click **Check connection**, then **Send test subtitle**. If the test appears, the page can display text. Check both feeds on the **Sunflower** tab next.
2. If it does not, check that the address in OBS matches the one in the program, and that the source is visible and on top.
3. In OBS, double-click the subtitle source and click **Refresh cache of current page**. You may need to do this once if OBS was opened before Subtitle Display.

### What the status means

| Shown | What to do |
|---|---|
| No room code | Type the room code and press Enter |
| Connecting | Wait about a minute. If direct reading is unticked, open this room's session page in Chrome or Edge, or tick direct reading |
| Loading slowly | The Sunflower page is slow to open. Check the network, then click **Retry** |
| Assumed joined | Text is arriving; carry on as normal |
| No text received | Connected, but text seen in the browser did not arrive. The program reopens the page from time to time. Click **Retry**, or keep the session page visible in Chrome or Edge |
| Backup source | The program is reading the session page in Chrome or Edge. Do not minimise the browser or switch tabs. It switches back once direct reading works again |
| No English, No translation | The other language continues while the program reconnects. If it does not recover, click **Retry** |
| Reconnecting (Sunflower) | The connection to Sunflower was lost and the program is reconnecting. Check the network |
| Not confirmed | Check the room code |
| Can't connect | Check the room code and the network, then click **Retry**. If direct reading is unticked, it usually means the session page is not open in a browser |
| Missing part | Install the WebView2 runtime; see section 2 |
| Waiting for OBS | Check the address in OBS, then click **Refresh cache of current page** |
| Reconnecting (OBS output) | OBS was connected and is not now. Check OBS and the network. Wait for the page to reconnect and check the address if new text is still missing |
| Not OBS | Only an ordinary browser has the subtitle address open. Add the address to OBS |
| Used a wrong access code | Copy the full address again. If an unfamiliar device keeps trying, turn off network access and change the code |
| Failed to start | Click **Retry**. If that does not help, exit the program and open it again. Desktop subtitles are not affected |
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

During direct reading, the app checks the Sunflower home page for connectivity when no new text arrives. This check sends no room code or captions.

## 9 Backup: Sunflower's own caption address

If this program fails, you can use Sunflower's caption page directly:

1. In Sunflower, click Share → Caption View, choose a language and click Copy URL.
2. In OBS, create a new **Browser** source and paste the address.
3. Hide the “Bilingual subtitles” source.

These steps come from [Sunflower's tutorial](https://sunflowerai.io/blogs/overlay-sunflower-ai-captions-on-powerpoint-with-obs). They are untested on real equipment. The style and number of lines will differ.

## 10 Known limitations

- **Short stalls may give no warning.** After a stall of about 9 seconds or less, earlier sentences may appear in quick succession. Check a fresh sentence after recovery.
- **If only the caption feed stalls, the dot may stay green.** If the timers keep increasing during speech, untick direct reading and tick it again, or exit from the tray and reopen the app. Old text may replay. Check the current sentence in the OBS program output.
- **On rare occasions the program may not notice that a hidden caption page has crashed.** This happened once in development testing and could not be reproduced; the cause is unknown. The signs and the remedy are the same as above.
- **If the network drops after a long silence**, the status changes more slowly. After about 10 minutes without text, it may take about 20 seconds (estimate, untested).
- **Without a browser open**, the program cannot tell “nobody is speaking” from “no text is arriving”. Check “last text”.
- **If only the translation stops arriving**, the program does not switch to the browser. It shows **No translation** after about 9 seconds, and English continues.
- **A reconnection can replay or skip text.** A single sentence spoken during the outage may reappear. The first one or two new sentences may be missed if they arrive together or the first arrives word by word very quickly. Repeat important details.
- **Raising the maximum number of lines** can briefly bring back a desktop line that had scrolled away. Set this before going live.
- Windows display scaling of 125%, 150% or 200%, and high contrast mode, have not been tested.
- The program depends on Sunflower's web pages and may need an update if they change.
- It knows whether OBS has opened the subtitle page, not whether viewers can see it. Check on another device.
- The program uses .NET 8, which Microsoft stopped supporting in November 2026.
- macOS and Linux are not supported, and there is no 32-bit portable version.
- If OBS starts first, the initial load may fail. Automatic recovery in that case is untested on real equipment. Refresh once as described in section 8.

## 11 Uninstall

Removal is untested on real equipment.

1. Remove the source from each OBS scene. If you enabled local access over the network, select **This computer** under **OBS output** and review the prompt for **Delete firewall rule…**.
2. Clear automatic startup if enabled. Right-click the tray icon and select **Exit**.
3. For an installed copy, find “字幕显示器 (Subtitle Display)” under **Settings → Apps** and select **Uninstall**. For a portable copy, remove only the folder you extracted.
4. To discard preferences, check `%AppData%\SubtitleDisplay` and `%LocalAppData%\SubtitleDisplay`. Remove only settings you recognise as belonging to this program. Keep WebView2 as other applications may use it.

## 12 Licence and feedback

Our own code is under the MIT License. Third-party components keep their own licences; see `THIRD_PARTY_NOTICES.md`.

- Source code: <https://github.com/lofophil/software/tree/main/subtitle-display>
- Report a problem: <https://github.com/lofophil/software/issues>. Please leave out room codes, subtitle addresses and access codes.
