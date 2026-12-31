using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using OmniPilot.Assist.Search;
using OmniPilot.Assist.Solve;
using OmniPilot.Assist.Todos;
using OmniPilot.Assist.Translate;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Sources;
using OmniPilot.Mocks;
using OmniPilot.UI;

namespace OmniPilot.Assist.Tests;

public class TextTests
{
    private static string Source()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "src", "OmniPilot.Assist"))) return Path.Combine(d.FullName, "src", "OmniPilot.Assist");
        throw new DirectoryNotFoundException("没有找到源代码");
    }

    /// <summary>代码和窗口用到的文字键都存在，两种语言的占位符相同。</summary>
    [Fact]
    public void EveryKeyExists()
    {
        var used = new HashSet<string>();
        foreach (var f in Directory.EnumerateFiles(Source(), "*.*", SearchOption.AllDirectories).Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && !f.EndsWith("AssistText.cs")))
        {
            var text = File.ReadAllText(f);
            if (f.EndsWith("AssistServices.cs")) text = Regex.Replace(text, @"public static class AssistKeys\s*\{.*?\n\}", "", RegexOptions.Singleline);
            foreach (Match m in Regex.Matches(text, f.EndsWith(".xaml") ? @"ui:Text (assist\.[a-z_.]+)" : @"""(assist\.[a-z_.]+)""")) used.Add(m.Groups[1].Value);
        }
        Assert.InRange(used.Count, 100, 1000);
        Assert.DoesNotContain(used, k => k.EndsWith('.') ? !AssistText.Zh.Keys.Any(x => x.StartsWith(k)) : !AssistText.Zh.ContainsKey(k));
        foreach (var (k, zh) in AssistText.Zh)
        {
            static string Slots(string s) => string.Concat(Regex.Matches(s, @"\{\d\}").Select(m => m.Value).Distinct().Order());
            Assert.True(zh.Length > 0 && AssistText.En[k].Length > 0 && Slots(zh) == Slots(AssistText.En[k]), k);
            Assert.DoesNotMatch(@"[\u4e00-\u9fff]", AssistText.En[k]);
        }
    }
}

public class SearchTests
{
    /// <summary>AT9-02：答案有编号，来源的标题和网址与服务报告的一致；模型多写的网址不当作来源。</summary>
    [Fact]
    public void UsesReportedSources()
    {
        var a = SourcedAnswer.From("明天有雨 [天气](https://example.com/a?utm_source=openai)，气温 5 度 [别的](https://made-up.example/x)。再看 [天气](https://example.com/a)。",
            [new("天气预报", "https://example.com/a"), new("气温", "https://example.org/b"), new("坏的", "javascript:alert(1)")]);
        Assert.Equal("明天有雨 [1]，气温 5 度 别的。再看 [1]。", a.Text);
        Assert.Equal([new SourceItem(1, "天气预报", "https://example.com/a"), new SourceItem(2, "气温", "https://example.org/b")], a.Sources);
        Assert.True(a.Reported);
        Assert.Equal("明天有雨 [1]，气温 5 度 别的。再看 [1]。\n\n来源\n[1] 天气预报 https://example.com/a\n[2] 气温 https://example.org/b", a.ForCopy("来源"));
    }

    [Fact]
    public void MarksUnreportedAndMissingSources()
    {
        var a = SourcedAnswer.From("见 [百科](https://example.com/wiki/A_(B)) 和 https://example.org/c。", []);
        Assert.Equal("见 [1] 和 [2]。", a.Text);
        Assert.Equal(["https://example.com/wiki/A_(B)", "https://example.org/c"], a.Sources.Select(s => s.Url));
        Assert.False(a.Reported);
        Assert.Empty(SourcedAnswer.From("我不确定。", []).Sources);
    }

