using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Engine.Sources;
using OmniPilot.Mocks;
using OmniPilot.UI;

namespace OmniPilot.Engine.Tests;

/// <summary>所有界面测试共用一个 Application 和界面线程。窗口只排版，不显示。</summary>
internal static class UiHost
{
    private static readonly Lazy<Application> App = new(() =>
    {
        var ready = new TaskCompletionSource<Application>();
        var t = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Dispatcher.BeginInvoke(() => ready.SetResult(app));
            app.Run();
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return ready.Task.Result;
    });

    public const string Hotkey = "ctrl+alt+shift+f11";

    public static async Task Run(Setup? setup, Func<Bench, UiServices, Task> test, string theme = "light", string language = "zh")
    {
        await using var b = new Bench(setup);
        b.Core.Settings.Set(SettingKeys.Theme, theme);
        b.Core.Settings.Set(SettingKeys.Language, language);
        b.Core.Settings.Set(UiServices.HotkeySetting, Hotkey);
        var app = App.Value;
        await app.Dispatcher.InvokeAsync(async () =>
        {
            var ui = new UiServices(b.Engine);
            try { await test(b, ui); }
            finally { ui.Dispose(); app.Resources.MergedDictionaries.Clear(); }
        }).Task.Unwrap();
    }

    /// <summary>带格式的正文中看得到的文字。</summary>
    public static string Plain(RichTextBox box) => new System.Windows.Documents.TextRange(box.Document.ContentStart, box.Document.ContentEnd).Text.Trim();

    /// <summary>等绑定和排队的更新完成。</summary>
    public static async Task Pump() { for (int i = 0; i < 3; i++) await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }

    public static async Task Layout(Window w, double width = 0, double height = 0)
    {
        var root = (FrameworkElement)w.Content;
        for (int i = 0; i < 2; i++)
        {
            await Pump();
            root.Measure(new(width > 0 ? width : w.Width, height > 0 ? height : double.PositiveInfinity));
            root.Arrange(new(0, 0, width > 0 ? width : w.Width, height > 0 ? height : root.DesiredSize.Height));
            root.UpdateLayout();
        }
    }

    /// <summary>设置了 OMNIPILOT_UI_SHOTS 时把画面存到那个文件夹，供人检查。返回不同颜色的数量，全空的画面只有一种。</summary>
    public static int Shot(Window w, string name)
    {
        var root = (FrameworkElement)w.Content;
        const double scale = 1.25;
        var size = new Size(root.RenderSize.Width + root.Margin.Left + root.Margin.Right, root.RenderSize.Height + root.Margin.Top + root.Margin.Bottom);
        int pw = (int)(size.Width * scale), ph = (int)(size.Height * scale);
        var bmp = new RenderTargetBitmap(pw, ph, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen()) dc.DrawRectangle(w.Background == Brushes.Transparent ? Brushes.Gray : w.Background, null, new(size));
        bmp.Render(back);
        bmp.Render(root);
        if (Environment.GetEnvironmentVariable("OMNIPILOT_UI_SHOTS") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
            using var f = File.Create(Path.Combine(dir, name + ".png"));
            png.Save(f);
        }
        var px = new int[pw * ph];
        bmp.CopyPixels(px, pw * 4, 0);
        return px.Distinct().Count();
    }

    public static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is Window w) root = (DependencyObject)w.Content; // 没有显示的窗口还没有自己的视觉树
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is UIElement { Visibility: not Visibility.Visible }) continue;
            if (c is T t) yield return t;
            foreach (var x in All<T>(c)) yield return x;
        }
    }

    /// <summary>读屏软件读到的列表条目名称。</summary>
    public static List<string> ItemNames(Window w)
    {
        var names = new List<string>();
        void Walk(System.Windows.Automation.Peers.AutomationPeer p) { foreach (var c in p.GetChildren() ?? []) { names.Add(c.GetName()); Walk(c); } }
        foreach (var c in All<ItemsControl>(w)) if (System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(c) is { } p) Walk(p);
        return names;
    }

    /// <summary>条目名称不能是内部数据；空白输入框的提示要全部看得到。</summary>
    public static void CheckReadable(Window w)
    {
        Assert.DoesNotContain(ItemNames(w), n => n.Contains(" { ") || n.Contains("OmniPilot.") || n.Contains("System."));
        foreach (var box in All<TextBox>(w).Where(b => b.Text.Length == 0 && b.Tag is string { Length: > 0 }))
        {
            var hint = All<TextBlock>(box).First(t => t.Name == "hint");
            Assert.Equal(box.Tag, hint.Text);
            var need = new TextBlock { Text = hint.Text, FontSize = hint.FontSize, FontFamily = hint.FontFamily, TextWrapping = hint.TextWrapping, Padding = hint.Padding };
            need.Measure(new(hint.TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : hint.ActualWidth, double.PositiveInfinity));
            Assert.True(need.DesiredSize.Width <= hint.ActualWidth + 0.5 && need.DesiredSize.Height <= hint.ActualHeight + 0.5, $"提示“{hint.Text}”需要 {need.DesiredSize}，只有 {hint.RenderSize}");
        }
    }

    public static List<string> Words(Window w) => [.. All<TextBlock>((DependencyObject)w.Content).Select(t => t.Text).Where(t => t.Length > 0)];
    public static Button Button(Window w, string text) => All<Button>((DependencyObject)w.Content).First(b => b.Content as string == text || b.Tag as string == text);
    public static void Click(ButtonBase b) => b.RaiseEvent(new(ButtonBase.ClickEvent, b));
}

