using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using OmniPilot.Assist.Guide;
using OmniPilot.Assist.Screen;
using OmniPilot.Assist.Search;
using OmniPilot.Assist.Solve;
using OmniPilot.Assist.Todos;
using OmniPilot.Assist.Translate;
using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Mocks;

namespace OmniPilot.Assist.Tests;

/// <summary>窗口只排版，不显示。会用到剪贴板，用完还原。</summary>
[Trait("Kind", "Ui")]
public class WindowTests
{
    private static string Shown(Panel p) => string.Join("\n", UiHost.All<RichTextBox>(p).Select(r => new System.Windows.Documents.TextRange(r.Document.ContentStart, r.Document.ContentEnd).Text));

    /// <summary>AT9-02。</summary>
    [Fact]
    public Task SearchShowsSourcesAndOpensThem() => UiHost.Run(new() { Codex = new() { Turns = [[Step.Say("明天有雨 [天气预报](https://example.com/a)，5 度 [气温](https://example.org/b)。")], [Step.Say("后天晴。")]] } }, async (b, a) =>
    {
        var restore = ClipText.Keep();
        try
        {
            var w = a.Window<SearchWindow>();
            w.Query.Text = "明天的天气";
            await w.AskAsync("明天的天气", true);
            await UiHost.Layout(w, 1080, 740);
            Assert.Contains("明天有雨 [1]，5 度 [2]。", Shown(w.Answers));
            Assert.Equal(["天气预报", "气温"], w.Sources.Items.Cast<SourceItem>().Select(s => s.Title));
            Assert.Contains("没有另外确认", w.SourceNote.Text); // 模拟接口没有单独报告引用
            UiHost.Click(UiHost.All<Button>(w.Sources).Last());
            await Until.True(() => b.Launcher.Opened.Contains("https://example.org/b"), "打开来源");
            UiHost.Click(w.Browser);
            await Until.True(() => b.Launcher.Opened.Any(u => u.StartsWith("https://www.bing.com/search?q=")), "用浏览器打开结果");
            Assert.Contains(Uri.EscapeDataString("明天的天气"), b.Launcher.Opened.Last());
            UiHost.Click(w.CopyButton);
            Assert.Equal("明天有雨 [1]，5 度 [2]。\n\n来源\n[1] 天气预报 https://example.com/a\n[2] 气温 https://example.org/b", ClipText.GetText());

            await w.AskAsync("后天呢", false);
            await UiHost.Layout(w, 1080, 740);
            Assert.Equal(1, b.Codex.Count("thread ")); // 同一个对话，对方记得上文
            Assert.Contains(UiHost.Words(w), s => s.StartsWith("没有来源"));
            // 追问没有来源时，上一条的来源还在，并写明是哪一条的；复制的仍然是最新的回答
            Assert.Equal(["天气预报", "气温"], w.Sources.Items.Cast<SourceItem>().Select(s => s.Title));
            Assert.StartsWith("这些是“明天的天气”的来源。", w.SourceNote.Text);
            UiHost.Click(w.CopyButton);
            Assert.Equal("后天晴。", ClipText.GetText());
            Assert.DoesNotContain("\"act\"", b.Codex.Log.First(l => l.StartsWith("thread ")));
        }
        finally { restore(); }
    });