    /// <summary>模型在最后又列一遍来源时，不能留下只有“[1]”“[2]”的行。</summary>
    [Theory]
    [InlineData("明天有雨 [天气](https://example.com/a)。\n\n来源：\n- [天气](https://example.com/a)\n- [气温](https://example.org/b)", "明天有雨 [1]。 [2]")]
    [InlineData("明天有雨。\n\n[天气](https://example.com/a) [气温](https://example.org/b)", "明天有雨。 [1][2]")]
    [InlineData("明天有雨 [天气](https://example.com/a)。\n[天气](https://example.com/a)\n后天晴 [气温](https://example.org/b)。", "明天有雨 [1]。\n后天晴 [2]。")]
    [InlineData("明天有雨。\n\n**Sources:**\n1. https://example.com/a\n2. https://example.org/b", "明天有雨。 [1] [2]")]
    [InlineData("- 明天有雨 [天气](https://example.com/a)\n- [气温](https://example.org/b)：5 度", "- 明天有雨 [1]\n- [2]：5 度")]
    public void LinesWithOnlyNumbersAreRemoved(string answer, string text)
    {
        var a = SourcedAnswer.From(answer, []);
        Assert.Equal(text, a.Text);
        Assert.Equal(["https://example.com/a", "https://example.org/b"], a.Sources.Select(s => s.Url));
    }
}

public class TranslateTests
{
    [Theory]
    [InlineData("今天天气很好", true)]
    [InlineData("The weather is nice today", false)]
    [InlineData("打开 Chrome 浏览器", true)]
    [InlineData("The word 你好 means hello in Chinese", false)]
    [InlineData("12345", false)]
    public void PicksTheDirection(string s, bool english) => Assert.Equal(english, Translator.ToEnglish(s));
}

public class ExportTests
{
    public const string Answer = """
        ## 答案
        **x = 3/4**，约等于 0.75。

        ## 步骤
        1. 两边同时乘以 $\frac{4}{3}$
        2. 化简得 $x^2 \times \sqrt{2} \leq 3$
           - 注意 `x` 为正数
        3. 检验

        | 步骤 | 结果 |
        |---|---:|
        | 代入 | 3/4 |
        | 比较 | 相等 |

        > 见 [说明](https://example.com/doc)

        ---
        ```
        x = 0.75
        ```
        1. 第二个列表从头编号
        """;

    [Theory]
    [InlineData(@"$\frac{3}{4}$", "3/4")]
    [InlineData(@"\(x^2+y^{10}\)", "x²+y¹⁰")]
    [InlineData(@"$$\sqrt{2} \leq \frac{a+b}{2}$$", "√2 ≤ (a+b)/2")]
    [InlineData(@"$x_1 \times 3$", "x₁ × 3")]
    [InlineData("一共 $5 和 $6", "一共 $5 和 $6")]
    public void FormulasBecomePlainText(string md, string text) => Assert.Equal(text, MarkdownText.Plain(md));

    /// <summary>第 9 条：中文后面紧跟文字时也要认出加粗；代码中的星号不变。各处的纯文字都没有符号。</summary>
    [Theory]
    [InlineData("**通分：**12 是公分母", "通分：")]
    [InlineData("先看**“第一步”**再算", "“第一步”")]
    [InlineData("结果是**3/4。**然后验算", "3/4。")]
    [InlineData("- **注意（重要）**：不能约分", "注意（重要）")]
    public void ChineseBoldIsRecognised(string md, string bold)
    {
        var plain = MarkdownText.ToPlain(md);
        Assert.DoesNotContain("*", plain);
        using var d = WordprocessingDocument.Open(new MemoryStream(Export.Word("题", md)), false);
        var body = d.MainDocumentPart!.Document!.Body!;
        Assert.Contains(body.Descendants<Run>(), r => r.InnerText == bold && r.RunProperties?.Bold is not null);
        Assert.DoesNotContain("*", body.InnerText);
    }