[Trait("Kind", "Ui")]
public class UiTests
{
    private static MockScript Limits(params MockStep[][] turns)
    {
        var now = DateTimeOffset.Now;
        return new() { FiveUsed = 38, WeekUsed = 19, FiveResets = now.AddHours(3).ToUnixTimeSeconds(), WeekResets = now.AddDays(3).ToUnixTimeSeconds(), Turns = turns };
    }

    private static Color Ink(string key) => ((SolidColorBrush)Application.Current.FindResource(key)).Color;

    /// <summary>A18：设置改变后，已经打开的窗口立即更新。</summary>
    [Fact]
    public Task LanguageAndThemeSwitchAtOnce() => UiHost.Run(null, async (b, ui) =>
    {
        var w = new MainWindow(b.Engine);
        await UiHost.Layout(w, 1280, 800);
        Assert.Contains("权限", UiHost.Words(w));
        var before = ((SolidColorBrush)w.Background).Color;
        b.Core.Settings.Set(SettingKeys.Language, "en");
        b.Core.Settings.Set(SettingKeys.Theme, "dark");
        await UiHost.Pump();
        w.Flush(); // 窗口显示时由计时器在 0.1 秒内完成
        await UiHost.Layout(w, 1280, 800);
        var words = UiHost.Words(w);
        Assert.Contains("Permission", words);
        Assert.DoesNotContain(words, s => s.Any(c => c is >= '一' and <= '鿿'));
        Assert.NotEqual(before, ((SolidColorBrush)w.Background).Color);
        Assert.Equal(Ink(ThemeKeys.Window), ((SolidColorBrush)w.Background).Color);
    });

    /// <summary>AT10-02：切换语言时，已经显示的提示卡和任务说明也要换。</summary>
    [Fact]
    public Task ShownNoticesFollowTheLanguage() => UiHost.Run(new() { Codex = Limits([Step.Say("今天是晴天。")], [Step.Hang]) }, async (b, ui) =>
    {
        var text = b.Core.Text;
        bool pressed = false;
        ui.Show(new(NoticeKind.Warning, text["ui.hotkey.title"], text.Format("ui.hotkey.text", "Ctrl+Alt+Space"), [text["ui.history.pictures"]], [new("a", text["core.more"], () => pressed = true, true)]));
        await b.Run("帮我写一句问候");
        var t = (await b.Submit("帮我整理桌面上的窗口"))!;
        await Until.True(() => b.Codex.Turns == 2, "开始");
        b.Core.Stop.Stop(StopReason.StopButton);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        var main = new MainWindow(b.Engine);
        main.Flush();
        await UiHost.Layout(main, 1280, 800);
        Assert.Contains("已停止：你点了停止。", UiHost.Words(main));

        b.Core.Settings.Set(SettingKeys.Language, "en");
        await UiHost.Pump();
        main.Flush();
        await UiHost.Layout(main, 1280, 800);
        Assert.Contains("Stopped: You pressed Stop.", UiHost.Words(main));
        var a = Assert.Single(ui.Notices);
        Assert.Equal(("Shortcut already in use", "Ctrl+Alt+Space is used by another app. Choose another one in Settings.", "Screenshots are not saved."), (a.Title, a.Text, a.Lines[0]));
        var cards = Application.Current.Windows.OfType<NoticeWindow>().Single(w => w.IsVisible);
        Assert.DoesNotContain(UiHost.Words(cards), s => s.Contains("快捷键"));
        UiHost.Click(UiHost.Button(cards, "Add details"));
        Assert.True(pressed);
        Assert.Empty(ui.Notices);
    });

    /// <summary>AT10-02：主界面和历史中已经有任务时切换深浅色，不等下一次更新就换成新颜色。</summary>
    [Theory]
    [InlineData("light", "dark")]
    [InlineData("dark", "light")]
    public Task ShownTasksFollowTheTheme(string from, string to) => UiHost.Run(new() { Codex = Limits([Step.Say("## 步骤\n\n今天是**晴天**。")], [Bench.Probe(1), Step.EndBatch, Step.Say("第一段"), Step.Hang]) }, async (b, ui) =>
    {
        await b.Run("帮我写一句问候");
        var t = (await b.Submit("帮我整理桌面上的窗口"))!;
        await Until.True(() => t.Answer.Contains("第一段"), "开始");
        var (main, history) = (new MainWindow(b.Engine), new HistoryWindow(b.Engine));
        main.Flush();
        history.Load();
        Assert.Equal(2, history.List.Items.Count); // 选中最新的一项，右侧有步骤
        foreach (var theme in new[] { from, to, from })
        {
            b.Core.Settings.Set(SettingKeys.Theme, theme);
            foreach (var w in new Window[] { main, history })
            {
                await UiHost.Layout(w, 1280, 800);
                Assert.Empty(ThemeCheck.Stale(w, theme == "dark" ? ThemeName.Dark : ThemeName.Light, out var n));
                Assert.True(n > 20, $"{w.GetType().Name} 只检查了 {n} 处");
            }
        }
        b.Engine.Tasks.Stop(t.Id);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
    }, from);

