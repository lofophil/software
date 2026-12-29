# Changelog · 更新记录

## 2.2.0 · 2026-12-28

- **Dock WeChat for Windows** on the right side of the window. It moves and resizes together with OmniDeck and stays a separate, official WeChat window. This is for accounts that cannot use the web version of WeChat.
- Copy text or an HTTPS link in WeChat, then choose translation and grammar help, an AI summary, a favorite, trend analysis or opening the link. Review the copied text and recipient before sending anything to AI.
- **WeChat Articles** is selected by default for public searches through Sogou. No WeChat sign-in is needed. Other platforms can finish while you complete verification. Once the article list appears, click **Continue** once to update the comparison and charts. Chats and Moments are excluded.
- By default, OmniDeck automatically copies keywords and replaces the clipboard contents when WeChat is docked or when Sogou requires a manual search. Turn off **Copy the keywords after a search** in **Settings** to copy manually.
- **WeChat Files**, the official file transfer page, can be added as a column.
- Favorites can hold text without a web address.
- The network diagram is easier to read: clusters use the space better, and dates above narrow columns are shown in full.
- Fixed: keywords you had changed disappeared when you edited the question.
- Fixed: a very narrow Trends panel did not show which columns could not be read.

OmniDeck only docks the official Windows app and is not affiliated with Tencent. Docking, clipboard actions, file transfer and the full live Sogou workflow are not yet confirmed on a real PC.

- **停靠微信电脑版**：官方微信窗口可以停靠在右侧，跟随 OmniDeck 移动和缩放，仍是独立窗口。适合不能使用微信网页版的账号。
- 在微信中复制文字或 HTTPS 链接后，可选择翻译解释、AI 总结、收藏、加入趋势分析或打开链接。发送给 AI 前可核对文字和接收方。
- **微信公众号**默认参加检索。通过搜狗搜索公开文章，不用登录微信。遇到验证时，其他平台可先完成总结。自行验证并找到文章列表后，只点一次“继续”即可补充比较和图谱。聊天记录和朋友圈不参加检索。
- 停靠微信，或搜狗需要手动搜索时，OmniDeck 默认会自动复制关键词并替换剪贴板内容。要保留原内容，请在检索前到“设置”中关闭“搜索后自动复制关键词”。
- **微信文件传输助手**：可以新增为栏目，使用微信官方网页。
- 没有网址的文字也可以收藏。
- 网络结构图更清楚：聚类分组更好地利用空间，较窄的列也能显示完整日期。
- 修改问题后，手动编辑过的关键词会保留。
- 趋势图谱面板较窄时，也能看到哪些栏目没有读到。

微信区只停靠官方微信电脑版，OmniDeck 与腾讯没有关联。真实微信停靠、剪贴板操作、文件传输及搜狗真实检索全流程尚未在真机上确认。

## 2.1.1 · 2026-12-28

- **Ask with a sentence or with keywords**: a sentence is turned into keywords by the AI before the search, which takes one more paid request. Keywords are searched as you typed them. You can see and change the keywords.
- **Search and summarize** does everything with one click. **Only search** and **Only summarize** are still there. Filling in only the keywords now works too.
- **Larger panels**: drag the right edge of Favorites, Assistant or Trends to make it wider, or open it in its own window. Each chart can also be opened in its own window.
- **New network diagram**: colors show time, larger dots mean more influence, and line width and arrows show the connections. Choose between Through time, From the center and Clusters.
- **Main and Grid**: drag the line between upper and lower pages. In Grid, the line between left and right can be dragged too.
- Fixed: signed-out platforms that showed a sign-in page could count as summarized. The summary now says that they were not read.
- Fixed: a broken emoji in the AI's answer could keep the charts from being made.
- Fixed: with many columns, you had to scroll down to reach the search and summarize buttons. They now stay in view.

After the upgrade, 2.1.0 and older versions can no longer open your data. Copy your data folder first if you may want to go back.

The AI features have only been tested with a stand-in service. Real AI companies and installing over an older version are not yet confirmed on a real PC.

- **可以用一句话或关键词提问**：输入一句话时，先由 AI 转成关键词再搜索，会多一次付费请求；输入关键词时，按原样搜索。关键词会显示出来，可以修改。
- **一次完成搜索和总结**：点“搜索并总结”就能完成全部步骤，也可以“只搜索”或“只总结”。只填关键词时，现在也能搜索和总结。
- **面板可以放大**：拖动“收藏”“AI 助手”“趋势图谱”的右边缘可以拉宽，也可以在单独窗口中打开。两张图也可以各自单独打开。
- **新的网络结构图**：颜色表示时间，点越大影响越大，线的粗细和箭头表示关系。可以选择时间流向、中心扩散或聚类分组。
- **主次和四宫格**：上下两页之间可以拖动；四宫格的左右之间也可以拖动。
- 修正：没有登录、正在显示登录页的平台可能被算作“已总结”。现在会写明没有读取。
- 修正：AI 的回答中有不完整的表情符号时，不能生成趋势图谱。
- 修正：栏目多时，要向下滚动才能看到“搜索”和“总结”按钮。现在按钮一直显示。

