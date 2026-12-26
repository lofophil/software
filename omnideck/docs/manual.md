# OmniDeck 1.0.0 manual

[中文](manual.zh-CN.md)

OmniDeck puts the official web pages of X, Facebook, Instagram, Truth Social and TikTok side by side in one window. It saves your layouts as workspaces and keeps your favorites on your own computer.

"Not yet confirmed on a real PC" means that the feature is built but has not been checked in everyday use.

## Install

### Requirements

- 64-bit Windows 10 or Windows 11. So far OmniDeck has only been tested on 64-bit Windows Server 2022; Windows 10 and 11 are not yet confirmed on a real PC.
- The Microsoft Edge WebView2 Runtime. Windows 11 includes it and most Windows 10 computers already have it. If yours does not, download it free from [Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/consumer/).
- An internet connection that can reach the platforms.
- You do not need to install .NET.

### Choose the installer or the portable version

| | Installer | Portable |
|---|---|---|
| File | `OmniDeck-1.0.0-setup.exe` | `OmniDeck-1.0.0-win-x64-portable.zip` |
| Best for | Regular use on one computer | Use without installing |
| Data location | The local app data folder of the current Windows user | Next to the program |

### Use the installer

Installing, installing over an older copy and uninstalling are not yet confirmed on a real PC.

1. Double-click `OmniDeck-1.0.0-setup.exe`.
2. The installer is not digitally signed, so Windows may show "Unknown publisher" or "Windows protected your PC". Check the file first, as described below. If it matches, choose **More info** → **Run anyway**.
3. Follow the steps. OmniDeck is installed for the current Windows user only.

### Use the portable version

1. Extract everything in the zip to a folder you can write to. Do not run it from inside the zip, and do not delete `portable.txt`.
2. Double-click `OmniDeck.exe`. Windows may show the same unknown publisher warning.

If you move to another computer or Windows user, you will have to sign in to each platform again.

### Check the download

Open PowerShell in the folder with the file and run:

```powershell
Get-FileHash .\OmniDeck-1.0.0-setup.exe -Algorithm SHA256
```

The result should match the line for that file in `SHA256SUMS.txt`. Upper and lower case do not matter. If it does not match, do not run the file; download it again.

## First use

### 1. Switch to English

OmniDeck starts in Chinese. Click **设置** (the gear at the bottom left) and choose English. The change takes effect at once.

Names that were already saved, such as the first workspace 我的平台 ("My platforms"), stay as they are. You can rename workspaces.

### 2. Sign in

The first workspace already has one column for each of the five platforms. Scroll right to see the columns that do not fit.

Sign in on the page in each column. Use the platform's own user name and password if you can: Google is likely to refuse "Sign in with Google" here.

You stay signed in after you close and reopen OmniDeck. This was confirmed with test pages. Signing in to the five real platforms and playing their videos are not yet confirmed on a real PC.

### 3. Add a column

1. Click **Add column** at the top right.
2. Choose a platform, or enter an address that starts with `https://`, such as `https://example.com/`.
3. Choose an existing account or create a new one, then add the column.

To use two accounts on one platform, add two columns and choose a different account for each. Their sign-ins are kept apart.

### 4. Arrange columns

| To do this | Do this |
|---|---|
| Change the order | Drag the column title left or right |
| Change the width | Drag the gap between two columns |
| Maximize or restore | Click the double arrow in the column's title bar, or press `Ctrl+Shift+M` |
| Go back, go forward, refresh | Use the buttons in the title bar |
| Mute or unmute | Click the speaker button |
| Zoom, copy the link, open in your browser, close the column | Open the **⋮** menu |

- While you drag a column, a vertical line marks where it will go. Dragging has been tested; the line is not yet confirmed on a real PC.
- Only the current column plays sound; the others are muted by default. The **⋮** menu has an option to keep the sound of a column on.
- Zoom goes from 50% to 200%. Zooming with `Ctrl` and the mouse wheel is not yet confirmed on a real PC.

### 5. Choose a layout

Use the buttons at the top of the window. Pages do not reload when you switch.