    /// <summary>AT9-03 中不需要桌面的部分：两个方向、截图、说话。</summary>
    [Fact]
    public Task TranslatesTextPicturesAndSpeech() => UiHost.Run(new()
    {
        Realtime = true,
        Codex = new() { Turns = [[Step.Say("The weather is nice.")], [Step.Say("今天天气很好。")], [Step.Say("你好\n=====\nHello")], [Step.Say("Hello there")], [Step.Say("Good morning")]] },
    }, async (b, a) =>
    {
        var w = a.Window<TranslateWindow>();
        await w.RunAsync("今天天气很好。");
        Assert.Equal(("The weather is nice.", "中文 → 英文"), (w.Result.Text, w.Direction.Content));
        await w.RunAsync("The weather is nice.");
        Assert.Equal(("今天天气很好。", "英文 → 中文"), (w.Result.Text, w.Direction.Content));
        // 截图中是中文：先按译成中文读出原文，再换方向
        await w.ImageAsync([1, 2, 3]);
        Assert.Equal(("你好", "Hello there", "中文 → 英文"), (w.Original.Text, w.Result.Text, w.Direction.Content));
        Assert.False(w.BackButton.IsEnabled); // 不是从选中文字来的，不能写回

        File.AppendAllText(b.RtNotes, RealtimeProxy.Note("thread/realtime/sdp", new { threadId = "{thread}", sdp = "x" }) + "\n");
        var speech = w.SpeechAsync();
        await Until.True(() => a.Voice.State == VoiceState.Live, "语音连接");
        File.AppendAllText(b.RtNotes, RealtimeProxy.Note("thread/realtime/transcript/done", new { threadId = "{thread}", role = "user", text = "早上好" }) + "\n");
        await speech.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(("早上好", "Good morning"), (w.Original.Text, w.Result.Text));
        await Until.True(() => a.Voice.State != VoiceState.Live, "对话结束");
    });

    /// <summary>AT9-03：手工填写后，按钮和标题写的是实际的方向。</summary>
    [Fact]
    public Task TypedTextSetsTheDirection() => UiHost.Run(new()
    {
        Codex = new() { Turns = [[Step.Say("The weather is nice.")], [Step.Say("It is lovely today.")], [Step.Say("今天天气很好。")]] },
    }, async (b, a) =>
    {
        var w = a.Window<TranslateWindow>();
        (string, string, string) Now() => ((string)w.Direction.Content, w.LeftTitle.Text, w.RightTitle.Text);
        var (toEnglish, toChinese) = (("中文 → 英文", "原文（中文）", "译文（英文）"), ("英文 → 中文", "原文（英文）", "译文（中文）"));
        async Task Press(System.Windows.Controls.Primitives.ButtonBase x) { UiHost.Click(x); await Until.True(() => w.Direction.IsEnabled, "翻译"); }

        Assert.Equal(toChinese, Now());
        w.Original.Text = "今天天气很好";
        Assert.Equal(toEnglish, Now());
        await Press(w.Again);
        Assert.Equal(("The weather is nice.", toEnglish), (w.Result.Text, Now()));

        w.Original.Text = "The weather is nice today";
        Assert.Equal(toChinese, Now());
        await Press(w.Direction); // 用户自己换方向，原文还是英文时保留
        Assert.Equal(("It is lovely today.", toEnglish), (w.Result.Text, Now()));
        w.Original.Text = "The weather is nice today, right";
        Assert.Equal(toEnglish, Now());
        await Press(w.Again); // 模型仍然译成了中文，标题写实际的方向
        Assert.Equal(("今天天气很好。", toChinese), (w.Result.Text, Now()));
        w.Original.Text = "";
        w.Original.Text = "你好";
        Assert.Equal(toEnglish, Now());
    });

    private static bool Chinese(string s) => s.Any(c => c is >= '一' and <= '鿿');