    /// <summary>主界面的入口来自 core 的登记，不写死。</summary>
    [Fact]
    public Task EntriesComeFromTheRegistry() => UiHost.Run(null, async (b, ui) =>
    {
        var opened = new List<string>();
        var w = new MainWindow(b.Engine);
        void Add(string id, int order) => b.Core.Ui.Add(new(id, "ui.view", Icons.Search, order, () => opened.Add(id)));
        Add("late", 300); Add("early", 100); Add("settings", UiServices.BottomOrder); Add("bar.guide", 10);
        await UiHost.Pump();
        string[] Ids(Panel p) => [.. p.Children.OfType<Button>().Select(x => (string)x.Tag)];
        Assert.Equal(["talk", "early", "late", "history"], Ids(w.NavTop));
        Assert.Equal(["settings"], Ids(w.NavBottom));
        Assert.Equal(["bar.guide"], Ids(w.Quick));
        foreach (var x in w.NavTop.Children.OfType<Button>().Where(x => (string)x.Tag is "early" or "late").Concat(w.NavBottom.Children.OfType<Button>()).Concat(w.Quick.Children.OfType<Button>()).ToList()) UiHost.Click(x);
        Assert.Equal(["early", "late", "settings", "bar.guide"], opened);
    });

    [Fact]
    public Task PermissionAndSourceCanBeChosen() => UiHost.Run(new() { Permission = PermissionMode.AskEach, Keys = ["openai"] }, async (b, ui) =>
    {
        var w = new MainWindow(b.Engine);
        await UiHost.Layout(w, 1280, 800);
        RadioButton Radio(string text) => UiHost.All<RadioButton>(w.Side).Single(r => (string)r.Content == text);
        Assert.True(Radio("每步确认").IsChecked);
        Assert.True(Radio("Codex").IsChecked);
        Radio("只看不动").IsChecked = true;
        Assert.Equal(PermissionMode.ViewOnly, b.Core.Permission);
        Radio("Claude Code").IsChecked = true;
        Assert.Equal(SourceIds.ClaudeCode, b.Engine.Router.State.Selected);
        Radio("只用 API").IsChecked = true;
        Assert.Equal("api", b.Engine.Router.State.Selected);
        // 别处改了设置，界面也要跟着变
        b.Core.Permission = PermissionMode.Auto;
        b.Core.Settings.Set(EngineKeys.Source, SourceIds.Codex);
        w.Flush();
        await UiHost.Layout(w, 1280, 800);
        Assert.True(Radio("自动执行").IsChecked);
        Assert.True(Radio("Codex").IsChecked);
    });

    [Fact]
    public Task ShowsLimitsAndCosts() => UiHost.Run(new() { Codex = Limits(), Keys = ["openai"] }, async (b, ui) =>
    {
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        Assert.Equal("Codex 订阅：5 小时剩 62%，每周剩 81%", Say.Quota(b.Engine));
        var w = new MainWindow(b.Engine);
        w.Flush();
        await UiHost.Layout(w, 1280, 800);
        var words = UiHost.Words(w);
        foreach (var s in new[] { "现在使用：Codex 订阅", "5 小时额度", "剩 62%", "每周额度", "剩 81%", "$0.00，上限 $1.00", "$0.00，上限 $5.00" }) Assert.Contains(s, words);
        b.Engine.Router.Exhausted(SourceIds.Codex, DateTimeOffset.Now.AddHours(1));
        w.Flush();
        await UiHost.Layout(w, 1280, 800);
        Assert.Contains(UiHost.Words(w), s => s.StartsWith("现在使用：OpenAI"));
    });

    /// <summary>AT8-03：API 语音对话的费用也显示在“本次”；对话结束后仍然是它，直到又用 API 做别的事。</summary>
    [Fact]
    public Task VoiceCostIsShownAsThisTask() => UiHost.Run(new() { Codex = Limits(), Keys = ["openai"] }, async (b, ui) =>
    {
        var w = new MainWindow(b.Engine);
        async Task<List<string>> Words() { w.Flush(); await UiHost.Layout(w, 1280, 800); return UiHost.Words(w); }
        long talk = b.Core.History.BeginTask("语音对话", "voice", SourceIds.OpenAi);
        b.Engine.Budget.Live = talk;
        b.Engine.Budget.TryReserve(talk, 0.5, out _)!.Commit(SourceIds.OpenAi, "voice", 0, 0, 0, 0.42);
        var words = await Words();
        Assert.Contains("$0.42，上限 $1.00", words);
        Assert.Contains("$0.42，上限 $5.00", words);
        b.Engine.Budget.Live = 0;
        await b.Run("音量调到 30%");
        Assert.Contains("$0.42，上限 $1.00", await Words());
    });