- **Columns**: all columns side by side.
- **Main**: a larger first column, with the others stacked in pairs.
- **Grid**: four columns on one screen; scroll right for more.

### 6. Use workspaces

Each workspace keeps its own columns, widths, zoom, accounts and layout.

- Create: click **New** on the left.
- Switch: click its name, or press `Ctrl+1` to `Ctrl+9`.
- Rename or delete: right-click its name. Deleting a workspace does not delete your favorites.
- Use another screen: right-click its name and open it in a new window. Two windows at once have been tested. Three screens and remote desktop are not yet confirmed on a real PC.

Workspaces you cannot see are paused to save resources. The **⋮** menu has an option to keep a column running, though it may run more slowly while you are in another workspace.

### 7. Save and find favorites

- **Save the current page**: click the star, or press `Ctrl+D`. You can add tags and a note.
- **Save one post**: right-click the link of the post and choose to save the link.
- **Save some text**: select the text, right-click it and choose to save it.
- **Find**: click **Favorites** on the left and type in the search box. Titles, notes, tags and saved text are all searched. If you type several words with spaces, only favorites that contain all of them are shown.
- **Export**: click **Export CSV**. The file opens in Excel and leaves out items in the recycle bin.
- **Delete and restore**: deleted favorites go to the **Recycle bin**, where **Restore** brings them back. **Delete forever** and **Empty** cannot be undone.

A favorite holds the link, the title, your tags and note, and any text you selected. It is not a copy of the page. If the original post is deleted, the link stops working.

### 8. Settings

Click **Settings** at the bottom left to change the language, choose the light or dark theme, or keep OmniDeck in the tray when you close the window (off by default). The tray icon and its right-click menu are not yet confirmed on a real PC. If you cannot find the icon, start OmniDeck again and the existing window appears.

## Keyboard shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+1` to `Ctrl+9` | Switch to workspace 1–9 |
| `Ctrl+Shift+M` | Maximize or restore the current column |
| `Ctrl+D` | Save the page in the current column |

## Common questions

**A platform refuses the sign-in or denies access. What can I do?**
Try the platform's own user name and password. If that fails, open the page in your browser from the **⋮** menu. OmniDeck does not get around sign-in checks, captchas or regional limits.

**A column says the page could not be opened or has stopped. What can I do?**
Click **Reload**. The other columns are not affected.

**How do I remove the sign-in of one account?**
Open **Settings**, find the account in the list, choose to clear its sign-in data and confirm. Its columns stay but you must sign in again. Other accounts are not affected.

**Why do some links open in my browser?**
Links that ask for a new window go to your default browser. To stay in OmniDeck, right-click the link and open it in a new column. Sign-in pop-ups still open in OmniDeck and use the account of that column.

**A button does not respond. What can I do?**
Click it again. In testing, the **Favorites** button failed to respond once, for an unknown reason. It did not happen again in the next 56 tries.

**Why can't I export the CSV?**
The file may be open in Excel. Close it or choose another location. The existing file is not changed.

**What if OmniDeck says the database is damaged or missing?**
It restores the latest backup, or creates a new database if there is none. The damaged file is renamed and kept in the data folder.

## Privacy

- OmniDeck does not collect passwords, does not offer to save them, and does not upload your data to any server.
- Sign-ins and favorites are stored only on your computer. The portable folder contains sign-in data too, so do not share it.
- Microsoft's check for harmful sites (SmartScreen) is on. Some addresses are sent to Microsoft to be checked.
- The WebView2 component sends required diagnostic data to Microsoft. OmniDeck cannot turn this off completely.
- The platforms you open handle your data under their own privacy policies.

## Uninstall

**Installed version** (not yet confirmed on a real PC)

1. Close OmniDeck. If you chose to keep it in the tray, turn that option off in **Settings** first, then close the window.
2. Open Windows **Settings** → **Apps**, find OmniDeck and choose **Uninstall**.
3. When asked whether to delete your data, the default is to keep it. If you reinstall later, your favorites and workspaces will still be there.

**Portable version**

Close OmniDeck and delete the whole folder. This also deletes your sign-ins and favorites. Export a CSV first if you want to keep your favorites.