    [Fact]
    public void PlainTextHasNoMarkdownSymbols()
    {
        const string md = "# 标题\n\n第一行\n第二行，**粗**和`x*y`\n\n1. 甲\n2. 乙\n   - 丙\n\n|名称|数量|\n|---|---:|\n|苹果|3|\n\n> 引用 [说明](https://example.com)\n\n```\na ** b\n```";
        Assert.Equal("标题\n第一行\n第二行，粗和x*y\n1. 甲\n2. 乙\n• 丙\n名称  数量\n苹果  3\n引用 说明\na ** b", MarkdownText.ToPlain(md));
        Assert.DoesNotContain("|", MarkdownText.ToPlain(md, true));
    }

    [Fact]
    public void WordHasRealStructure()
    {
        using var d = WordprocessingDocument.Open(new MemoryStream(Export.Word("一道题", Answer)), false);
        var body = d.MainDocumentPart!.Document!.Body!;
        var errors = new OpenXmlValidator().Validate(d).Select(e => e.Path?.XPath + " " + e.Description).ToList();
        Assert.Empty(errors);
        Assert.DoesNotMatch(@"\*\*|^#|\||`|\$|\\frac", string.Join("\n", body.Descendants<Paragraph>().Select(p => p.InnerText)));
        Assert.Equal(["答案", "步骤"], body.Elements<Paragraph>().Where(p => p.ParagraphProperties?.ParagraphStyleId?.Val?.Value == "Heading2").Select(p => p.InnerText));
        Assert.Equal(["步骤", "结果", "代入", "3/4", "比较", "相等"], body.Descendants<TableCell>().Select(c => c.InnerText));
        Assert.Contains("化简得 x² × √2 ≤ 3", body.InnerText);
        Assert.Contains("（https://example.com/doc）", body.InnerText);
        // 两个列表分别编号
        Assert.Equal(3, body.Descendants<NumberingId>().Select(n => n.Val!.Value).Distinct().Count());
        Assert.Contains(body.Descendants<Run>(), r => r.InnerText == "x = 3/4" && r.RunProperties?.Bold is not null);
    }

