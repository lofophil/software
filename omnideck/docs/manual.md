# OmniDeck 2.1.1 manual

[中文](manual.zh-CN.md)

OmniDeck puts the official web pages of your social platforms side by side in one window. It saves your layouts as workspaces and keeps your favorites on your own computer. If you connect your own AI service, you can ask all your platforms one question and get a summary, see its news and events in a trend chart and a network diagram, or have a sentence translated into Chinese with its grammar explained.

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
| File | `OmniDeck-2.1.1-setup.exe` | `OmniDeck-2.1.1-win-x64-portable.zip` |
| Best for | Regular use on one computer | Use without installing |
| Data location | The local app data folder of the current Windows user | The `Data` folder next to the program |

### Use the installer

Installing, installing over an older copy and uninstalling are not yet confirmed on a real PC.

1. Double-click `OmniDeck-2.1.1-setup.exe`.
2. The installer is not digitally signed, so Windows may show "Unknown publisher" or "Windows protected your PC". Check the file first, as described below. If it matches, choose **More info** → **Run anyway**.
3. Follow the steps. OmniDeck is installed for the current Windows user only.

### Use the portable version

1. Extract everything in the zip to a folder you can write to. Do not run it from inside the zip, and do not delete `portable.txt`.
2. Double-click `OmniDeck.exe`. Windows may show the same unknown publisher warning.

If you move to another computer or Windows user, you will have to sign in to each platform and enter your API keys again.

### Upgrade from an older version

**After the upgrade, 2.1.0 and older versions can no longer open your data.** If you may want to go back, do step 1 first.

1. In the old version, open **Settings** and click **Open folder** next to **Data location**. Close OmniDeck and copy the whole data folder to another place. It contains sign-in data, so do not share it.
2. If you use the installer, run the new one. If you use the portable version, extract the new version to a new folder and copy the `Data` folder from the old one into it.

Opening 2.1.0 data with 2.1.1 has been tested: workspaces, columns, accounts and favorites are kept. Installing over the old copy and copying the portable `Data` folder are not yet confirmed on a real PC.

### Check the download

Open PowerShell in the folder with the file and run:

```powershell
Get-FileHash .\OmniDeck-2.1.1-setup.exe -Algorithm SHA256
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
4. Leave **Open the sign-in page first** checked if you want to sign in right away, then click **Add**.

To use two accounts on one platform, add two columns and choose a different account for each. Their sign-ins are kept apart.

WeChat uses its web version, which may not accept every WeChat account. To keep receiving messages while you are in another workspace, turn on **Do not pause automatically** in the **⋮** menu.

### 4. Arrange columns

| To do this | Do this |
|---|---|
| Change the order | Drag the column title left or right |
| Change the width | Drag the gap between two columns |
| Change the height | In the **Main** or **Grid** layout, drag the gap between an upper and a lower page |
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
- **Grid**: four columns on one screen, two above and two below; scroll right for more. You can also drag the gap between left and right.

In **Main** and **Grid**, the pairs on one screen share one dividing line between top and bottom and move together. Its position is saved for each workspace and stays after a restart.

### 6. Use workspaces

Each workspace keeps its own columns, widths, heights, zoom, accounts and layout.

- Create: click **New** on the left.
- Switch: click its name, or press `Ctrl+1` to `Ctrl+9`.
- Rename or delete: right-click its name. Deleting a workspace keeps your favorites and sign-ins.
- Use another screen: right-click its name and choose **Open in new window**. Two windows at once have been tested. Three screens and remote desktop are not yet confirmed on a real PC.

Workspaces you cannot see are paused to save resources. To keep a column running, choose **Do not pause automatically** in the **⋮** menu. It may run more slowly while you are in another workspace.

### 7. Save and find favorites

- **Save the current page**: click the star, or press `Ctrl+D`. You can add tags and a note. Sign-in pages cannot be saved, because their addresses may contain sign-in details.
- **Save one post**: right-click the link of the post and choose **Save this link**.
- **Save some text**: select the text, right-click it and choose **Save selected text**.
- **Find**: click **Favorites** on the left and type in the search box. Titles, notes, tags and saved text are all searched. If you type several words with spaces, only favorites that contain all of them are shown.
- **Export**: click **Export CSV**. The file opens in Excel and leaves out items in the recycle bin.
- **Delete and restore**: deleted favorites go to the **Recycle bin**, where **Restore** brings them back. **Delete forever** and **Empty** cannot be undone.

A favorite holds the link, the title, the tags, the note and any text you selected. It is not a copy of the page. If the original post is deleted, the link stops working.

### 8. Enlarge a panel or give it its own window

This works for the **Favorites**, **Assistant** and **Trends** panels:

- **Make it wider**: drag the right edge of the panel. Each panel keeps its own width, also after a restart.
- **Own window**: click **Open in its own window** at the top right of the panel. You can move, resize and maximize the new window. Text you have typed is kept.
- **Put it back**: click **Put back into the main window** in the same place.

After a restart, panels first open in the main window. While a separate window is in front, shortcuts such as `Ctrl+1` to `Ctrl+9` and `Ctrl+D` do not work; click the main window first.

### 9. Settings

Click **Settings** at the bottom left to change the language, choose the light or dark theme, or turn on **Keep in tray when closed** (off by default). The tray icon and its right-click menu are not yet confirmed on a real PC. If you cannot find the icon, start OmniDeck again and the existing window appears.

## Use the AI assistant

The AI features have only been tested with a stand-in service on the test computer. No real AI company has been connected yet. These points are not yet confirmed on a real PC: the quality, speed and cost of real answers, whether the keywords fit your question, the accuracy of the events in the charts, and how much can be read from each platform once you are signed in. AI answers can be wrong, so check important points against the original.

### 1. Set up an AI service

1. Click **Assistant** on the left, then **AI services**.
2. Choose a service: ChatGPT (OpenAI), Claude (Anthropic), DeepSeek, Gemini (Google), Kimi, Qwen (Alibaba), GLM (Zhipu) or **Custom service**. You can set up several and choose between them later.
3. Click **Get a key (opens the browser)**, get an API key on the company's website and enter it under **API key**.
4. Click **Check connection**, choose a model from the list and check again. If the model is not listed, type its name.
5. Close Settings when the check says **Ready to use**.

- The check sends one very short test question, which your API account also pays for.
- A custom service needs an address that follows the OpenAI format, such as `https://api.example.com/v1`.
- Some companies do not offer their service in every region.

