# 测试

在 `OmniDeck` 文件夹中运行。测试只用本机测试页（`*.omnideck.test`）和临时数据文件夹，不碰正式数据。

| 目的 | 命令 |
| --- | --- |
| 全部自动测试 | `dotnet test OmniDeck.sln -c Release --filter TestCategory!=Input` |
| 真实鼠标和键盘测试 | `dotnet test OmniDeck.sln -c Release --filter TestCategory=Input` |

- 全部自动测试约需 5 分钟。编译后可以加 `--no-build` 按文件夹分组，几组同时运行，例如 `--filter "TestCategory!=Input&FullyQualifiedName~Tests.Library."`。`SettingsTests` 不要与其他组同时运行：其中有的测试使用全电脑唯一的快捷键 Ctrl+Shift+M，会被别的测试抢走。同时运行的组不要超过 8 个，`Tests.Columns.DeckTests` 和 `AccessibilityTests` 最好也单独运行：电脑太忙时，清除账号的测试和逐个读取控件名称的测试可能超时。
- “问一问”和“翻译讲解”的测试在 `Tests.Assistant.`。它们用程序内的替代服务回答，不联网，也不需要密钥。替代平台的内容只在网页真正绘制时才载入，用来验证后台工作空间也能读到完整内容。
- “微信公众号”的测试是 `ArticleRuleTests`（不开窗口）和 `ArticleSearchTests`。它们用本机替代页代替搜狗，包括有文章、没有结果、验证码、空白页，以及手动搜索后点“继续”。测试从不打开真实的搜狗，也不处理真实验证码。其他测试默认关闭“搜索时自动新增微信公众号”。
- “趋势图谱”的测试在 `Tests.Trends.`。`TrendRuleTests` 不开窗口，检查 AI 回答的读取、按时间计数、影响力、分组和三种布局的节点位置；`TrendsTests` 在完整软件中检查从总结到出图的过程，以及两张图各自的独立窗口。每次总结之后都会多一个生成图表的请求，`AssistantTests` 中的 `Requests` 不包括它。
- 微信停靠的测试在 `Tests.WeChat.`。它们从不碰真实的微信：测试程序启动时就把“查找微信窗口”换成只认替身。替身是另一个进程中的绿色窗口（`WeChat/StandIn.cs`），能按测试的要求变宽、变窄、改变最小宽度、隐藏、关闭、停止响应。`WeChatRuleTests` 不开窗口；`WeChatDockTests` 检查对齐、跟随、宽度、托盘、无响应、强行结束后恢复、同一个微信的其他窗口不会被停靠，以及搜索后的提示；`WeChatToolTests` 检查微信区上方的按钮、没有网址的收藏和“新增栏目”。名称以 `Order_` 和 `Dialogs_` 开头的两项检查所有窗口的前后顺序，分组运行时要放在最后单独运行。
- `WeChatInputTests` 用真实鼠标检查标题栏和任务栏切换（24 次和 20 次）、拖动分隔条、拖动替身自己的边框。每次点击前先确认那里是测试自己的窗口，否则不点击并跳过：`--filter "TestCategory=Input&FullyQualifiedName~WeChatInputTests"`。
- 设置环境变量 `OMNIDECK_IDLE_SECONDS`（例如 `180`）后，这段时间内有人用过电脑时，`InputTests` 和 `WeChatInputTests` 会跳过。
- 鼠标键盘测试会移动鼠标并输入文字，运行时不要操作电脑。桌面锁定或其他程序占着前台时会跳过。被跳过的可以按名称单独再运行。其中一项需要中文输入法处于中文状态，否则跳过。
- 按住按钮的测试（`HoldInputTests`）用真实鼠标按住 5、100、700 毫秒，每个按钮各 10 次，其中一半同时按着方向键，约需 3 分钟：`--filter "TestCategory=Input&FullyQualifiedName~HoldInputTests"`。加 `--logger "console;verbosity=detailed"` 可以看到每个按钮的有效次数。
- 远程桌面的键盘有时会卡住一个方向键，电脑会一直收到这个键。这时网页会自己滚动，焦点会自己移动。在远程端按一下该键就会恢复。
- 文字颜色的测试（`DrawnTextTests`）抓取窗口实际显示的画面，窗口被遮住也可以，但需要登录后的桌面。加 `--logger "console;verbosity=detailed"` 可以看到每段文字的对比度。
- 打开 16 个平台（不含“微信公众号”）的首页、登录页和搜索页的测试（`TestCategory=Live`）默认跳过，环境变量 `OMNIDECK_LIVE=1` 时才运行。它不登录。`OMNIDECK_LIVE_PART` 设为 `0` 到 `3` 时只运行其中一组，四组可以同时运行。未登录时 Facebook 搜索返回 404、知乎搜索返回 403，测试把这两种回答算作正常。
- 环境变量 `OMNIDECK_SHOTS` 指定一个文件夹时，测试把界面截图保存在那里。

## 测试版（手动检查用）

`OmniDeck.Tests.exe` 可以用测试页打开完整的软件。编译后它在 `tests/OmniDeck.Tests/bin/Release/net10.0-windows`。

    OmniDeck.Tests.exe --host <数据文件夹> open [测试页文件夹]

- 新的数据文件夹先有两列测试页。之后与正式软件相同，数据保存在所给的文件夹。
- `https://a.omnideck.test/` 到 `https://f.omnideck.test/` 是六个互不相同的网站，内容都来自测试页文件夹。不写时用 `OmniDeck.Tests/Columns/site`。
- `https://missing.omnideck.test/` 总是返回 404 和网站自己的网页。
- 测试版也找不到真实的微信，微信区只会显示说明。停靠真实微信要用正式软件，由使用者验收。

## 长时间运行

    OmniDeck.Tests.exe --host <空文件夹> long 120

五列网页运行 120 分钟，内存记录在 `memory.csv`。最后一行是结论，退出码 0 表示通过。

`memory.csv` 中 `private_mb` 是总和，后面按进程分列：`app_mb` 主进程，`browser_mb` 浏览器进程，`gpu_mb` GPU 进程，`helpers_mb` 网络、存储等辅助进程，`web1_mb` 到 `web5_mb` 是第 1 到 5 列的网页进程。

测试网页 `long.html` 每秒增加一条内容，每 10 秒增加一张图片，只保留最新的 100 条。图片是同一文件夹中的 `p0.jpg` 到 `p39.jpg`（用脚本画的色块），每次的网址都不同。结束前会核对每一列的图片都已加载，否则判为 FAIL。

图片不要改回 `data:` 网址。旧网页这样做时，WebView2 的网页进程会保留每个网址的全部内容，约 480 张（80 分钟）后才不再增加。因此 OmniDeck 和不含 OmniDeck 代码、只有五个 WebView2 的对照程序都是 108.3%（上限 110%），测到的是 `data:` 网址，不是软件。

正式软件也可以用别的数据文件夹启动：先把环境变量 `OMNIDECK_DATA_DIR` 设为该文件夹。