    /// <summary>AT10-02：切换语言时，窗口中已经显示的提示也要换。</summary>
    [Fact]
    public Task ShownMessagesFollowTheLanguage() => UiHost.Run(new() { Codex = new() { Turns = [[Step.Say("=====")]] } }, async (b, a) =>
    {
        var (translate, todo, solve, shot) = (a.Window<TranslateWindow>(), a.Window<TodoWindow>(), a.Window<SolveWindow>(), new ShotWindow(a, Picture()));
        await translate.ImageAsync([1, 2, 3]);
        Assert.Equal("截图中没有找到文字。", translate.From.Text);
        todo.Drafts.Add(new() { Text = "x", Due = "soon" });
        Assert.False(todo.SaveDrafts());
        solve.Take(new(null, b.Core.Text["screen.no_selection"] is var s && s == "screen.no_selection" ? b.Core.Text["assist.screen.no_selection"] : s));
        Assert.True(Chinese(solve.EntryNote.Text));

        b.Core.Settings.Set(SettingKeys.Language, "en");
        Assert.True(true);
        foreach (var w in new Window[] { translate, todo, solve, shot })
        {
            await UiHost.Layout(w);
            Assert.DoesNotContain(UiHost.Words(w), Chinese);
            Assert.DoesNotContain(UiHost.All<TextBox>(w).Select(x => x.Tag as string ?? ""), Chinese);
        }
        Assert.Equal("No text was found in the screenshot.", translate.From.Text);
        Assert.StartsWith("Couldn't read the time “soon”.", todo.Note.Text);
        Assert.StartsWith("No text is selected.", solve.EntryNote.Text);
        Assert.Equal("Ask about a screenshot", shot.Title);
        shot.Close();
    });

    /// <summary>AT10-02：窗口中已经有内容时切换深浅色，打开着的、关上再打开的和新建的窗口都用新颜色。</summary>
    [Theory]
    [InlineData("light", "dark")]
    [InlineData("dark", "light")]
    public Task ShownStatesFollowTheTheme(string from, string to) => UiHost.Run(new() { Realtime = true, Codex = new() { Turns = [[Step.Say(ExportTests.Answer)], [Step.Hang]] } }, async (b, a) =>
    {
        var (solve, todo, voice) = (a.Window<SolveWindow>(), a.Window<TodoWindow>(), a.Window<VoiceWindow>());
        solve.Question.Text = "4x = 3，求 x";
        var p = solve.Submit();
        await Until.True(() => p.Turns.Count == 1 && p.Turns[0].Ended, "解答");
        solve.Question.Text = "5x = 3，求 x";
        solve.Submit();
        a.Todos.Store.Add(new("带书", null, TodoBy.Me));
        a.Todos.Store.Add(new("订会议室", null, TodoBy.Me) { State = TodoState.Done });
        a.Todos.Store.Add(new("写初稿", null, TodoBy.Strong) { State = TodoState.Failed });
        File.AppendAllText(b.RtNotes, RealtimeProxy.Note("thread/realtime/sdp", new { threadId = "{thread}", sdp = "x" }) + "\n");
        a.Voice.StartConversation();
        await Until.True(() => a.Voice.State == VoiceState.Live, "语音连接");
        File.AppendAllText(b.RtNotes, RealtimeProxy.Note("thread/realtime/transcript/done", new { threadId = "{thread}", role = "user", text = "音量调到 30%" }) + "\n");
        await Until.True(() => a.Voice.Lines.Count > 0, "对话");
        solve.Redraw();
        todo.Redraw();
        voice.Flush();

        async Task Check(ThemeName now, SolveWindow s, TodoWindow t, VoiceWindow? v)
        {
            foreach (var w in new Window?[] { s, t, v }.OfType<Window>())
            {
                await UiHost.Layout(w, 1080, 740);
                Assert.Empty(ThemeCheck.Stale(w, now, out var n));
                Assert.True(n > 20, $"{w.GetType().Name} 只检查了 {n} 处");
            }
            void Has(Window w, string text, string key) => Assert.Contains(UiHost.All<TextBlock>(w).Where(x => x.Text == text), x => ThemeCheck.Is(x, key, now));
            Has(s, "已完成", ThemeKeys.Success);
            Has(t, "已完成", ThemeKeys.Success);
            Has(t, "没有完成", ThemeKeys.TextMuted);
        }
        async Task Switch(string theme) { b.Core.Settings.Set(SettingKeys.Theme, theme); await UiHost.Pump(); }
        static ThemeName Name(string s) => s == "dark" ? ThemeName.Dark : ThemeName.Light;

        await Check(Name(from), solve, todo, voice);
        // 放在屏幕外真的显示，这样关闭和再次打开走的是产品自己的路
        Window[] all = [solve, todo, voice];
        void Open() { foreach (var w in all) { (w.WindowStartupLocation, w.Left, w.Top, w.ShowActivated, w.ShowInTaskbar) = (WindowStartupLocation.Manual, -30000, -30000, false, false); w.Show(); } }
        Open();
        await Switch(to);
        await Check(Name(to), solve, todo, voice);
        foreach (var w in all) w.Close();
        Assert.All(all, w => Assert.False(w.IsVisible));
        Open();
        await Check(Name(to), solve, todo, voice);
        // 关着的时候切换，再打开
        foreach (var w in all) w.Close();
        await Switch(from);
        Open();
        await Check(Name(from), solve, todo, voice);
        await Switch(to);
        var (solve2, todo2) = (new SolveWindow(a), new TodoWindow(a));
        await Check(Name(to), solve2, todo2, null);
        solve2.Close();
        todo2.Close();
        a.Voice.EndConversation();
        await a.Voice.Settled();
    }, theme: from);