    [Fact]
    public void FailedSaveKeepsTheOldFile()
    {
        var dir = Bench.NewDir();
        var f = Path.Combine(dir, "a.md");
        Export.SaveMarkdown(f, "# 标题\n正文");
        Assert.Equal("# 标题\r\n正文", File.ReadAllText(f));
        using (File.Open(f, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.ThrowsAny<Exception>(() => Export.SaveMarkdown(f, "新的"));
        Assert.Equal("# 标题\r\n正文", File.ReadAllText(f));
        Assert.Single(Directory.GetFiles(dir)); // 没有留下临时文件
        Directory.Delete(dir, true);
    }
}

public class SolverTests
{
    private static Task<bool> Done(Problem p, int turns) => Until.True(() => p.Turns.Count == turns && p.Turns[^1].Ended && p.Id > 0, "解答").ContinueWith(t => t.IsCompletedSuccessfully);

    /// <summary>AT9-04、AT3-02：用强模型在后台解答，停止屏幕操作不影响它；没有任何操作工具。</summary>
    [Fact]
    public async Task SolvesInTheBackground()
    {
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Wait(400), Step.Say(ExportTests.Answer)]] } });
        using var s = new Solver(b.Engine);
        var p = s.Start(new("3/4 是多少？"), "");
        await Until.True(() => b.Codex.Turns == 1, "开始");
        b.Core.Stop.Stop(StopReason.UserMouse);
        Assert.True(await Done(p, 1));
        var t = p.Turns[0];
        Assert.Equal((TaskState.Completed, ExportTests.Answer), (t.State, t.Answer));
        var task = b.Tasks.Single();
        Assert.Equal((ModelTier.Strong, true), (task.Tier, task.Background));
        var thread = b.Codex.Log.Single(l => l.StartsWith("thread "));
        Assert.DoesNotContain("\"act\"", thread);
        Assert.DoesNotContain("\"observe\"", thread);
    }

    /// <summary>重新启动后仍能看到答案，追问时带上前面的内容。</summary>
    [Fact]
    public async Task FollowUpsRememberAfterARestart()
    {
        var dir = Bench.NewDir();
        await using (var b = new Bench(new() { Dir = dir, Codex = new() { Turns = [[Step.Say("答案是四十二")]] } }))
        {
            using var s = new Solver(b.Engine);
            var p = s.Start(new(""), "六乘七是多少");
            Assert.True(await Done(p, 1));
        }
        await using (var b = new Bench(new() { Dir = dir, Codex = new() { Turns = [[Step.Say("旧的")], [Step.Say("因为六个七相加")]] } }))
        {
            using var s = new Solver(b.Engine);
            var p = Assert.Single(s.Recent);
            Assert.Equal(("六乘七是多少", "答案是四十二"), (p.Title, p.Turns[0].Answer));
            await s.FollowUpAsync(p, "为什么？");
            Assert.True(await Done(p, 2));
            Assert.Contains("答案是四十二", b.Codex.Log.Last(l => l.StartsWith("turn ")));
            Assert.Contains("因为六个七相加", p.Turns[1].Answer);
            Assert.Contains("## 追问", s.Document(p));
            s.Delete(p);
        }
        await using (var b = new Bench(new() { Dir = dir })) { using var s = new Solver(b.Engine); Assert.Empty(s.Recent); }
    }

    [Fact]
    public async Task ReadsProblemFiles()
    {
        await using var b = new Bench();
        using var s = new Solver(b.Engine);
        string F(string name, byte[] data) { var f = Path.Combine(b.Dir, name); File.WriteAllBytes(f, data); return f; }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Assert.Equal("解方程", s.Read(F("a.txt", Encoding.UTF8.GetBytes("解方程"))).Value!.Text);
        Assert.Equal("解方程", s.Read(F("b.txt", Encoding.GetEncoding("GB18030").GetBytes("解方程"))).Value!.Text);
        Assert.Contains("化简得", s.Read(F("c.docx", Export.Word("题", ExportTests.Answer))).Value!.Text);
        Assert.Contains("不支持", s.Read(F("d.pdf", [1, 2])).Error);
        Assert.Contains("没有文字", s.Read(F("e.txt", [])).Error);
        Assert.Contains("不能读取", s.Read(F("f.docx", [1, 2, 3])).Error);
        Assert.Contains("不能读取", s.Read(F("g.png", [1, 2, 3])).Error);
        Assert.Contains("不能读取", s.Read(Path.Combine(b.Dir, "没有.txt")).Error);
        Assert.Contains("太大", s.Read(F("h.txt", Encoding.UTF8.GetBytes(new string('a', 70_000)))).Error);
    }
}