    [Fact]
    public Task MissingProgramIsShownWithARecheck() => UiHost.Run(new() { CodexPath = @"C:\sample\missing\codex.exe" }, async (b, ui) =>
    {
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        var w = new MainWindow(b.Engine);
        w.Flush();
        await UiHost.Layout(w, 1280, 800);
        Assert.Contains(UiHost.All<Button>(w.Side), x => (string)x.Content == "重新检查");
        Assert.Contains(UiHost.Words(w), s => s.Contains("Codex") && !s.StartsWith("现在使用") && s.Length > 8);
    });

    /// <summary>不能用时不再写“现在使用”，并说明还能做什么；换成能用的来源后，显示登录的是哪个账号。</summary>
    [Fact]
    public Task TheAccountAndAnUnusableSourceAreShown() => UiHost.Run(new() { CodexPath = @"C:\sample\missing\codex.exe" }, async (b, ui) =>
    {
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        var (w, bar) = (new MainWindow(b.Engine), new BarWindow(b.Engine));
        async Task<List<string>> Words() { w.Flush(); await UiHost.Layout(w, 1280, 800); return UiHost.Words(w); }
        var words = await Words();
        Assert.Contains("Codex 现在不能用", words);
        Assert.Contains(words, s => s.StartsWith("基本操作仍然可以使用"));
        Assert.DoesNotContain(words, s => s.StartsWith("现在使用"));
        Assert.DoesNotContain(words, s => s.Contains(@":\")); // 不显示本机的路径
        Assert.True(UiHost.Shot(w, "main-unusable") > 20);
        await bar.SetTextAsync("帮我写一句问候");
        Assert.Contains("只能做基本操作", bar.Items[^1].Side);
        b.Core.Settings.Set(OmniPilot.Engine.EngineKeys.Source, SourceIds.ClaudeCode);
        await b.Engine.Router.CheckAsync(SourceIds.ClaudeCode, default);
        words = await Words();
        Assert.Contains("现在使用：Claude Code 订阅", words);
        Assert.Contains(words, s => s.StartsWith("账号：ex***@example.com"));
        Assert.True(UiHost.Shot(w, "main-account") > 20);
        Assert.DoesNotContain(words, s => s.StartsWith("基本操作仍然可以使用"));
    });

    // ---------- 输入条 ----------

    [Fact]
    public Task BarSuggestsAndRunsDirectly() => UiHost.Run(new() { Codex = Limits([Step.Say("好")]) }, async (b, ui) =>
    {
        var bar = new BarWindow(b.Engine);
        await bar.SetTextAsync("音量调到 30%");
        Assert.Equal(["Enter", "Ctrl+Enter"], bar.Items.Select(i => i.Key));
        await bar.RunAsync(bar.Items[0]);
        await Until.True(() => b.Volume.Level == 30, "音量改变");
        Assert.Equal(0, b.Codex.Turns);

        await bar.SetTextAsync("打开记事本");
        await bar.RunAsync(bar.Items[0], modelOnly: true); // Ctrl+Enter
        await Until.True(() => b.Codex.Turns == 1, "交给模型");
        Assert.Empty(b.Launcher.Opened);
    });

    /// <summary>列表还停在上一次的文字时按 Enter，不能执行上一次的建议。</summary>
    [Fact]
    public Task BarNeverRunsAStaleSuggestion() => UiHost.Run(null, async (b, ui) =>
    {
        var bar = new BarWindow(b.Engine);
        await bar.SetTextAsync("打开计算器");
        var old = bar.Items[0];
        bar.Input.Text = "音量调到 25%";
        await bar.RunAsync(old);
        await Until.True(() => b.Volume.Level == 25, "音量改变");
        Assert.Empty(b.Launcher.Opened);
    });

    [Fact]
    public Task BarAddsToTheRunningTask() => UiHost.Run(new() { Codex = Limits([Step.Hang]) }, async (b, ui) =>
    {
        var t = (await b.Submit("帮我整理桌面上的窗口"))!;
        await Until.True(() => b.Codex.Turns == 1, "开始");
        var bar = new BarWindow(b.Engine);
        await bar.SetTextAsync("打开计算器");
        Assert.Equal("补充正在做的任务：“打开计算器”", Assert.Single(bar.Items).Text);
        b.Engine.Tasks.Stop(t.Id);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
    });

    // ---------- 对话 ----------

    [Fact]
    public Task ShowsStepsAnswerAndStop() => UiHost.Run(new() { Codex = Limits([Bench.Probe(1), Step.EndBatch, Step.Say("第一段"), Step.Hang]) }, async (b, ui) =>
    {
        var w = new MainWindow(b.Engine);
        var t = (await b.Submit("帮我整理桌面上的窗口"))!;
        await Until.True(() => t.Answer.Contains("第一段"), "回答");
        w.Flush();
        await UiHost.Layout(w, 1280, 800);
        Assert.Contains("帮我整理桌面上的窗口", UiHost.Words(w));
        Assert.Contains("probe", UiHost.Words(w)); // 没有名称的工具显示原名
        Assert.Contains(UiHost.All<RichTextBox>(w), x => UiHost.Plain(x) == "第一段");
        UiHost.Click(UiHost.Button(w, "停止"));
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        w.Flush();
        await UiHost.Layout(w, 1280, 800);
        Assert.Equal(TaskState.Stopped, t.Status);
        Assert.Contains(UiHost.Words(w), s => s.StartsWith("已停止"));
        Assert.Contains(UiHost.All<Button>(w), x => x.Content as string == "继续");
        Assert.DoesNotContain(UiHost.All<Button>(w), x => x.Content as string == "停止");
    });

    [Fact]
    public Task QuestionsCanBeAnsweredWithAButton() => UiHost.Run(new() { Codex = Limits([Step.Call("ask_user", new { question = "放在哪一边？", options = new[] { "左边", "右边" } })], [Step.Say("放在右边了")]) }, async (b, ui) =>
    {
        var w = new MainWindow(b.Engine);
        var t = (await b.Submit("帮我整理桌面上的窗口"))!;
        await Until.Paused(t);
        w.Flush();
        await UiHost.Layout(w, 1280, 800);
        Assert.Contains("放在哪一边？", UiHost.Words(w));
        UiHost.Click(UiHost.Button(w, "右边"));
        Assert.Contains("放在右边了", (await t.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Answer);
        Assert.Equal(["右边"], t.More);
    });

    // ---------- 历史 ----------

    [Fact]
    public Task HistoryFiltersAndDeletes() => UiHost.Run(null, async (b, ui) =>
    {
        await b.Run("音量调到 30%");
        long old = b.Core.History.BeginTask("整理旧文件", "text", SourceIds.Codex);
        b.Core.History.EndTask(old, TaskState.Stopped, "只做了一半");
        var w = new HistoryWindow(b.Engine);
        w.Load();
        List<string> Tasks() => [.. w.List.Items.Cast<HistoryItem>().Select(i => i.Text)];
        Assert.Equal(["整理旧文件", "音量调到 30%"], Tasks());
        w.State.SelectedIndex = 1; // 已完成
        Assert.Equal(["音量调到 30%"], Tasks());
        w.State.SelectedIndex = 0;
        w.Query.Text = "旧文件";
        w.Load();
        Assert.Equal(["整理旧文件"], Tasks());
        await UiHost.Layout(w, 1240, 760);
        Assert.Equal("只做了一半", UiHost.Plain(w.Result));
        b.Core.History.Delete(old);
        w.Query.Text = "";
        w.Load();
        Assert.Equal(["音量调到 30%"], Tasks());
        await UiHost.Layout(w, 1240, 760);
        Assert.Contains("调整音量", UiHost.Words(w));
    });

    /// <summary>AT6-01：历史列出用过的每个来源，并在切换的位置写明。</summary>
    [Fact]
    public Task HistoryShowsEverySourceAndWhereItChanged() => UiHost.Run(new() { Codex = Limits([Bench.Probe(1), Step.EndBatch, Step.Fail("usageLimitExceeded")]), Keys = ["openai"], Api = [[Bench.Probe(2)], [Bench.FinishStep()]] }, async (b, ui) =>
    {
        var t = await b.Run("帮我把桌面整理好");
        Assert.Equal(TaskState.Completed, t.Status);
        var w = new HistoryWindow(b.Engine);
        w.Load();
        await UiHost.Layout(w, 1240, 760);
        var words = UiHost.Words(w);
        Assert.Contains(words, x => x.StartsWith("Codex → OpenAI API，API 费用"));
        int first = words.IndexOf("probe"), moved = words.IndexOf("改用 OpenAI API（原来是 Codex）"), second = words.LastIndexOf("probe");
        Assert.True(first >= 0 && first < moved && moved < second, string.Join(" / ", words));
    });

    // ---------- 提示卡和快捷键 ----------

    [Fact]
    public Task StuckNoticeStaysUntilResumed() => UiHost.Run(new() { Codex = Limits([Step.Hang]) }, async (b, ui) =>
    {
        var t = (await b.Submit("帮我整理桌面上的窗口"))!;
        await Until.True(() => b.Codex.Turns == 1, "开始");
        b.Core.Ui.Add(new(UiServices.GuideEntry, "ui.notice.guide", Icons.Eye, 10, () => { }));
        bool retried = false;
        ui.Show(new(NoticeKind.Warning, "没有进展", "连续 3 次没有效果。", [], [new("retry", "再试一次", () => retried = true, true)], t.Id));
        await UiHost.Pump();
        ui.OnTask(t); // 任务还是“正在执行”，提示卡不能因此关掉
        await UiHost.Pump();
        Assert.Equal(["more", "retry", "guide"], Assert.Single(ui.Notices).Actions.Select(a => a.Id));
        ui.Notices[0].Actions[1].Run();
        Assert.True(retried);
        b.Engine.Tasks.Stop(t.Id);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        await UiHost.Pump();
        Assert.Empty(ui.Notices);
    });

    /// <summary>普通的“已完成”在浮标上显示，不弹提示卡，也没有 Markdown 符号；点开是主界面。</summary>
    [Fact]
    public Task TellsTheResultOnTheFloaterOnce() => UiHost.Run(new() { Codex = Limits([Step.Say("# 天气\n\n今天是**晴天**。\n\n|时间|温度|\n|---|---|\n|中午|25 度|")]) }, async (b, ui) =>
    {
        await b.Run("音量调到 30%");
        var t = await b.Run("帮我写一句问候");
        await UiHost.Pump();
        Assert.Empty(ui.Notices);
        Assert.Equal([("已完成：音量调到 30%", ""), ("已完成：帮我写一句问候", "天气 今天是晴天。 时间  温度 中午  25 度")], b.Floater.Results.Select(r => (r.Title, r.Text)));
        Assert.Contains("帮我写一句问候", b.Floater.Works);
        Assert.Null(b.Floater.Work);
        Assert.Null(Main);
    });

    /// <summary>第 9 条：主界面和历史显示加粗、标题和表格，不显示 Markdown 符号。</summary>
    [Fact]
    public Task AnswersAreFormatted() => UiHost.Run(new() { Codex = Limits([Step.Say("## 步骤\n\n**通分：**12 是公分母\n第二行\n\n|名称|数量|\n|---|---|\n|苹果|3|")]) }, async (b, ui) =>
    {
        await b.Run("帮我讲解这道分数题的步骤");
        var w = new MainWindow(b.Engine);
        w.Flush();
        await UiHost.Layout(w, 1280, 800);
        var history = new HistoryWindow(b.Engine);
        history.Load();
        await UiHost.Layout(history, 1240, 760);
        foreach (var box in new[] { UiHost.All<RichTextBox>(w).Single(), history.Result })
        {
            var text = UiHost.Plain(box);
            Assert.Contains("通分：12 是公分母", text);
            foreach (var sign in new[] { "#", "**", "|", "---" }) Assert.DoesNotContain(sign, text);
            var bold = box.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().SelectMany(p => p.Inlines).OfType<System.Windows.Documents.Run>().Where(r => r.FontWeight == FontWeights.Bold).Select(r => r.Text);
            Assert.Contains("通分：", bold);
            Assert.Single(box.Document.Blocks.OfType<System.Windows.Documents.Table>());
        }
        Assert.InRange(UiHost.Shot(w, "main-formatted"), 50, int.MaxValue);
    });

    private static MainWindow? Main => Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => w.IsVisible);

    /// <summary>1.1.1 第 4 条：“没有完成”是浮标上的小提示，不弹卡片；原因在历史中。</summary>
    [Fact]
    public Task ProblemsAreSmallHints() => UiHost.Run(new() { Codex = Limits([Step.Say("已经打开了。")]) }, async (b, ui) =>
    {
        var t = await b.Run("帮我打开没有这个软件的窗口");
        await UiHost.Pump();
        Assert.Equal(TaskState.Unfinished, t.Status);
        Assert.Empty(ui.Notices);
        Assert.Empty(b.Floater.Results);
        var hint = Assert.Single(b.Floater.Problems);
        Assert.StartsWith("没有完成", hint.Title);
        Assert.Equal((t.Note, t.Id), (hint.Text, hint.Task));
        Assert.Contains(t.Note, b.Core.History.Get(t.Id)!.ResultMd);
    });

    /// <summary>要用户回答的问题仍然弹出卡片，但很小；回答前不会消失。</summary>
    [Fact]
    public Task QuestionsUseASmallCard() => UiHost.Run(null, async (b, ui) =>
    {
        var t = (await b.Submit("打开报告"))!;
        await UiHost.Pump();
        await UiHost.Pump();
        Assert.Equal(TaskState.Paused, t.Status);
        Assert.Equal(3, Assert.Single(ui.Notices).Actions.Count);
        var w = Application.Current.Windows.OfType<NoticeWindow>().Single(x => x.IsVisible);
        Assert.InRange(w.ActualWidth, 100, 340);
        b.Engine.Tasks.Stop(t.Id);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
    });

    /// <summary>连续 10 次操作，成功、失败、取消确认和超时都有：一张卡片也没有；取消和超时后不再提示。</summary>
    [Fact]
    public Task TenOperationsShowNoCards() => UiHost.Run(null, async (b, ui) =>
    {
        char missing = Enumerable.Range('A', 26).Select(c => (char)c).First(c => !DriveInfo.GetDrives().Any(d => d.Name[0] == c));
        b.Launcher.Run = x => b.Desk.Add(x[4..], x[4..], front: true);
        async Task Do(string text, TaskState state) { Assert.Equal(state, (await b.Run(text)).Status); await UiHost.Pump(); Assert.Empty(ui.Notices); }
        foreach (var s in new[] { "打开记事本", "音量调到 30%", "声音大一点", "打开计算器", "静音", "取消静音", "打开记事本" }) await Do(s, TaskState.Completed);
        await Do($"打开{missing}盘", TaskState.Unfinished);
        Assert.Contains($"没有 {missing} 盘", Assert.Single(b.Floater.Problems).Text);
        await Do("关机", TaskState.Unfinished); // 用户取消
        b.Prompt.Answer = ConfirmAnswer.TimedOut;
        await Do("重启电脑", TaskState.Unfinished);
        Assert.Single(b.Floater.Problems);
        Assert.Equal(7, b.Floater.Results.Count);
        Assert.Empty(b.Power.Calls);
        // 其他模块的说明也只在浮标上显示；和任务无关的警告、可疑内容仍然是卡片
        ui.Show(new(NoticeKind.Info, "额度用完，已改用 API", "说明", [], []));
        ui.Show(new(NoticeKind.Warning, "有一句话没有处理", "说明", [], [], 5));
        await UiHost.Pump();
        Assert.Empty(ui.Notices);
        ui.Show(new(NoticeKind.Danger, "可疑的指令", "说明", [], []));
        await UiHost.Pump();
        Assert.Single(ui.Notices);
    });

    /// <summary>没有操作、只有回答：浮标先给出回答，再说明没有操作电脑。</summary>
    [Fact]
    public Task AnswersWithoutAnActionAreShown() => UiHost.Run(new() { Codex = Limits([Step.Say("没有找到**这个软件**。")]) }, async (b, ui) =>
    {
        var t = await b.Run("帮我打开没有这个软件的窗口");
        await UiHost.Pump();
        Assert.Equal((TaskState.Unfinished, true), (t.Status, t.AnswerOnly));
        Assert.Empty(ui.Notices);
        Assert.Empty(b.Floater.Problems);
        var f = Assert.Single(b.Floater.Results);
        Assert.Equal(("回答：帮我打开没有这个软件的窗口", "没有找到这个软件。\n这里只有回答，没有操作电脑。"), (f.Title, f.Text));
        var w = new MainWindow(b.Engine);
        w.Flush();
        await UiHost.Layout(w, 1280, 800);
        Assert.Contains(UiHost.Words(w), s => s.StartsWith("未完成") && s.Contains("没有操作电脑"));
        Assert.Contains(UiHost.All<RichTextBox>(w), x => UiHost.Plain(x) == "没有找到这个软件。");
    });

    /// <summary>提示卡让开浮标：浮标在右下角时放到它上面，挪开后回到原处。</summary>
    [Fact]
    public Task CardsKeepClearOfTheFloater() => UiHost.Run(null, async (b, ui) =>
    {
        ui.Show(new(NoticeKind.Info, "一", "二", [], [new("ok", "好", () => { })]));
        await UiHost.Pump();
        var w = Application.Current.Windows.OfType<NoticeWindow>().Single(x => x.IsVisible);
        double scale = VisualTreeHelper.GetDpi(w).DpiScaleX, first = w.Top;
        var a = SystemParameters.WorkArea;
        b.Floater.Move(new((int)((a.Right - 200) * scale), (int)((a.Bottom - 60) * scale), (int)(180 * scale), (int)(40 * scale)));
        await UiHost.Pump();
        Assert.True(w.Top + w.ActualHeight <= a.Bottom - 60, $"提示卡底边 {w.Top + w.ActualHeight:0}，浮标顶边 {a.Bottom - 60:0}");
        b.Floater.Move(new(0, 0, 100, 40));
        await UiHost.Pump();
        Assert.Equal(first, w.Top, 1.0);
    });

    [Fact]
    public Task HotkeyKeepsTheOldOneWhenTaken() => UiHost.Run(null, async (b, ui) =>
    {
        using var other = new Hotkey(() => { });
        Assert.True(KeyChord.TryParse("ctrl+alt+shift+f12", out var taken));
        Assert.True(other.Register(taken));
        Assert.False(ui.SetHotkey("ctrl+alt+shift+f12"));
        Assert.False(ui.SetHotkey("k")); // 没有修饰键会影响打字
        Assert.False(ui.SetHotkey("不是快捷键"));
        Assert.Equal(UiHost.Hotkey, b.Core.Settings.Get(UiServices.HotkeySetting, ""));
        Assert.False(other.Register(Parse(UiHost.Hotkey))); // 原来的仍然有效
        Assert.True(ui.SetHotkey("ctrl+alt+shift+f10"));
        Assert.True(other.Register(Parse(UiHost.Hotkey))); // 换掉以后释放
        await UiHost.Pump();
    });

    private static KeyChord Parse(string s) { Assert.True(KeyChord.TryParse(s, out var k)); return k; }

    // ---------- 画面 ----------

    private static void AddEntries(Bench b)
    {
        b.Core.Text.AddDictionary("zh", new Dictionary<string, string> { ["t.search"] = "检索", ["t.lang"] = "翻译", ["t.set"] = "设置", ["t.solve"] = "截图解题" });
        b.Core.Text.AddDictionary("en", new Dictionary<string, string> { ["t.search"] = "Search", ["t.lang"] = "Translate", ["t.set"] = "Settings", ["t.solve"] = "Solve a screenshot" });
        b.Core.Ui.Add(new("search", "t.search", Icons.Search, 100, () => { }));
        b.Core.Ui.Add(new("lang", "t.lang", Icons.Switch, 200, () => { }));
        b.Core.Ui.Add(new("set", "t.set", Icons.Circle, 1000, () => { }));
        b.Core.Ui.Add(new("bar.solve", "t.solve", Icons.Eye, 10, () => { }));
    }

    [Theory]
    [InlineData("light", "zh")]
    [InlineData("dark", "en")]
    public Task RendersEveryWindow(string theme, string language) => UiHost.Run(new()
    {
        Keys = ["openai"],
        Codex = Limits([Bench.Probe(1), Bench.Probe(2, fail: true), Step.EndBatch, Step.Say("窗口已经排好。浏览器在左边，记事本在右边。"), Bench.FinishStep()], [Step.Say("正在看第二题。"), Step.Hang]),
    }, async (b, ui) =>
    {
        AddEntries(b);
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        await b.Run("音量调到 30%");
        await b.Run("帮我把浏览器和记事本并排放好，再总结要点");
        var t = (await b.Submit("帮我把第二份资料也整理好"))!;
        await Until.True(() => t.Answer.Length > 0, "回答");
        var name = $"{language}-{theme}";

        var main = new MainWindow(b.Engine);
        main.Flush();
        await UiHost.Layout(main, 1280, 800);
        Assert.InRange(UiHost.Shot(main, "main-" + name), 50, int.MaxValue);
        Assert.Contains("帮我把第二份资料也整理好", UiHost.Words(main));
        UiHost.CheckReadable(main);
        var names = UiHost.ItemNames(main);
        Assert.Contains(names, n => n.StartsWith(language == "zh" ? "5 小时额度，剩 62%" : "5-hour limit, 62% left"));
        Assert.Contains(names, n => n.StartsWith("帮我把第二份资料也整理好"));
        // 不换行的文字要全部显示得下；选中时是粗体，按粗体计算
        foreach (var x in UiHost.All<TextBlock>((DependencyObject)main.Content).Where(x => x is { TextWrapping: TextWrapping.NoWrap, TextTrimming: TextTrimming.None } && x.Inlines.Count <= 1))
        {
            bool choice = UiHost.All<RadioButton>(main.Side).Any(r => (string)r.Content == x.Text);
            var need = new TextBlock { Text = x.Text, FontSize = x.FontSize, FontFamily = x.FontFamily, FontWeight = choice ? FontWeights.Bold : x.FontWeight };
            need.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            double room = choice ? UiHost.All<RadioButton>(main.Side).First(r => (string)r.Content == x.Text).ActualWidth - 4 : x.ActualWidth + 1;
            Assert.True(need.DesiredSize.Width <= room, $"“{x.Text}”需要 {need.DesiredSize.Width:0}，只有 {room:0}");
        }

        b.Engine.Tasks.Stop(t.Id);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        var bar = new BarWindow(b.Engine);
        await bar.SetTextAsync("打开Google");
        await UiHost.Layout(bar);
        Assert.InRange(UiHost.Shot(bar, "bar-" + name), 50, int.MaxValue);
        UiHost.CheckReadable(bar);

        var history = new HistoryWindow(b.Engine);
        history.Load();
        history.List.SelectedIndex = 1;
        await UiHost.Layout(history, 1240, 760);
        Assert.InRange(UiHost.Shot(history, "history-" + name), 50, int.MaxValue);
        UiHost.CheckReadable(history);
        Assert.Contains(UiHost.ItemNames(history), n => n.StartsWith(language == "zh" ? "音量调到 30%，已完成" : "音量调到 30%, Done"));

        var text = b.Core.Text;
        var cards = new NoticeWindow { Content = new StackPanel { Children =
        {
            NoticeWindow.Card(new(NoticeKind.Warning, text["ui.hotkey.title"], text.Format("ui.hotkey.text", "Ctrl+Alt+Space"), [], [new("a", text["core.more"], () => { }, true), new("b", text["ui.cancel"], () => { })]), _ => { }),
            NoticeWindow.Card(new(NoticeKind.Info, text["ui.notice.question"], "OK", ["1", "2"], []), _ => { }),
            NoticeWindow.Card(new(NoticeKind.Danger, text["ui.notice.corrupt"], text.Format("ui.notice.corrupt_text", @"C:\sample\data.bad"), [], []), _ => { }),
        } } };
        await UiHost.Layout(cards);
        Assert.InRange(UiHost.Shot(cards, "cards-" + name), 50, int.MaxValue);
    }, theme, language);
}
