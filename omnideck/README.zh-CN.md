# OmniDeck

[English](README.md) · [使用手册](docs/manual.zh-CN.md) · [更新记录](CHANGELOG.md)

一个 Windows 桌面软件：把多个社交平台的官方网页并排放在一个窗口中，按工作空间保存布局，并把重要内容收藏到本机。接入自己的 AI 接口后，还可以总结各平台对一个问题的说法，以及翻译句子并讲解语法。

![各平台并排显示，未登录](screenshots/main.png)

## 功能

- **16 个平台**：X、Facebook、Instagram、Truth Social、TikTok、YouTube、微信、QQ 空间、微博、小红书、抖音、哔哩哔哩、知乎、Threads、Reddit、LinkedIn，也可以用任意 `https` 网址。
- **栏目**：每一列都可以排序、调宽、最大化、缩放和静音。
- **多账号**：同一平台的两个账号可以并排使用，登录互不影响，也可以单独清除。
- **三种布局**：多列、主次、四宫格，切换时网页不重新加载。
- **工作空间**：各自保存栏目、宽度、缩放和账号，正常关闭或异常退出后都能恢复。不同工作空间可以在不同窗口中同时打开。
- **收藏**：保存网页、链接或选中的文字，可以加标签和备注。支持中英文搜索、导出 CSV，删除后能从回收站恢复。
- **提问总结**（可选的 AI 功能）：输入一个问题，在所有工作空间中勾选的平台上搜索，得到综合结论和每个平台的小结。
- **翻译讲解**（可选的 AI 功能）：右键一句话，得到中文译文、句子结构、语法讲解、词语和表达。
- **节省资源**：看不见的工作空间自动暂停。一个网页崩溃时，其他网页继续运行。
- **中文和英文，浅色和深色。**

AI 功能使用你自己的 API 密钥，可以接入 ChatGPT、Claude、DeepSeek、Gemini、Kimi、通义千问、智谱 GLM，或兼容 OpenAI 格式的自定义接口。费用由你的 API 账号承担。

| 提问总结 | 翻译讲解 |
|---|---|
| ![AI 助手列出所有工作空间的栏目](screenshots/ask-zh.png) | ![一个英文句子的中文译文、句子结构、语法讲解和词语](screenshots/translate.png) |

*“翻译讲解”图中的回答来自测试用的替代服务，是示例文字，不是真实 AI 公司的回答。*

| 四宫格 | 收藏 |
|---|---|
| ![用测试网页显示的四宫格布局](screenshots/layout-zh.png) | ![用测试内容显示的收藏栏](screenshots/favorites-zh.png) |

## 系统要求

- 64 位 Windows 10 或 11
- [Microsoft Edge WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/consumer/)：Windows 11 自带，大多数 Windows 10 电脑也已安装
- 已包含 .NET，不需要另外安装
- 内存：五个简单的测试网页连续打开 2 小时，平均占用约 490 MB；真实平台的网页可能更多

## 下载

从 [2.0.0 发布页](https://github.com/lofophil/software/releases/tag/omnideck-v2.0.0)下载：

- `OmniDeck-2.0.0-setup.exe`：安装包
- `OmniDeck-2.0.0-win-x64-portable.zip`：便携版，数据保存在程序旁边
- `SHA256SUMS.txt`：校验值

安装包没有数字签名，Windows 可能提示“未知发布者”。运行前请先[核对下载的文件](docs/manual.zh-CN.md#核对下载的文件)。

## 尚未在真机上确认

测试在 64 位 Windows Server 2022 上进行，只用了测试网页和未登录的公开页面；AI 功能只用本机的替代服务测试。以下内容还没有确认：

- Windows 10 和 11
- 各平台的真实登录和视频播放
- 各家真实的 AI 公司：能否连接，回答的质量、速度和费用
- 登录后，AI 助手能从各平台读到多少内容
- 安装、覆盖安装和卸载
- 三块屏幕同时使用，以及通过远程桌面使用
- 用 `Ctrl`+滚轮缩放、托盘图标和它的菜单，以及拖动栏目时标出插入位置的竖线

## 已知问题

- “用 Google 登录”在内嵌网页中可能被 Google 拒绝。请用平台自己的密码登录，或在外部浏览器打开。
- 没有登录时，AI 助手可能把登录页或“找不到网页”也算作已总结。请先登录。
- 微信、QQ 空间和自定义网址只能总结，不能搜索。
- 栏目多时，“搜索”和“总结”按钮在面板下方，要向下滚动才能看到。

## 隐私

OmniDeck 不收集平台密码，不自动滚动、点击或发帖，不拦截广告，也不改动平台网页。

AI 接口默认没有设置。设置后，只在你点击时，把问题、所勾选栏目中的文字或所选的句子发给你选的公司。API 密钥由 Windows 加密后保存在本机。有的平台可能限制用程序读取网页内容，请自行查看平台的条款。

网页保留了微软的 SmartScreen 检查，部分网址会发送给微软。网页组件 WebView2 也会向微软发送必要的诊断数据。

## 从源代码编译

需要 .NET SDK 10.0.405。在源代码文件夹中运行：

```powershell
dotnet build OmniDeck.sln -c Release
dotnet test OmniDeck.sln -c Release --no-build --filter "TestCategory!=Input"
dotnet publish src/OmniDeck.App/OmniDeck.App.csproj -c Release -r win-x64 --self-contained true -p:PortableMarker=true -o out/x64
```

上面的测试命令不包括需要真实鼠标和键盘的测试，运行方法见 `tests/README.md`。安装包脚本是 `installer/OmniDeck.iss`，使用 Inno Setup 编译。

## 许可

OmniDeck 自己的代码使用 MIT 许可。第三方组件保留各自的许可，见随软件提供的 `THIRD-PARTY-NOTICES.txt` 和 `licenses` 文件夹。

OmniDeck 与所显示的平台和可以接入的 AI 公司没有关联，它们的名称和标志归各自所有者所有。
