# OmniDeck 2.2.0 manual

[中文](manual.zh-CN.md)

Open several platforms side by side, save the layout as a workspace and keep favorites on your PC. You can search public WeChat articles without signing in to WeChat. To work with something in WeChat for Windows, copy just the text or link you want to use. See [Use WeChat](#use-wechat) for the limits of desktop docking.

Optional AI tools can summarize selected columns, chart events and explain sentences in Chinese. Features marked “not yet confirmed on a real PC” still need checking in everyday use.

## Install

### Requirements

- 64-bit Windows 10 or Windows 11. So far OmniDeck has only been tested on 64-bit Windows Server 2022; Windows 10 and 11 are not yet confirmed on a real PC.
- The Microsoft Edge WebView2 Runtime. Windows 11 includes it and most Windows 10 computers already have it. If yours does not, download it free from [Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/consumer/).
- An internet connection that can reach the platforms.
- You do not need to install .NET.
- For summaries, charts and translations, use your own API key. Your provider bills your API account. Windows encrypts the key and stores it on this PC.

### Choose the installer or the portable version

| | Installer | Portable |
|---|---|---|
| File | `OmniDeck-2.2.0-setup.exe` | `OmniDeck-2.2.0-win-x64-portable.zip` |
| Best for | Regular use on one computer | Use without installing |
| Data location | The local app data folder of the current Windows user | The `Data` folder next to the program |

### Use the installer

Installing, installing over an older copy and uninstalling are not yet confirmed on a real PC.

1. [Check the download](#check-the-download) before opening `OmniDeck-2.2.0-setup.exe`.
2. The installer is not digitally signed. Windows may show **Unknown publisher** or **Windows protected your PC**. If you are unsure of the file’s origin or the checksum differs, cancel.
3. Follow the steps. OmniDeck is installed for the current Windows user only.

### Use the portable version

1. [Check the download](#check-the-download), then extract the entire ZIP to a writable folder. Keep `portable.txt` in place.
2. Double-click `OmniDeck.exe`. Windows may show the same unknown publisher warning.

If you switch PCs or Windows users, sign in to the platforms again. Windows cannot read the previously encrypted API key in the new environment. Enter your own key again in **AI services**.

### Upgrade from an older version

**After the upgrade, 2.1.0 and older versions can no longer open your data.** If you may want to go back, do step 1 first.

1. In the old version, open **Settings** and click **Open folder** next to **Data location**. Close OmniDeck and copy the whole data folder to another place. It contains sign-in data, so do not share it.
2. If you use the installer, run the new one. If you use the portable version, extract the new version to a new folder and copy the `Data` folder from the old one into it.

Back up your data before upgrading. Installation over a previous version, moving portable data and returning to 2.1.1 are not yet confirmed on a real PC.

### Check the download

Open PowerShell in the download folder. Run the command for the package you have.

```powershell
Get-FileHash .\OmniDeck-2.2.0-setup.exe -Algorithm SHA256
Get-FileHash .\OmniDeck-2.2.0-win-x64-portable.zip -Algorithm SHA256
```

Compare the **Hash** value with the entry for that filename in `SHA256SUMS.txt`. Ignore differences in letter case. If the values differ, do not run the file.

## First use

### 1. Switch to English

OmniDeck starts in Chinese. Click **设置** (the gear at the bottom left) and choose English. The change takes effect at once; right-click menus on web pages change after a restart.

Names that were already saved, such as the first workspace 我的平台 ("My platforms") and the first account 主号 ("Main account"), stay as they are. You can rename workspaces.

### 2. Sign in

The first workspace already has one column each for X, Facebook, Instagram, Truth Social and TikTok. Scroll right to see the columns that do not fit.

Sign in on the page itself, or choose **Sign in** in the **⋮** menu of the column. Maximize the column if the form does not fit.

Use the platform's own account; for YouTube that is a Google account. On other platforms Google may refuse "Sign in with Google".

Sign-ins persisted after a restart on test pages. Sign-in, session persistence, separate accounts and video playback on the actual platforms are not yet confirmed on a real PC.

### 3. Add a column

1. Click **Add column** at the top right.
2. Choose a platform: X, Facebook, Instagram, Truth Social, TikTok, YouTube, WeChat, WeChat Files, WeChat Articles, Qzone, Weibo, Xiaohongshu, Douyin, Bilibili, Zhihu, Threads, Reddit or LinkedIn. Or choose **Custom address** and enter an address that starts with `https://`, such as `https://example.com/`.
3. Choose an existing account or create a new one.
4. Leave **Open the sign-in page first** checked if you want to sign in right away, then click **Add**.

To use two accounts on one platform, add two columns and choose a different account for each. Their sign-ins are kept apart.

There are three choices for WeChat:

- **WeChat** defaults to [docking the official Windows app](#use-wechat). Existing web columns can stay in place. Some accounts cannot use WeChat for Web. Docking is not yet confirmed on a real PC.
- **WeChat Files** opens the official page for file transfer only. File transfer is not yet confirmed on a real PC.
- **WeChat Articles** searches public WeChat articles through the Sogou search engine. You do not need to sign in to WeChat, so you can ignore the sign-in hint shown when you add it.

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

Favorites store the title, link, tags, note and any selected text. If a post disappears, only the text you saved remains available locally. See [Use WeChat](#use-wechat) for text without a link.

### 8. Enlarge a panel or give it its own window

This works for the **Favorites**, **Assistant** and **Trends** panels:

- **Make it wider**: drag the right edge of the panel. Each panel keeps its own width, also after a restart.
- **Own window**: click **Open in its own window** at the top right of the panel. You can move, resize and maximize the new window. Text you have typed is kept.
- **Put it back**: click **Put back into the main window** in the same place.

After a restart, panels first open in the main window. While a separate window is in front, shortcuts such as `Ctrl+1` to `Ctrl+9` and `Ctrl+D` do not work; click the main window first.

### 9. Settings

Click **Settings** at the bottom left to change the language, choose the light or dark theme, or turn on **Keep in tray when closed** (off by default). The tray icon and its right-click menu are not yet confirmed on a real PC. If you cannot find the icon, start OmniDeck again and the existing window appears.

## Use WeChat

OmniDeck can dock the official WeChat for Windows, already signed in on your computer, on the right side of its window. It only changes the position, size, minimizing and front-to-back order of the WeChat window. It does not read your chats, click or type for you, or modify WeChat. OmniDeck is not affiliated with Tencent.

**Docking and the actions below are not yet confirmed on a real PC.** Checks with a substitute window do not establish how the official app behaves. This includes switching between apps, resizing, changing screens, recovery after a crash, typing, sending files and using 125% or 150% display scaling.

### 1. Dock WeChat

1. Open WeChat for Windows yourself and sign in. OmniDeck does not start WeChat for you.
2. Choose **Add column → WeChat** to use the default docking option, or click **WeChat** at the top. From an existing web column, choose **Dock WeChat for Windows**. You can keep the web column.
3. If there are several WeChat windows, choose one. If WeChat is not running or is hidden in the tray, open it when asked. It is docked as soon as its window appears.

Once it is docked:

- Collapse or expand the area on the right. It stays in place when you scroll through columns. When you move, maximize, minimize or restore OmniDeck, check that the separate WeChat window follows it.
- Drag the divider on the left or either side of the WeChat window, then release. The dock remembers the width. If you reach a size limit, check the message above the window.
- If WeChat makes itself wider, for example when you open its search, the docking area grows with it. The columns get less room or scroll sideways.
- If you close WeChat or hide it in the tray, reopen the main WeChat window. It docks automatically when it appears. If it stays separate, click **Dock again** and select the main window.
- When you undock WeChat or exit OmniDeck, WeChat goes back to its earlier position and size. If OmniDeck ends unexpectedly, this happens at the next start.

### 2. Work with text from WeChat

Select and copy the text in WeChat first, then click a button above the docked window:

| Button | What it does |
|---|---|
| **Translate** | Translates the copied text into Chinese and explains its grammar |
| **AI summary** | Summarizes the copied text |
| **Save** | Saves text without a URL under WeChat. Add tags or a note, then use Favorites to search, edit, export or restore the item |
| **Add to trends** | Adds the copied text to the charts. When you confirm, OmniDeck also resends the existing sources in **Trends** to the AI provider |
| **Open link** | Opens a copied `https` link, such as a WeChat article, in a column |

- Each button reads the clipboard once when clicked. OmniDeck does not monitor it.
- For translation, summaries or trends, check the text and the AI provider shown in the preview. Confirm only if you want that provider to receive the text.
- Once an article is open in a column, you can summarize, translate and save it like any other page.

## Use the AI assistant

AI features have been tested with a local stand-in service. Real providers, the relevance of suggested keywords, accuracy, response time, charges and access to signed-in content are not yet confirmed on a real PC. Check important answers against the original pages.

### 1. Set up an AI service

1. Click **Assistant** on the left, then **AI services**.
2. Choose a service: ChatGPT (OpenAI), Claude (Anthropic), DeepSeek, Gemini (Google), Kimi, Qwen (Alibaba), GLM (Zhipu) or **Custom service**. You can set up several and choose between them later.
3. Click **Get a key (opens the browser)**. Get your own API key from the provider’s website and paste it into **API key**. Leave the field blank if your custom service needs no key. Never put the key in the question box.
4. Click **Check connection**, choose a model from the list and check again. If the model is not listed, type its name.
5. Close Settings when the check says **Ready to use**.

- The check sends one very short test question, which your API account also pays for.
- A custom service needs an address that follows the OpenAI format, such as `https://api.example.com/v1`.
- Some companies do not offer their service in every region.

### 2. Search across platforms

1. Open **Assistant** → **Ask platforms** and choose a company next to **Use**.
2. Type a sentence or a few keywords under **Question or keywords**.
3. Check the columns to use. The list shows the columns of all workspaces, and **Select all** checks every one.
4. Click **Search and summarize**. OmniDeck opens search pages for the selected searchable platforms, including those in other workspaces. It uses the text loaded in each column to prepare the summaries.
5. Read the **Overall answer** first, then the summary for each platform. If a platform could not be read, the reason is shown.
6. Click **Copy all** to keep the results. **Stop** ends the work at any time.

After the summary, OmniDeck makes the [trend chart and network diagram](#4-see-trends-and-connections) by itself.

**The three buttons**

| Button | What it does |
|---|---|
| Search and summarize | Searches, reads and summarizes in one go |
| Only search | Only opens the search pages. With keywords, no AI service is needed |
| Only summarize | Summarizes what the columns show now, without searching. Scroll down in a column first if you want to include more |

**Sentences and keywords**

- **A sentence** is first turned into keywords by the AI, then searched. WeChat Articles, Weibo, Xiaohongshu, Douyin, Bilibili and Zhihu get Chinese keywords; the others usually get English ones. The keywords are shown, and you can change them and search again. Keywords you changed are kept when you edit the question.
- **Keywords** go directly to the search pages. **Only search** skips AI when you supply keywords. **Search and summarize** still uses AI for the summaries and charts.
- **If a sentence was taken for keywords**, click **Turn into keywords and search again**. This repeats what you did last. After **Search and summarize**, it makes a new summary, which costs again.
- **If keywords were taken for a sentence** (some film titles, for example), type them in the **Keywords** box below. Words in that box are always searched as they are.
- **If the AI cannot help** (no service, an error or a long wait), your own text is searched and the reason is shown.

Before you use it:

- **Sign in first.** Some platforms, such as X and Instagram, do not let you search while signed out.
- **Select sources across workspaces.** A signed-in account needs an open column to participate. WeChat Articles is the exception. If selected, its column is added automatically when you search.
- **Only text already loaded on the page is summarized.** OmniDeck does not scroll for you.
- **WeChat chats and Moments are not searched**, and docked WeChat is not read.
- **Review the list before summarizing.** WeChat for Web, WeChat Files, Qzone and custom pages are unchecked by default. They have no platform search. Choosing **Select all** can include private text visible on those pages in the material sent to your provider for a summary.
- **Every checked column is opened**, including columns in other workspaces that you have not opened yet. Checking many columns uses more memory, so check only the ones you need.
- **One question can generate several charges.** For example, searching with a sentence and summarizing 8 columns can take 11 requests. Converting the sentence to keywords takes 1, the column summaries take 8, the overall answer takes 1 and the charts take 1. Your provider determines the cost.
- Some platforms may restrict reading their pages with software. Check their terms yourself.

### 3. Search WeChat articles

**WeChat Articles** is selected by default. It searches public articles through Sogou without signing in to WeChat. For a question, the assistant generates Chinese keywords for this source. To choose the exact terms, enter Chinese keywords yourself. A readable list provides article titles, account names, dates and excerpts for the comparison and charts. Chats and Moments are excluded.

**Check your clipboard before searching.** By default, OmniDeck copies the keywords and replaces the clipboard contents when WeChat is docked or when Sogou requires a manual search. The latter can happen even without WeChat open. To keep your clipboard intact, turn off **Copy the keywords after a search** in **Settings** first.

If Sogou shows a verification screen, a blank page or a page other than the article list, other platforms can finish first. When prompted to search manually, follow these steps.

1. Click **Show column**. Check the keywords above **WeChat Articles**. Complete any verification yourself.
2. On the Sogou home page, click **Copy keywords** if needed. Paste the keywords into the search box with `Ctrl+V` and search.
3. Select **微信** (WeChat) on Sogou.
4. When the article list appears, click **Continue** once. The first click already incurs API charges to summarize the articles and update the comparison and charts. Wait for the update to finish. Clicking again while the list loads may cost extra.

- Until articles are available, this source stays out of the summary. The verification page is excluded. Sogou may still ask for verification next time, even with cookies saved.
- Click an article in the Sogou WeChat results to open it in an OmniDeck column. You can translate selected text or save the article. To summarize the loaded text, select just that column and click **Only summarize**.
- If WeChat is docked, click **To WeChat** in the search prompt to bring it forward, then press `Ctrl+V` and `Enter` in its search box yourself. OmniDeck sends no keystrokes or clicks.

A direct article list was read and summarized using a local test service. When the column showed the Sogou home page, the other sources continued. **Live search, verification, blank or empty results, continuing after verification, opening articles and automatic copying are not yet confirmed on a real PC.**

### 4. See trends and connections

The **Trends** panel turns the news and events in a summary into charts. They are made after each summary, and the summary you are reading stays open.

1. Follow [Search across platforms](#2-search-across-platforms) to finish a summary.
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
- With many dots in a narrow panel, the text is very small. Make the panel wider, zoom in, or use a separate window.

Before you use it:

- **The charts show only what the columns had loaded** when they were summarized. They are not statistics of whole platforms, and influence is counted from the same content.
- **The AI finds the events, dates and connections and can be wrong.** Check important points against the original.
- **With many columns, only part of the text of each platform is used.** All platforms share about 48,000 characters of page text, plus the summaries.
- **The charts disappear when you close OmniDeck or summarize a new question.**
- Each summary is followed by one more paid request for the charts. It goes to the company that wrote the summary.

### 5. Translate a sentence and explain its grammar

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
This is a known issue. Some error pages, such as "access denied" on TikTok, are not recognized. Their text is then summarized as if it were content, and used for the charts too. Refresh that column, wait until it shows search results, then click **Only summarize**.

**The web version of WeChat says "This service is unavailable for your account". What can I do?**
WeChat restricts some accounts, and OmniDeck cannot change that. [Dock WeChat for Windows](#use-wechat) instead.

**WeChat Articles keeps asking for a verification. What can I do?**
Complete it yourself, following the steps in [Search WeChat articles](#3-search-wechat-articles). If you do not need these articles, uncheck **WeChat Articles**.

**I unchecked WeChat Articles. Why was the column added anyway?**
This is a known issue: the choice is not saved when you uncheck it with a screen reader or a similar tool. Use the mouse instead.

**There are no charts, or they are incomplete. What can I do?**

| Message or excerpt | Do this |
|---|---|
| First ask a question in the AI assistant and summarize. | There is no summary yet, or OmniDeck was restarted. Summarize once |
| No particular news or events were found in what was read this time. | Ask another question, or scroll down in the columns and click **Only summarize** |
| The AI did not answer in the required form, so nothing can be drawn. | Click **Make again**. If that fails, choose another model and summarize again |
| The answer of the AI was cut off. Some events and connections may be missing. | Click **Make again**, or check fewer columns and summarize again |

**The connection check or a summary fails. What can I do?**

| Message or excerpt | Do this |
|---|---|
| Please enter the API key first. | In **AI services**, click **Get a key (opens the browser)** and enter the key you obtain in **API key** |
| The key is wrong or no longer valid. | Re-enter your API key. If it is no longer valid, get a new one from your provider first |
| The credit or quota of the API account is used up. | Add credit or check your quota on the company's website |
| The service has a problem or is too busy. Please try again later. | Try again later, or use another company |
| This is not an answer of an AI service. Please check the address. | Check **Service address**. Clear it to go back to the official one |

**Right-clicking a paragraph finds no text to translate. What can I do?**
Select the sentence first, then right-click it.

**A column says the page could not be opened or has stopped. What can I do?**
Click **Reload**. The other columns are not affected.

**How do I remove the sign-in of one account?**
Open **Settings**, find the account in the list, click **Clear login data** and confirm. Its columns stay but you must sign in again. Other accounts are not affected.

**Why do some links open in my browser?**
Most links that request a new window open in your browser. To stay in OmniDeck, right-click and choose **Open in new column**. Sign-in windows use the current column’s account. For Sogou results, see [Search WeChat articles](#3-search-wechat-articles).

**Why can't I export the CSV?**
The file may be open in Excel. Close it or choose another location. The existing file is not changed.

**What if OmniDeck says the data was saved by a newer version?**
The data has already been opened with a newer version, so use that version. To use the old one, you need the copy of the data folder you made before the upgrade.

**What if OmniDeck says the database is damaged or missing?**
It restores the latest backup, or creates a new database if there is none. The damaged file is renamed and kept in the data folder.

## Privacy

- OmniDeck does not collect platform passwords or offer to save them.
- **No AI service is set up at first.** Once you set one up, text is sent to the company you chose only when you ask. That company handles it under its own privacy policy.
  - A sentence goes to the provider for conversion to keywords. **Only search** with keywords skips the AI provider. The search sites still receive the keywords.
  - Summarizing, which includes making the charts afterwards, sends your question and the text of the columns you checked, also in background workspaces.
  - Translating sends the text you picked.
  - For AI actions above docked WeChat, review the text and recipient first. OmniDeck sends the copied text only after you confirm. **Add to trends** also resends the sources already in **Trends**.
  - Checking the connection sends one test question.
- When you search, the keywords go to each platform's own search page, and to Sogou for WeChat articles.
- OmniDeck does not read your WeChat chats, Moments or the content of the WeChat window. It reads the clipboard once when you click a button above docked WeChat.
- Use your own API key. Your provider bills your API account. Windows encrypts your key and stores it on this PC.
- Sign-ins and favorites are stored only on your computer. The portable folder contains sign-in data too, so do not share it.
- Microsoft's check for harmful sites (SmartScreen) is on. Some addresses are sent to Microsoft to be checked.
- The WebView2 component sends required diagnostic data to Microsoft. OmniDeck cannot turn this off completely. Crash reports are not sent.
- The platforms you open handle your data under their own privacy policies.

## Uninstall

Removing the local copy of your API key leaves the key active with the provider. To prevent further charges to your API account from that key, revoke it on the provider’s website.

**Installed version** (not yet confirmed on a real PC)

1. Close OmniDeck. If you turned on **Keep in tray when closed**, turn it off in **Settings** first, then close the window.
2. Open Windows **Settings** → **Apps**, find OmniDeck and choose **Uninstall**.
3. By default, the uninstaller keeps your favorites, workspaces and the API key that Windows encrypted on this PC. Choose to delete your data to remove these as well.

**Portable version**

Export favorites first if you want a CSV copy. Exit OmniDeck and remove the portable folder. This also removes local sign-ins, the encrypted API key and favorites. Portable removal is not yet confirmed on a real PC.