    /// <summary>用辅助功能选择语音方式，和用鼠标点结果一样。</summary>
    [Fact]
    public Task VoiceModeCanBeChosenByAssistiveTools() => UiHost.Run(null, async (b, a) =>
    {
        var w = a.Window<VoiceWindow>();
        await UiHost.Layout(w);
        async Task Select(RadioButton r, bool hold)
        {
            ((System.Windows.Automation.Provider.ISelectionItemProvider)System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(r).GetPattern(System.Windows.Automation.Peers.PatternInterface.SelectionItem)).Select();
            await a.Voice.Settled();
            w.Flush();
            Assert.Equal((hold, hold, !hold), (a.Voice.HoldMode, w.HoldMode.IsChecked == true, w.TalkMode.IsChecked == true));
        }
        await Select(w.HoldMode, true);
        await Select(w.TalkMode, false);
    });

    /// <summary>AT9-04：答案、追问、复制和保存；不能保存时说明原因，答案还在。</summary>
    [Fact]
    public Task SolvesAndExports() => UiHost.Run(new() { Codex = new() { Turns = [[Step.Say(ExportTests.Answer)], [Step.Say("因为 3 < 4。")]] } }, async (b, a) =>
    {
        var restore = ClipText.Keep();
        try
        {
            var w = a.Window<SolveWindow>();
            w.Take(new(new Material("4x = 3，求 x")));
            w.Question.Text += "，写出步骤";
            var p = w.Submit();
            await Until.True(() => p.Id > 0, "解答");
            w.More.Text = "为什么小于 1？";
            await UiHost.Pump();
            w.Redraw();
            await UiHost.Layout(w, 1120, 800);
            var text = Shown(w.Answers);
            foreach (var s in new[] { "x = 3/4", "化简得 x² × √2 ≤ 3", "相等" }) Assert.Contains(s, text);
            Assert.DoesNotContain("**", text);
            UiHost.Click(w.CopyButton);
            Assert.Contains("| 代入 | 3/4 |", ClipText.GetText());
            UiHost.Click(w.Send);
            await Until.True(() => p.Turns.Count == 2 && p.Turns[1].Ended, "追问");
            Assert.Equal(1, b.Codex.Count("thread "));

            var dir = Environment.GetEnvironmentVariable("OMNIPILOT_UI_SHOTS") is { Length: > 0 } d ? d : b.Dir;
            Directory.CreateDirectory(dir);
            string md = Path.Combine(dir, "answer.md"), docx = Path.Combine(dir, "answer.docx");
            Assert.True(w.Save(md) && w.Save(docx));
            Assert.Contains("因为 3 < 4。", File.ReadAllText(md));
            Assert.Contains("4x = 3，求 x，写出步骤", File.ReadAllText(md));

            var busy = Path.Combine(b.Dir, "busy.docx");
            File.WriteAllText(busy, "x");
            using (File.Open(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.False(w.Save(busy));
            Assert.Contains("正被其他软件使用", w.Status.Text);
            var only = Path.Combine(b.Dir, "readonly.md");
            File.WriteAllText(only, "x");
            File.SetAttributes(only, FileAttributes.ReadOnly);
            Assert.False(w.Save(only));
            Assert.Contains("没有写入权限", w.Status.Text);
            File.SetAttributes(only, FileAttributes.Normal);
            Assert.False(w.Save(Path.Combine(b.Dir, "没有这个文件夹", "a.md")));
            Assert.Contains("位置不存在", w.Status.Text);
            Assert.Contains("x = 3/4", p.Turns[0].Answer);
            Assert.Contains(b.Notices.Shown, n => n.Title.StartsWith("解答完成"));
        }
        finally { restore(); }
    });

    /// <summary>AT9-05：保存前可以修改，放弃时什么都不留。</summary>
    [Fact]
    public Task TodoDraftsCanBeEditedOrDiscarded()
    {
        const string plan = """{"items":[{"text":"确认地点","due":"2026-01-08T09:00","who":"me"},{"text":"带书","due":null,"who":"me"}]}""";
        return UiHost.Run(new() { Codex = new() { Turns = [[Step.Say(plan)], [Step.Say(plan)]] } }, async (b, a) =>
        {
            var w = a.Window<TodoWindow>();
            await w.PlanAsync("周五办读书会，周四提醒我确认地点，还要带书");
            await UiHost.Layout(w, 980, 720);
            Assert.Contains("整理出 2 项，请检查后保存。", UiHost.Words(w));
            UiHost.Click(UiHost.Button(w, "放弃"));
            Assert.Empty(a.Todos.Store.All);
            Assert.Empty(w.Drafts);

            await w.PlanAsync("周五办读书会，周四提醒我确认地点，还要带书");
            await UiHost.Layout(w, 980, 720);
            var boxes = UiHost.All<TextBox>(w.Items).ToList();
            boxes[0].Text = "确认地点和人数";
            boxes[1].Text = "周四晚上";
            Assert.False(w.SaveDrafts());
            Assert.Contains("周四晚上", w.Note.Text);
            Assert.Empty(a.Todos.Store.All);
            boxes[1].Text = "2099-01-08 19:00";
            UiHost.Click(UiHost.Button(w, "保存"));
            await UiHost.Layout(w, 980, 720);
            Assert.Equal(["确认地点和人数", "带书"], a.Todos.Store.All.Select(t => t.Text));
            Assert.Equal("2099-01-08 19:00", a.Todos.Show(a.Todos.Store.All[0].Remind));
            UiHost.Click(UiHost.All<Button>(w.List).First(x => x.Content as string == "完成"));
            Assert.Contains(a.Todos.Store.All, t => t.State == TodoState.Done);
        });
    }

    /// <summary>AT8-03：真实的窗口、控制器和两种连接，只有麦克风、网络和 Codex 是替身。</summary>
    [Fact]
    public async Task BlockedVoiceOffersAChoice()
    {
        var http = new FakeHttp();
        var page = new FakePage();
        await UiHost.Run(new() { Keys = ["openai"], Codex = new() { Missing = ["thread/realtime/start"] } }, async (b, a) =>
        {
            var w = a.Window<VoiceWindow>();
            a.Voice.StartConversation();
            await Until.True(() => a.Voice.State == VoiceState.Blocked, "说明原因");
            w.Flush();
            await UiHost.Layout(w);
            var words = UiHost.Words(w);
            Assert.Contains(words, s => s.Contains("没有实时语音功能"));
            Assert.Contains(words, s => s.Contains("$0.05") && s.Contains("$1.00") && s.Contains("$5.00"));
            Assert.Contains(b.Notices.Shown, n => n.Title == "现在不能使用语音");
            UiHost.Shot(w, "voice-blocked-zh-light");
            await Task.Delay(300);
            Assert.Empty(http.Requests);

            UiHost.Click(UiHost.Button(w, "只用文字"));
            await Until.True(() => a.Voice.Problem is null, "只用文字");
            Assert.Equal(TaskState.Completed, (await (await b.Engine.Tasks.SubmitAsync(new("音量调到 30%")))!.Completion).Status);
            Assert.Empty(http.Requests);
            Assert.Empty(b.Api.Requests);

            a.Voice.StartConversation();
            await Until.True(() => a.Voice.State == VoiceState.Blocked, "再次询问");
            w.Flush();
            await UiHost.Layout(w);
            UiHost.Click(w.ApiButton);
            await Until.True(() => a.Voice.State == VoiceState.Live, "API 语音");
            Assert.Single(http.Requests);
            void Event(object o) => page.Raise(new("event") { Id = page.Id, Data = JsonSerializer.Serialize(o) });
            Event(new { type = "session.input_transcript.delta", delta = "音量调到 55%" });
            await Until.True(() => b.Volume.Level == 55, "语音指令");
            await Until.True(() => page.Sent.Any(s => s.Contains("session.commentary.append")), "说出结果");
            a.Voice.EndConversation();
            await a.Voice.Settled();
            Assert.InRange(b.Core.History.Search("语音对话").Single().Usd, 0.0124, 0.0126);
        }, new() { Page = page, Http = http, Hotkeys = false });
    }

    /// <summary>AT8-01：用真实快捷键按住说话由桌面测试检查；这里检查窗口上的按钮。入口都在主界面登记。</summary>
    [Fact]
    public Task EntriesAreRegistered() => UiHost.Run(null, (b, a) =>
    {
        Assert.Equal(["bar.voice", "bar.shot", "bar.guide", "search", "translate", "solve", "todo"], b.Core.Ui.Entries.Where(e => e.TextKey.StartsWith("assist.")).OrderBy(e => e.Order).Select(e => e.Id));
        Assert.All(b.Core.Ui.Entries.Where(e => e.TextKey.StartsWith("assist.")), e => System.Windows.Media.Geometry.Parse(e.Icon));
        Assert.Same(a.Voice, b.Engine.Voice);
        return Task.CompletedTask;
    });

    /// <summary>每个窗口的画面，供人检查：没有空白、没有漏翻译的文字、固定的文字没有被截断。</summary>
    [Theory]
    [InlineData("light", "zh")]
    [InlineData("dark", "en")]
    public Task RendersEveryWindow(string theme, string language)
    {
        bool en = language == "en";
        var page = new FakePage();
        var plan = en ? """{"items":[{"text":"Confirm the venue","due":"2099-01-08T09:00","who":"me"},{"text":"Write the agenda","due":null,"who":"ai"}]}"""
            : """{"items":[{"text":"确认读书会地点","due":"2099-01-08T09:00","who":"me"},{"text":"写读书会方案","due":null,"who":"ai"}]}""";
        return UiHost.Run(new()
        {
            Realtime = true,
            Codex = new() { Turns = [[Step.Say(en ? "Rain tomorrow [Forecast](https://example.com/a)." : "明天有雨 [天气预报](https://example.com/a)。")], [Step.Say(en ? "今天天气很好。" : "The weather is nice today.")],
                [Step.Say(en ? "## Answer\n**x = 3/4**\n\n1. Divide by 4\n2. Check\n\n| Step | Result |\n|---|---|\n| Check | 3 |" : ExportTests.Answer)], [Step.Say(plan)], [Step.Say(en ? "Hello! How can I help?" : "你好，需要我做什么？")]] },
        }, async (b, a) =>
        {
            async Task Look(Window w, string name, double width = 0, double height = 0)
            {
                await UiHost.Layout(w, width, height);
                Assert.InRange(UiHost.Shot(w, $"{name}-{language}-{theme}"), 40, int.MaxValue);
                UiHost.CheckReadable(w);
                if (en) Assert.DoesNotContain(UiHost.All<TextBlock>(w).Where(t => t.TemplatedParent is not TextBox).Select(t => t.Text), s => s.Any(c => c is >= '一' and <= '鿿'));
                foreach (var x in UiHost.All<Button>(w).Where(x => x.Content is string))
                {
                    var need = new TextBlock { Text = (string)x.Content, FontSize = x.FontSize, FontFamily = x.FontFamily, FontWeight = x.FontWeight };
                    need.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(need.DesiredSize.Width <= x.ActualWidth + 0.5, $"{name}：“{x.Content}”需要 {need.DesiredSize.Width:0}，只有 {x.ActualWidth:0}");
                }
            }

            var search = a.Window<SearchWindow>();
            search.Query.Text = en ? "Weather tomorrow" : "明天的天气";
            await search.AskAsync(search.Query.Text, true);
            await Look(search, "search", 1080, 740);
            var translate = a.Window<TranslateWindow>();
            await translate.RunAsync(en ? "The weather is nice today." : "今天天气很好。");
            await Look(translate, "translate", 860, 540);

            var solve = a.Window<SolveWindow>();
            await Look(solve, "solve-new", 1120, 800);
            solve.Question.Text = en ? "4x = 3, find x" : "4x = 3，求 x";
            var p = solve.Submit();
            await Until.True(() => p.Id > 0, "解答");
            solve.Redraw();
            await Look(solve, "solve", 1120, 800);

            var todo = a.Window<TodoWindow>();
            await todo.PlanAsync("x");
            a.Todos.Store.Add(new(en ? "Bring the books" : "带书", new DateTimeOffset(2099, 1, 7, 9, 0, 0, TimeSpan.Zero), TodoBy.Me));
            a.Todos.Store.Add(new(en ? "Book a room" : "订会议室", null, TodoBy.Me) { State = TodoState.Done });
            a.Todos.Store.Add(new(en ? "Draft the plan" : "写初稿", null, TodoBy.Strong) { State = TodoState.Failed });
            todo.Redraw();
            await Look(todo, "todo", 980, 720);

            File.AppendAllText(b.RtNotes, RealtimeProxy.Note("thread/realtime/sdp", new { threadId = "{thread}", sdp = "x" }) + "\n");
            var voice = a.Window<VoiceWindow>();
            a.Voice.StartConversation();
            await Until.True(() => a.Voice.State == VoiceState.Live, "语音连接");
            File.AppendAllText(b.RtNotes, RealtimeProxy.Note("thread/realtime/transcript/done", new { threadId = "{thread}", role = "user", text = en ? "Set volume to 30%" : "音量调到 30%" }) + "\n");
            await Until.True(() => a.Voice.Lines.Any(l => l.Who == "me"), "回答");
            page.Raise(new("level") { Level = 0.6 });
            await a.Voice.Settled();
            voice.Flush();
            await Look(voice, "voice");
            a.Voice.SetHoldMode(true);
            await a.Voice.Settled();
            voice.Flush();
            await Look(voice, "voice-hold");
            a.Voice.EndConversation();

            var guide = new GuideWindow(a.Guide);
            await Look(guide, "guide", 760);
            guide.Close();
            var shot = new ShotWindow(a, Picture());
            await Look(shot, "shot");
            shot.Close();
        }, new() { Page = page, Hotkeys = false }, theme, language);
    }

    private static byte[] Picture()
    {
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(320, 180, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        var v = new System.Windows.Media.DrawingVisual();
        using (var dc = v.RenderOpen()) dc.DrawRectangle(System.Windows.Media.Brushes.SteelBlue, null, new(0, 0, 320, 180));
        bmp.Render(v);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(bmp) } };
        using var ms = new MemoryStream();
        png.Save(ms);
        return ms.ToArray();
    }
}
