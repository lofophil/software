# OmniDeck 2.0.0 manual

[中文](manual.zh-CN.md)

OmniDeck puts the official web pages of your social platforms side by side in one window. It saves your layouts as workspaces and keeps your favorites on your own computer. If you connect your own AI service, you can ask all your platforms one question and get a summary, or have a sentence translated into Chinese with its grammar explained.

"Not yet confirmed on a real PC" means that the feature is built but has not been checked in everyday use.

## Install

### Requirements

- 64-bit Windows 10 or Windows 11. So far OmniDeck has only been tested on 64-bit Windows Server 2022; Windows 10 and 11 are not yet confirmed on a real PC.
- The Microsoft Edge WebView2 Runtime. Windows 11 includes it and most Windows 10 computers already have it. If yours does not, download it free from [Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/consumer/).
- An internet connection that can reach the platforms.
- You do not need to install .NET.
- The AI assistant is optional. It needs your own API key, and your API account pays for its use.

### Choose the installer or the portable version

| | Installer | Portable |
|---|---|---|
| File | `OmniDeck-2.0.0-setup.exe` | `OmniDeck-2.0.0-win-x64-portable.zip` |
| Best for | Regular use on one computer | Use without installing |
| Data location | The local app data folder of the current Windows user | Next to the program |

### Use the installer

Installing, installing over an older copy and uninstalling are not yet confirmed on a real PC.

1. Double-click `OmniDeck-2.0.0-setup.exe`.
2. The installer is not digitally signed, so Windows may show "Unknown publisher" or "Windows protected your PC". Check the file first, as described below. If it matches, choose **More info** → **Run anyway**.
3. Follow the steps. OmniDeck is installed for the current Windows user only.

### Use the portable version

1. Extract everything in the zip to a folder you can write to. Do not run it from inside the zip, and do not delete `portable.txt`.
2. Double-click `OmniDeck.exe`. Windows may show the same unknown publisher warning.

If you move to another computer or Windows user, you will have to sign in to each platform and enter your API keys again.

### Upgrade from 1.0.0

Close OmniDeck, then run the new installer. Version 2.0.0 has been tested with data from 1.0.0 and keeps your columns, accounts and workspaces. Installing over the old copy is not yet confirmed on a real PC, so export your favorites first.

### Check the download

Open PowerShell in the folder with the file and run:

```powershell
Get-FileHash .\OmniDeck-2.0.0-setup.exe -Algorithm SHA256
```

The result should match the line for that file in `SHA256SUMS.txt`. Upper and lower case do not matter. If it does not match, do not run the file; download it again.

## First use

### 1. Switch to English

OmniDeck starts in Chinese. Click **设置** (the gear at the bottom left) and choose English. The change takes effect at once; right-click menus on web pages change after a restart.

Names that were already saved, such as the first workspace 我的平台 ("My platforms") and the first account 主号 ("Main account"), stay as they are. You can rename workspaces.

### 2. Sign in

The first workspace already has one column each for X, Facebook, Instagram, Truth Social and TikTok. Scroll right to see the columns that do not fit.

Sign in on the page itself, or choose **Sign in** in the **⋮** menu of the column. Maximize the column if the form does not fit.

Use the platform's own account; for YouTube that is a Google account. On other platforms Google may refuse "Sign in with Google".

You stay signed in after you close and reopen OmniDeck. This was confirmed with test pages. Signing in to the real platforms and playing their videos are not yet confirmed on a real PC.

### 3. Add a column

1. Click **Add column** at the top right.
2. Choose a platform: X, Facebook, Instagram, Truth Social, TikTok, YouTube, WeChat, Qzone, Weibo, Xiaohongshu, Douyin, Bilibili, Zhihu, Threads, Reddit or LinkedIn. Or choose **Custom address** and enter an address that starts with `https://`, such as `https://example.com/`.
3. Choose an existing account or create a new one.
4. Leave the box for opening the sign-in page checked if you want to sign in right away, then click **Add**.

To use two accounts on one platform, add two columns and choose a different account for each. Their sign-ins are kept apart.

WeChat uses its web version, which may not accept every WeChat account. To keep receiving messages while you are in another workspace, turn on **Do not pause automatically** in the **⋮** menu.

### 4. Arrange columns

| To do this | Do this |
|---|---|
| Change the order | Drag the column title left or right |
| Change the width | Drag the gap between two columns |
| Maximize or restore | Click the double arrow in the column's title bar, or press `Ctrl+Shift+M` |
| Go back, go forward, refresh | Use the buttons in the title bar |
| Mute or unmute | Click the speaker button |
| Sign in, zoom, copy the link, open in your browser, close the column | Open the **⋮** menu |