public class TodoTests
{
    // 2026-01-05 是周一
    private static ManualTime Monday() => new(new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero));
    private const string Plan = """
        好的：
        {"items":[{"text":"确认读书会地点","due":"2026-01-08T09:00","who":"me"},{"text":"带书","due":"2026-01-08T09:00","who":"me"},{"text":"写读书会方案","due":null,"who":"ai"}]}
        """;
    private const string Said = "周五办读书会，周四提醒我确认地点和带书，方案你来写";

    /// <summary>AT9-05：整理后不保存，也不开始；保存后后台任务才开始，完成后有完整结果。</summary>
    [Fact]
    public async Task PlansThenSaves()
    {
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Say(Plan)], [Step.Say("## 读书会方案\n1. 签到")]] } });
        var time = Monday();
        using var s = new TodoService(b.Engine, time);
        var p = await s.PlanAsync(Said);
        Assert.Contains("2026-01-05 10:00", b.Codex.Log.Single(l => l.StartsWith("thread "))); // 告诉模型现在的时间
        Assert.Equal(["确认读书会地点", "带书", "写读书会方案"], p.Items.Select(i => i.Text));
        Assert.Equal([TodoBy.Me, TodoBy.Me, TodoBy.Strong], p.Items.Select(i => i.By));
        Assert.Equal(new DateTimeOffset(2026, 1, 8, 9, 0, 0, TimeSpan.Zero), p.Items[0].Due);
        await Task.Delay(200);
        Assert.Empty(s.Store.All);
        Assert.Equal(1, b.Codex.Turns);

        s.Save(p with { Items = [p.Items[0] with { Text = "确认地点和时间" }, .. p.Items.Skip(1)] });
        await Until.True(() => s.Store.All.Any(t => t is { By: TodoBy.Strong, State: TodoState.Done }), "后台任务完成");
        Assert.Contains(s.Store.All, t => t.Text == "确认地点和时间");
        var ai = s.Store.All.Single(t => t.By == TodoBy.Strong);
        var task = b.Tasks.Single(t => t.Id == ai.TaskId);
        Assert.Equal((ModelTier.Strong, true, "## 读书会方案\n1. 签到"), (task.Tier, task.Background, task.Answer));
        Assert.Contains("读书会", b.Core.History.Get(ai.TaskId)!.ResultMd);
    }

    /// <summary>2026-12-30 是周三。每一行：原话、模型写的任务、时间词、日期；应有的日期；是否要说明。</summary>
    [Theory]
    [InlineData("周五办读书会，周四提醒我", "办读书会", "周五", "2027-01-01T09:00", "2026-12-31 09:00", "周四提醒")]
    [InlineData("周五办读书会，周四提醒我", "准备读书会", null, "2027-01-01T09:00", "2026-12-31 09:00", "周四提醒")]
    [InlineData("周五办读书会，周四提醒我", "参加活动", null, "2027-01-02T19:00", "2026-12-31 19:00", "周四提醒")]
    [InlineData("周五办读书会，周四提醒我", "办读书会", "周四", "2026-12-31T09:00", "2026-12-31 09:00", "")]
    [InlineData("周五办读书会，周四提醒我", "办读书会", "周四", "2027-01-07T09:00", "2026-12-31 09:00", "周四提醒")]
    [InlineData("周五的读书会周四晚上提醒我", "读书会", "周五", "2027-01-01T20:00", "2026-12-31 20:00", "周四提醒")]
    [InlineData("周五办读书会，提醒我周四确认地点", "确认地点", null, "2027-01-01T09:00", "2026-12-31 09:00", "提醒 周四")]
    [InlineData("周五办读书会，周四提醒我确认地点", "确认地点", null, null, "2026-12-31 09:00", "已补上提醒时间")]
    [InlineData("周五晚上办读书会，周四下午提醒我确认地点", "确认地点", null, null, "2026-12-31 15:00", "已补上提醒时间")]
    [InlineData("周四八点提醒我确认地点", "确认地点", null, null, "", "请检查日期")]
    [InlineData("下周四提醒我交报告", "交报告", "下周四", "2026-12-31T09:00", "2027-01-07 09:00", "下周四提醒")]
    [InlineData("周六买菜", "买菜", "周六", "2027-01-03T09:00", "2027-01-02 09:00", "周六")]
    [InlineData("周三提醒我开会", "开会", "周三", "2027-01-06T09:00", "2027-01-06 09:00", "")]
    [InlineData("后天提醒我开会", "开会", null, "2026-12-31T09:00", "2027-01-01 09:00", "后天提醒")]
    [InlineData("1月5日提醒我体检", "体检", "1月5日", "2026-01-05T08:00", "2027-01-05 08:00", "1月5日提醒")]
    [InlineData("三天后提醒我续费", "续费", null, "2027-01-03T09:00", "2027-01-02 09:00", "三天后提醒")]
    [InlineData("Book club on Friday, remind me Thursday", "Book club", "Friday", "2027-01-01T09:00", "2026-12-31 09:00", "remind Thursday")]
    [InlineData("月底提醒我交房租", "交房租", "月底", "2026-12-31T09:00", "2026-12-31 09:00", "请检查日期")]
    [InlineData("记得买牛奶", "买牛奶", null, "2026-12-31T09:00", "2026-12-31 09:00", "原话中没有找到")]
    [InlineData("记得买牛奶", "买牛奶", null, null, "", "")]
    public async Task ReminderDayFollowsTheWords(string said, string text, string? when, string? due, string want, string hint)
    {
        var plan = System.Text.Json.JsonSerializer.Serialize(new { items = new[] { new { text, when, due, who = "me" } } });
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Say(plan)]] } });
        using var s = new TodoService(b.Engine, new ManualTime(new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero)));
        var item = Assert.Single((await s.PlanAsync(said)).Items);
        Assert.Equal(want, s.Show(item.Due));
        if (hint.Length == 0) Assert.Equal("", item.Hint); else Assert.Contains(hint, item.Hint);
    }

    [Fact]
    public async Task SeveralItemsKeepTheirOwnDays()
    {
        const string plan = """
            {"items":[{"text":"确认地点","when":"周四","due":"2027-01-01T09:00"},{"text":"交作业","when":"周六","due":"2027-01-02T09:00"},{"text":"买书架","when":"周五","due":"2027-01-01T09:00"},{"text":"带伞","when":null,"due":null}]}
            """;
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Say(plan)]] } });
        using var s = new TodoService(b.Engine, new ManualTime(new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero)));
        var p = await s.PlanAsync("周四提醒我确认地点和买书，周五买书架，周六交作业，还要带伞");
        Assert.Equal(["2026-12-31 09:00", "2027-01-02 09:00", "2027-01-01 09:00", ""], p.Items.Select(i => s.Show(i.Due)));
        Assert.Equal([true, false, false, false], p.Items.Select(i => i.Hint.Length > 0));
        var rules = b.Codex.Log.Single(l => l.StartsWith("thread "));
        Assert.Contains("2026-12-30 周三（今天）", rules);
        Assert.Contains("2027-01-12 周二", rules);
    }

    /// <summary>几件带日期的事共用一个提醒，说不清是哪一件：不改，只标出。</summary>
    [Fact]
    public async Task UnclearRemindersAreMarkedNotChanged()
    {
        const string plan = """{"items":[{"text":"办读书会","when":"周五","due":"2027-01-01T09:00"},{"text":"交作业","when":"周六","due":"2027-01-02T09:00"}]}""";
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Say(plan)]] } });
        using var s = new TodoService(b.Engine, new ManualTime(new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero)));
        var p = await s.PlanAsync("周五办读书会，周六交作业，周四提醒我");
        Assert.Equal(["2027-01-01 09:00", "2027-01-02 09:00"], p.Items.Select(i => s.Show(i.Due)));
        Assert.All(p.Items, i => Assert.Contains("请检查日期", i.Hint));
    }

    /// <summary>整理时模型写的 JSON 不出现在主界面和历史中。</summary>
    [Fact]
    public async Task RawPlansAreNeverShown()
    {
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Say(Plan)], [Step.Say("{\"items\":[]}")]] } });
        var seen = new List<string>();
        b.Engine.Tasks.Changed += t => { lock (seen) seen.Add(t.Answer); };
        using var s = new TodoService(b.Engine, Monday());
        await s.PlanAsync(Said);
        await s.PlanAsync("随便说说");
        var first = b.Tasks[0];
        Assert.Contains("- 确认读书会地点（提醒：2026-01-08 09:00）", first.Answer);
        Assert.Contains("- 写读书会方案", first.Answer);
        foreach (var x in seen.Concat(b.Tasks.SelectMany(t => new[] { t.Answer, b.Core.History.Get(t.Id)!.ResultMd })))
        {
            Assert.DoesNotContain("{", x);
            Assert.DoesNotContain("items", x);
        }
        Assert.Contains("没有整理出任务", b.Core.History.Get(b.Tasks[1].Id)!.ResultMd);
    }

    [Theory]
    [InlineData("没有 JSON")]
    [InlineData("{\"items\":[]}")]
    [InlineData("{\"items\":[{\"text\":\"\"}]}")]
    [InlineData("{坏的}")]
    public async Task BadPlansAreExplained(string answer)
    {
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Say(answer)]] } });
        using var s = new TodoService(b.Engine, Monday());
        var p = await s.PlanAsync("随便说说");
        Assert.Empty(p.Items);
        Assert.Contains("没有整理出任务", p.Error);
    }

    /// <summary>AT9-05：按时提醒（误差 1 秒），推迟 10 分钟，完成后不再提醒。</summary>
    [Fact]
    public async Task RemindsSnoozesAndFinishes()
    {
        await using var b = new Bench();
        var time = Monday();
        using var s = new TodoService(b.Engine, time);
        s.Start();
        s.Save(new("", [new("带书", time.GetUtcNow().AddMinutes(1), TodoBy.Me)]));
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.Empty(b.Notices.Shown);
        time.Advance(TimeSpan.FromSeconds(2));
        var n = Assert.Single(b.Notices.Shown);
        Assert.Equal(("提醒：带书", "周一 10:01"), (n.Title, n.Text));
        Assert.Equal(["完成", "10 分钟后再提醒"], n.Actions.Select(a => a.Text));
        time.Advance(TimeSpan.FromMinutes(5)); // 没有回答时不重复弹出
        Assert.Single(b.Notices.Shown);
        n.Actions[1].Run();
        time.Advance(TimeSpan.FromSeconds(598));
        Assert.Single(b.Notices.Shown);
        time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(2, b.Notices.Shown.Count);
        b.Notices.Shown.Last().Actions[0].Run();
        Assert.Equal(TodoState.Done, s.Store.All.Single().State);
        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(2, b.Notices.Shown.Count);
    }

    /// <summary>AT9-05：关闭期间错过的提醒，下次启动时显示。没做完的后台任务不自动继续。</summary>
    [Fact]
    public async Task ShowsMissedReminders()
    {
        var dir = Bench.NewDir();
        var time = Monday();
        await using (var b = new Bench(new() { Dir = dir }))
        {
            using var s = new TodoService(b.Engine, time);
            s.Start();
            s.Save(new("", [new("带书", time.GetUtcNow().AddMinutes(1), TodoBy.Me)]));
            s.Store.Add(new("写方案", null, TodoBy.Strong) { State = TodoState.Running, TaskId = 1 });
        }
        time.Advance(TimeSpan.FromMinutes(2));
        await using (var b = new Bench(new() { Dir = dir }))
        {
            using var s = new TodoService(b.Engine, time);
            Assert.Empty(b.Notices.Shown);
            s.Start();
            time.Advance(TimeSpan.FromSeconds(1));
            var n = Assert.Single(b.Notices.Shown);
            Assert.Contains("软件关闭期间错过了", n.Text);
            Assert.Equal(TodoState.Failed, s.Store.All.Single(t => t.Text == "写方案").State);
            Assert.Equal(0, b.Codex.Turns);
        }
    }

    [Theory]
    [InlineData("2026-01-31 20:00", "2026-01-31 20:00")]
    [InlineData("2026/1/31", "2026-01-31 09:00")]
    [InlineData("2026-01-31T20:00:00", "2026-01-31 20:00")]
    [InlineData("明天", "")]
    [InlineData("", "")]
    public async Task ReadsTimes(string s, string shown)
    {
        await using var b = new Bench();
        using var t = new TodoService(b.Engine, Monday());
        Assert.Equal(shown, t.Show(t.When(s)));
    }
}