升级后，2.1.0 和更早的版本不能再打开你的数据。想保留退回旧版本的可能，请先复制数据文件夹。

AI 功能只用本机的替代服务测试过。真实的 AI 公司和覆盖安装尚未在真机上确认。

## 2.1.0 · 2026-12-27

- New **Trends** panel: after each summary, OmniDeck turns the news and events it found into charts.
- **Over time**: bars show how many times platforms mention events per hour, day or month, with a timeline below.
- **Network**: a diagram shows how events, people, organizations, places and topics are connected. Click a box to see its description, connections and source platforms.
- Making the charts is one more paid AI request after each summary. It goes to the company that wrote the summary.
- The charts are not kept when you close OmniDeck.

The charts have only been tested with a stand-in service, so their accuracy with real AI companies is not yet confirmed. Upgrading from 2.0.0 is also not yet confirmed on a real PC.

- 新增“趋势图谱”：每次总结后，自动把其中的新闻和事件画成图。
- 时间趋势：用柱状图显示各平台每小时、每天或每月提到事件的次数，下面是事件时间线。
- 网络结构：显示事件、人物、机构、地点和话题之间的关系。点一个方框，可以查看说明、关系和来源平台。
- 每次总结后会多请求 AI 一次来生成图，并产生费用。内容发给写这次总结的同一家公司。
- 关闭软件后，图不会保留。

趋势图谱只用本机的替代服务测试过，接入真实的 AI 公司后是否准确还没有确认。从 2.0.0 升级也尚未在真机上确认。

## 2.0.0 · 2026-12-27

- Eleven more platforms: YouTube, WeChat, Qzone, Weibo, Xiaohongshu, Douyin, Bilibili, Zhihu, Threads, Reddit and LinkedIn.
- Easier sign-in: a new column can open the platform's sign-in page first, and the **⋮** menu has a **Sign in** item.
- AI assistant: ask one question, search the platforms you check in all workspaces, and get an overall answer plus a summary for each platform.
- Translate and explain: right-click a sentence to get a Chinese translation with its structure, grammar and vocabulary. You can save the result to your favorites.
- Connect your own API key for ChatGPT, Claude, DeepSeek, Gemini, Kimi, Qwen, Zhipu GLM or a custom service. Keys are encrypted on your computer, and nothing is sent to an AI company until you ask.
- Sign-in pages can no longer be saved as favorites, because their addresses may contain sign-in details.
- Columns, accounts and workspaces from 1.0.0 are kept.

The AI features have only been tested with a stand-in service. Real AI companies, signing in to the real platforms, video playback, installing, upgrading with the installer and uninstalling are not yet confirmed on a real PC.

- 新增 11 个平台：YouTube、微信、QQ 空间、微博、小红书、抖音、哔哩哔哩、知乎、Threads、Reddit、LinkedIn。
- 登录更方便：新增栏目时可以先打开登录页，“⋮”菜单中也有“登录”。
- AI 助手：输入一个问题，在所有工作空间中勾选的平台上搜索，得到综合结论和每个平台的小结。
- 翻译讲解：右键一句话，得到中文译文、句子结构、语法讲解、词语和表达，还可以存入收藏。
- 可以用自己的 API 密钥接入 ChatGPT、Claude、DeepSeek、Gemini、Kimi、通义千问、智谱 GLM 或自定义接口。密钥加密保存在本机，你点击之前不会向 AI 公司发送任何内容。
- 登录页不能再收藏，因为网址中可能有登录信息。
- 1.0.0 的栏目、账号和工作空间都会保留。

AI 功能只用本机的替代服务测试过。真实的 AI 公司、各平台的真实登录、视频播放、安装、用安装包升级和卸载尚未在真机上确认。

## 1.0.0 · 2026-12-26

First version.

- X, Facebook, Instagram, Truth Social and TikTok side by side, plus any `https` address as a column.
- Sign-ins are kept after a restart. Two accounts of one platform can be used at once, and each can be cleared separately.
- Three layouts, and workspaces that come back after a normal close or a crash.
- Favorites for pages, links and selected text, with tags, notes, search, CSV export and a recycle bin.
- Workspaces you cannot see are paused, and a crashed page can be reloaded without affecting the others.
- Chinese and English, light and dark themes, keyboard shortcuts, and an option to stay in the tray.
- Installer and portable version.

Signing in to the real platforms, video playback, installing and uninstalling are not yet confirmed on a real PC.

第一个版本。

- X、Facebook、Instagram、Truth Social、TikTok 并排显示，也可以把任意 `https` 网址新增为栏目。
- 重开后保持登录。同一平台的两个账号可以同时使用，也可以分别清除。
- 三种布局；工作空间在正常关闭或异常退出后都能恢复。
- 可以收藏网页、链接和选中的文字，支持标签、备注、搜索、导出 CSV 和回收站。
- 看不见的工作空间自动暂停；网页崩溃后可以重新加载，不影响其他网页。
- 中英文、浅色和深色主题、快捷键，以及关闭窗口后留在托盘的选项。
- 提供安装包和便携版。

真实平台的登录、视频播放、安装和卸载尚未在真机上确认。