- While you drag a column, a vertical line marks where it will go. Dragging has been tested; the line is not yet confirmed on a real PC.
- Only the current column plays sound; the others are muted by default. To keep the sound of a column on, choose **Play sound when not current** in the **⋮** menu.
- Zoom goes from 50% to 200%. Zooming with `Ctrl` and the mouse wheel is not yet confirmed on a real PC.

### 5. Choose a layout

Use the buttons at the top of the window. Pages do not reload when you switch.

- **Columns**: all columns side by side.
- **Main**: a larger first column, with the others stacked in pairs.
- **Grid**: four columns on one screen, two above and two below; scroll right for more.

### 6. Use workspaces

Each workspace keeps its own columns, widths, zoom, accounts and layout.

- Create: click **New** on the left.
- Switch: click its name, or press `Ctrl+1` to `Ctrl+9`.
- Rename or delete: right-click its name. Deleting a workspace keeps your favorites and sign-ins.
- Use another screen: right-click its name and choose **Open in new window**. Two windows at once have been tested. Three screens and remote desktop are not yet confirmed on a real PC.

Workspaces you cannot see are paused to save resources. To keep a column running, choose **Do not pause automatically** in the **⋮** menu. It may run more slowly while you are in another workspace.

### 7. Save and find favorites

- **Save the current page**: click the star, or press `Ctrl+D`. You can add tags and a note. Sign-in pages cannot be saved, because their addresses may contain sign-in details.
- **Save one post**: right-click the link of the post and choose **Save this link**.
- **Save some text**: select the text, right-click it and choose to save it.
- **Find**: click **Favorites** on the left and type in the search box. Titles, notes, tags and saved text are all searched. If you type several words with spaces, only favorites that contain all of them are shown.
- **Export**: click **Export CSV**. The file opens in Excel and leaves out items in the recycle bin.
- **Delete and restore**: deleted favorites go to the **Recycle bin**, where **Restore** brings them back. **Delete forever** and **Empty** cannot be undone.

A favorite holds the link, the title, the tags, the note and any text you selected. It is not a copy of the page. If the original post is deleted, the link stops working.

### 8. Settings

Click **Settings** at the bottom left to change the language, choose the light or dark theme, or turn on **Keep in tray when closed** (off by default). The tray icon and its right-click menu are not yet confirmed on a real PC. If you cannot find the icon, start OmniDeck again and the existing window appears.

## Use the AI assistant

The AI features have only been tested with a stand-in service on the test computer. No real AI company has been connected yet. The quality, speed and cost of real answers, and how much can be read from each platform once you are signed in, are not yet confirmed on a real PC. AI answers can be wrong, so check important points against the original.

### 1. Set up an AI service

1. Click **Assistant** on the left, then **AI services**.
2. Choose a service: ChatGPT (OpenAI), Claude (Anthropic), DeepSeek, Gemini (Google), Kimi, Qwen (通义千问), Zhipu GLM (智谱) or a custom service. You can set up several and choose between them later.
3. Use the link to the company's website to get an API key, then enter the key.
4. Run the connection check, choose a model from the list and check again. If the model is not listed, type its name.
5. Close Settings when the check says the service works.

- The check sends one very short test question, which your API account also pays for.
- A custom service needs an address that follows the OpenAI format, such as `https://api.example.com/v1`.
- Some companies do not offer their service in every region.

### 2. Ask all your platforms

1. Open **Assistant** → **Ask platforms** and choose a company next to **Use**.
2. Type your question. Fill in **Search words** if you want to search with different words.
3. Check the columns to use. The list shows the columns of all workspaces, and **Select all** checks every one.
4. Click **1. Search platforms**. Each checked column opens the platform's own search page. Columns of other workspaces open in the background, so you do not need to switch.
5. Wait until the columns show search results, then click **2. Summarize**. On a slow connection, clicking too early may summarize the previous page. The **Overall answer** comes first, followed by a summary for each platform. If a platform could not be read, the reason is shown.
6. You can copy all the results, or stop while it is working.

Before you use it:

- **Sign in first.** Some platforms, such as X and Instagram, do not let you search while signed out.
- **Only platforms with a column are read.** If you close a column, it is not read, even if the account is still signed in.
- **Only text already loaded on the page is summarized.** To include more, scroll down in the column before you click **2. Summarize**. OmniDeck does not scroll for you.
- **WeChat, Qzone and custom addresses are not checked at first**, because they may show chats or posts of friends. Only their current page can be summarized, not searched. **Select all** checks them too, and their text is then sent to the company you chose.
- **Every checked column is opened**, including columns in other workspaces that you have not opened yet. Checking many columns uses more memory, so check only the ones you need.
- With many columns, scroll down in the panel to find the two buttons.
- Some platforms may restrict reading their pages with software. Check their terms yourself.

### 3. Translate a sentence and explain its grammar

Translations and explanations are always in Chinese.

1. Select a sentence on a page, right-click it and choose to translate and explain it. Or right-click a paragraph and choose **Translate and explain this paragraph**.
2. The panel shows the Chinese translation, the sentence structure, the grammar, and the words and phrases.
3. Copy the result, or save it to your favorites. The original is kept as the saved text and the explanation as the note, so you can search for both later.

You can also open **Assistant** → **Translate and explain**, type or paste text under **Original**, and click **Translate and explain** or **Translate only**. Text you type yourself has no web page, so it cannot be saved to favorites.

## Keyboard shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+1` to `Ctrl+9` | Switch to workspace 1–9 |
| `Ctrl+Shift+M` | Maximize or restore the current column |
| `Ctrl+D` | Save the page in the current column |

## Common questions

**A platform refuses the sign-in or denies access. What can I do?**
Try the platform's own user name and password. If that fails, choose **Open in external browser** in the **⋮** menu. OmniDeck does not get around sign-in checks, captchas or regional limits.

**The summary says a column is showing a sign-in page. What can I do?**
Sign in in that column, then search again.

**Why does a platform count as summarized when I am not signed in?**
This is a known issue. Some sign-in and "not found" pages are not recognized, so their text is summarized as if it were content. Sign in first, and check that the columns show search results before you click **2. Summarize**.

**The connection check or a summary fails. What can I do?**

| The message is about | Do this |
|---|---|
| A wrong or expired key | Enter the key again |
| No balance or quota left | Add credit or check your quota on the company's website |
| The service failing or being busy | Try again later, or use another company |
| A reply that is not from an AI service | Check the service address. Clear it to go back to the official one |

**Right-clicking a paragraph finds no text to translate. What can I do?**
Select the sentence first, then right-click it.

**A column says the page could not be opened or has stopped. What can I do?**
Click **Reload**. The other columns are not affected.

**How do I remove the sign-in of one account?**
Open **Settings**, find the account in the list, click **Clear login data** and confirm. Its columns stay but you must sign in again. Other accounts are not affected.

**Why do some links open in my browser?**
Links that ask for a new window go to your default browser. To stay in OmniDeck, right-click the link and choose **Open in new column**. Sign-in pop-ups still open in OmniDeck and use the account of that column.

**Why can't I export the CSV?**
The file may be open in Excel. Close it or choose another location. The existing file is not changed.

**What if OmniDeck says the database is damaged or missing?**
It restores the latest backup, or creates a new database if there is none. The damaged file is renamed and kept in the data folder.

## Privacy

- OmniDeck does not collect the passwords of sites and does not offer to save them. It uploads nothing except as described below.
- **No AI service is set up at first.** Once you set one up, OmniDeck sends data only when you click to summarize, translate or check the connection. It sends your question, the text of the columns you checked (also in background workspaces) or the sentence you picked to the company you chose. That company handles it under its own privacy policy.
- API keys are encrypted by Windows and stored on your computer.
- Sign-ins and favorites are stored only on your computer. The portable folder contains sign-in data too, so do not share it.
- Microsoft's check for harmful sites (SmartScreen) is on. Some addresses are sent to Microsoft to be checked.
- The WebView2 component sends required diagnostic data to Microsoft. OmniDeck cannot turn this off completely. Crash reports are not sent.
- The platforms you open handle your data under their own privacy policies.

## Uninstall

**Installed version** (not yet confirmed on a real PC)

1. Close OmniDeck. If you turned on **Keep in tray when closed**, turn it off in **Settings** first, then close the window.
2. Open Windows **Settings** → **Apps**, find OmniDeck and choose **Uninstall**.
3. When asked whether to delete your data, the default is to keep it. If you reinstall later, your favorites and workspaces will still be there.

**Portable version**

Close OmniDeck and delete the whole folder. This also deletes your sign-ins, API keys and favorites. Export a CSV first if you want to keep your favorites.