### 2. Ask all your platforms

1. Open **Assistant** → **Ask platforms** and choose a company next to **Use**.
2. Type a sentence or a few keywords under **Question or keywords**.
3. Check the columns to use. The list shows the columns of all workspaces, and **Select all** checks every one.
4. Click **Search and summarize**. OmniDeck opens each platform's own search page in the checked columns, waits for the pages, then reads and summarizes them. Columns of other workspaces open in the background, so you do not need to switch.
5. Read the **Overall answer** first, then the summary for each platform. If a platform could not be read, the reason is shown.
6. Click **Copy all** to keep the results. **Stop** ends the work at any time.

After the summary, OmniDeck makes the [trend chart and network diagram](#3-see-trends-and-connections) by itself.

**The three buttons**

| Button | What it does |
|---|---|
| Search and summarize | Searches, reads and summarizes in one go |
| Only search | Only opens the search pages. With keywords, no AI service is needed |
| Only summarize | Summarizes what the columns show now, without searching. Scroll down in a column first if you want to include more |

**Sentences and keywords**

- **A sentence** is first turned into keywords by the AI, then searched. Weibo, Xiaohongshu, Douyin, Bilibili and Zhihu get Chinese keywords; the others usually get English ones. The keywords are shown, and you can change them and search again.
- **Keywords** are searched exactly as you typed them, without asking the AI, and a message says so.
- **If a sentence was taken for keywords**, click **Turn into keywords and search again**. This repeats what you did last. After **Search and summarize**, it makes a new summary, which costs again.
- **If keywords were taken for a sentence** (some film titles, for example), type them in the **Keywords** box below. Words in that box are always searched as they are.
- **If the AI cannot help** (no service, an error or a long wait), your own text is searched and the reason is shown.

Before you use it:

- **Sign in first.** Some platforms, such as X and Instagram, do not let you search while signed out.
- **Only platforms with a column are read.** If you close a column, it is not read, even if the account is still signed in.
- **Only text already loaded on the page is summarized.** OmniDeck does not scroll for you.
- **WeChat, Qzone and custom addresses are not checked at first**, because they may show chats or posts of friends. Only their current page can be summarized, not searched. **Select all** checks them too, and their text is then sent to the company you chose.
- **Every checked column is opened**, including columns in other workspaces that you have not opened yet. Checking many columns uses more memory, so check only the ones you need.
- **More columns cost more.** The AI is asked once for each column, once for the overall answer and once for the charts, plus once more if you ask with a sentence. Summarizing 8 columns with a sentence, for example, takes 11 requests.
- Some platforms may restrict reading their pages with software. Check their terms yourself.

### 3. See trends and connections

The **Trends** panel turns the news and events in a summary into charts. They are made after each summary, and the summary you are reading stays open.

1. Finish a summary as described above.
2. Click **Show trends and network**, or **Trends** on the left.
3. Wait while the events are being sorted. You can stop it at any time.
4. Switch between **Over time** and **Network**.

The top of the panel shows the question, the columns used and the time they were read. Columns that could not be read are listed too.

**Enlarge one chart**: click **Open this diagram in its own window**, to the right of the tabs. Both charts can be open at the same time, and they grow with their windows. Put a chart back with the same button, or close its window. You can also make the whole panel wider.

**Over time**

- Each bar is an hour, a day, a week, a month or a year, depending on the time range of the events. Colors stand for platforms.
- The height counts mentions: one for each platform that tells an event.
- Click a bar to scroll to its events in the **Timeline** below.
- Events with no date or an imprecise date get no bar. Their number is shown, and they are listed in the timeline.

**Network: how to read it**

| What you see | What it means |
|---|---|
| Colors from purple through blue, cyan and green to yellow | Time, from early to late. People, organizations, places and topics take the time of the events they are connected to |
| Gray | Time unknown |
| A larger dot | More influence: more platforms mention it, and it has more or stronger connections |
| A wider line | A stronger connection, mentioned by more platforms |
| An arrow | The direction of the connection |
| The icon in a dot | Event, person, organization, place or topic |

There are three layouts, and your choice is saved:

- **Through time**: from left to right in the order of time, with unknown times in the last column. Good for following what happened.
- **From the center**: the most influential in the middle, the less connected further out. Good for finding the core.
- **Clusters**: closely connected ones together, each group named after its most influential member. Good for seeing the separate topics.

To use the diagram:

- Click a dot to highlight it and the dots connected to it, and to see its description, influence, connections and source platforms below. Click an empty place to clear this.
- Use **−** and **+** to zoom, or the double arrow (**Fit to window**) to see everything. Drag an empty place to move the diagram. Zooming with `Ctrl` and the mouse wheel is not yet confirmed on a real PC.
- With many dots, the text is very small when everything is shown, most of all in **Clusters**. Zoom in, or use a separate window.

Before you use it:

- **The charts show only what the columns had loaded** when they were summarized. They are not statistics of whole platforms, and influence is counted from the same content.
- **The AI finds the events, dates and connections and can be wrong.** Check important points against the original.
- **With many columns, only part of the text of each platform is used.** All platforms share about 48,000 characters of page text, plus the summaries.
- **The charts disappear when you close OmniDeck or summarize a new question.**
- Each summary is followed by one more paid request for the charts. It goes to the company that wrote the summary.

### 4. Translate a sentence and explain its grammar

Translations and explanations are always in Chinese.

1. Select a sentence on a page, right-click it and choose **Translate and explain selected text**. Or right-click a paragraph and choose **Translate and explain this paragraph**.
2. The panel shows the Chinese translation, the sentence structure, the grammar, and the words and expressions.
3. Click **Copy all** or **Save to favorites**. The original is kept as the saved text and the explanation as the note, so you can search for both later.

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

**A platform shows an error. Why does it count as summarized?**
This is a known issue. A platform's own error page, such as the one TikTok sometimes shows, may not be recognized. Its text is then summarized as if it were content, and used for the charts too. Refresh that column, wait until it shows search results, then click **Only summarize**.

**Why did the keywords I changed disappear?**
This is a known issue. After the AI has made keywords, changing the question empties the keyword boxes, including words you changed yourself. Change the question first, then the keywords.

**In Trends, I cannot see which columns were not read, or a date is cut off. What can I do?**
This is a known issue when the panel is very narrow. Make it wider. In **Through time**, the date range above a narrow column may be cut off too; the full time is shown below each event.

**There are no charts, or they are incomplete. What can I do?**

| The message is about | Do this |
|---|---|
| Asking and summarizing first | There is no summary yet, or OmniDeck was restarted. Summarize once |
| No particular news or events | Ask another question, or scroll down in the columns and click **Only summarize** |
| An answer that is not in the required form | Click **Make again**. If that fails, choose another model and summarize again |
| An answer that was cut off | Some events may be missing. Click **Make again**, or check fewer columns and summarize again |

**The connection check or a summary fails. What can I do?**

| The message is about | Do this |
|---|---|
| A wrong or expired key | Enter the key again |
| No credit or quota left | Add credit or check your quota on the company's website |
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

**What if OmniDeck says the data was saved by a newer version?**
The data has already been opened with a newer version, so use that version. To use the old one, you need the copy of the data folder you made before the upgrade.

**What if OmniDeck says the database is damaged or missing?**
It restores the latest backup, or creates a new database if there is none. The damaged file is renamed and kept in the data folder.

## Privacy

- OmniDeck does not collect the passwords of sites and does not offer to save them. It uploads nothing except as described below.
- **No AI service is set up at first.** Once you set one up, text is sent to the company you chose only when you ask. That company handles it under its own privacy policy.
  - Searching with a sentence sends your question, to turn it into keywords. **Only search** with keywords sends nothing.
  - Summarizing, which includes making the charts afterwards, sends your question and the text of the columns you checked, also in background workspaces.
  - Translating sends the text you picked.
  - Checking the connection sends one test question.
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
