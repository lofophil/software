using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Assistant;
using OmniDeck.App.Columns;
using OmniDeck.App.Library;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Themes;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Data;
using OmniDeck.Core.Settings;
using OmniDeck.Tests.Columns;
using OmniDeck.Tests.Settings;

namespace OmniDeck.Tests.Assistant;

/// <summary>The assistant in the real program, with pages and an AI service on this computer. Nothing here reaches a platform or a company.</summary>
[TestClass]
public sealed class AssistantTests
{
    private const string Post = "https://a.omnideck.test/post.html";
    private const string Sentence = "Had I known it would rain, I would have stayed at home.";
    private const string Explained = "【译文】\n要是早知道会下雨，我就待在家里了。\n【句子结构】\n主句：I would have stayed at home。\n从句：Had I known it would rain。\n【语法讲解】\n与过去事实相反的虚拟语气，省略 if 后 had 提前。\n【词语和表达】\nstay at home：待在家里。";

    internal sealed record Place(TestApp App, FakeAiService Service)
    {
        /// <summary>Without those for the diagrams, see Trends/TrendsTests.cs.</summary>
        public AiRequest[] Requests => [.. Service.Requests.Where(r => !AssistantRuleTests.IsMap(r))];
        public AssistantPanel Panel => App.Window.Assistant.Panel;
        public AskPage Ask => Panel.Ask;
        public TranslatePage Translate => Panel.Translate;
    }

    /// <summary>What the fake company says: names of platforms come back, so that answers can be told apart.</summary>
    internal static (int, string, string?) Answer(AiRequest request)
    {
        var (instructions, _) = AssistantRuleTests.Asked(request);
        if (instructions.Contains("【语法讲解】")) return AssistantRuleTests.Reply(Explained);
        if (instructions.Contains("Give only")) return AssistantRuleTests.Reply("只有译文");
        if (AssistantRuleTests.IsWords(request)) return AssistantRuleTests.Reply("""{"chinese":"天气 下雨","international":"weather rain"}""");
        if (AssistantRuleTests.IsMap(request)) return AssistantRuleTests.Reply(Trends.TrendRuleTests.Map);
        if (instructions.Contains("grasp a text")) return AssistantRuleTests.Reply("要点：周五三点在图书馆门口见面。");
        if (instructions.StartsWith("You compare")) return AssistantRuleTests.Reply("两个平台都说会下雨。");
        return AssistantRuleTests.Reply("总结：" + instructions.Split('"')[1]);
    }

    internal static Task With(Func<Place, Task> test, bool hasService = true, params (string Site, string Account, string Url)[] columns) =>
        WithWorkspaces(test, hasService, ("测试", columns.Length > 0 ? columns : [("a.omnideck.test", "甲", Post), ("x", "主号", "https://x.com/home"), ("weibo", "主号", "https://weibo.com/home")]));

    /// <summary>Starts with the first workspace on screen. The others have never been opened.</summary>
    internal static Task WithWorkspaces(Func<Place, Task> test, bool hasService, params (string Name, (string Site, string Account, string Url)[] Columns)[] workspaces) => Ui.Run(async () =>
    {
        using var service = new FakeAiService { Answer = Answer };
        var folder = TestApp.NewFolder();
        using (var services = new AppServices(new DataPaths(folder)))
            foreach (var (name, columns) in workspaces)
            {
                var workspace = services.Columns.AddWorkspace(name);
                foreach (var (site, accountName, url) in columns)
                {
                    var account = services.Accounts.ForSite(site).Find(a => a.Name == accountName) ?? services.Accounts.Create(site, accountName);
                    services.Columns.Add(workspace, account.Id, url);
                }
            }
        var app = await TestApp.StartAsync(folder, ServePlatforms);
        try
        {
            if (hasService) SetUp(app.Services, service, "openai");
            await test(new Place(app, service));
        }
        finally
        {
            await app.CloseAsync();
            Texts.Apply("zh-CN");
            ThemeSwitch.ShowWindows(dark: false);
        }
    });

    internal static void SetUp(AppServices services, FakeAiService service, string id)
    {
        var (settings, provider) = (AiAccess.Of(services).Settings, AiProviders.Find(id)!);
        settings.TrySetAddress(provider, service.Address);
        settings.SetKey(provider, FakeAiService.Key);
        settings.SetModel(provider, "model-" + id);
    }

    /// <summary>Like many platforms, loads its posts only when they are really drawn, and some time after the page has arrived.</summary>
    private const string LatePosts = """
        <div id=posts style="min-height:40px"></div><script>
        new IntersectionObserver((seen, me) => {
          if (!seen[0].isIntersecting) return;
          me.disconnect();
          requestAnimationFrame(() => setTimeout(() => posts.textContent = 'Posts of ' + location.host, 700));
        }).observe(posts);
        </script>
        """;

    /// <summary>Stands for the platforms. Each page names its own address.</summary>
    internal static void ServePlatforms(AppServices services) => services.Web.PageCreated += core =>
    {
        Articles.Serve(core);
        string[] hosts = ["x.com", "weibo.com", "s.weibo.com", "wx.qq.com", "filehelper.weixin.qq.com"];
        foreach (var host in hosts) core.AddWebResourceRequestedFilter($"https://{host}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            var uri = new Uri(e.Request.Uri);
            if (!hosts.Contains(uri.Host)) return;
            var page = $"<!doctype html><meta charset=utf-8><title>{uri.Host}</title><p>Page {uri.Host}{uri.AbsolutePath}</p><p>找：{Uri.UnescapeDataString(uri.Query)}</p>{LatePosts}";
            e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(page)), 200, "OK", "Content-Type: text/html; charset=utf-8");
        };
    };

    /// <summary>Right-clicks inside an element and chooses an entry. Returns the labels of the menu.</summary>
    private static async Task<List<string>> RightClick(TestApp app, ColumnView view, string place, string? entry)
    {
        var labels = new List<string>();
        var seen = false;
        void OnMenu(ColumnView _, CoreWebView2ContextMenuRequestedEventArgs e)
        {
            e.Handled = true;
            if (seen) return;
            seen = true;
            labels.AddRange(e.MenuItems.Select(i => i.Label));
            if (entry is not null) e.SelectedCommandId = e.MenuItems.First(i => i.Label == entry).CommandId;
        }
        app.Deck.PageMenuOpening += OnMenu;
        var at = JsonSerializer.Deserialize<double[]>(await app.Js(view, $"(r => [r.left + Math.min(24, r.width / 2), r.top + r.height / 2])({place}.getBoundingClientRect())"))!;
        for (var attempt = 0; attempt < 10 && !seen; attempt++)
        {
            foreach (var type in new[] { "mousePressed", "mouseReleased" })
                await view.Web!.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    JsonSerializer.Serialize(new { type, x = at[0], y = at[1], button = "right", clickCount = 1 }));
            for (var wait = 0; wait < 20 && !seen; wait++) await Task.Delay(50);
        }
        app.Deck.PageMenuOpening -= OnMenu;
        Assert.IsTrue(seen, "no page menu");
        return labels;
    }

    private static async Task Picture(TestApp app, string name)
    {
        if (Environment.GetEnvironmentVariable("OMNIDECK_SHOTS") is null) return;
        await Task.Delay(600); // buttons fade in
        Shots.Write(Shots.Capture(app.Window).Picture, name);
    }

    private static Task Translated(Place place) => Ui.Until(() => place.Translate.After.IsVisible, "translation");

    private static string Sent(Place place, int request = 0) => AssistantRuleTests.Asked(place.Requests[request]).Text;

    // ---- Translating ----

    [TestMethod]
    public Task SelectedText_IsTranslatedExplainedAndSaved() => With(async place =>
    {
        var (app, view) = (place.App, place.App.Deck.Views[0]);
        await app.Js(view, "getSelection().selectAllChildren(words)");
        var labels = await RightClick(app, view, "words", "翻译并讲解选中的文字");
        CollectionAssert.AreEqual(new[] { "收藏选中的文字", "翻译并讲解选中的文字", "" }, labels.Take(3).ToArray());
        Assert.DoesNotContain("翻译并讲解这一段", labels);
        await Translated(place);

        Assert.IsTrue(app.Window.Assistant.IsOpen);
        Assert.AreEqual((Sentence, "来自 a.omnideck.test · 甲"), (place.Translate.SourceBox.Text, place.Translate.OriginText.Text));
        CollectionAssert.AreEqual(new[] { "中文译文", "句子结构", "语法讲解", "词语和表达" }, place.Translate.Answers.Select(a => a.Title).ToArray());
        Assert.AreEqual("要是早知道会下雨，我就待在家里了。", place.Translate.Answers[0].Text);
        Assert.AreEqual($"<material>\n{Sentence}\n</material>", Sent(place));
        Assert.HasCount(1, place.Requests);
        await Picture(app, "assistant-translate");

        Ui.Click(place.Translate.CopyButton);
        StringAssert.StartsWith(app.System.Copied.Single(), Sentence + "\r\n\r\n中文译文\r\n要是早知道");
        Ui.Click(place.Translate.SaveButton);
        Ui.Click(place.Translate.SaveButton); // twice changes nothing
        var saved = FavoriteService.Of(app.Services).Search.Find("虚拟语气").Single();
        Assert.AreEqual((Post, "Sample posts", Sentence, view.Account.Id), (saved.Url, saved.Title, saved.Text, saved.AccountId!.Value));
        Assert.HasCount(2, saved.Note.Split("中文译文"));
    });

    /// <summary>The place of the click has to be found also when the page is enlarged.</summary>
    [TestMethod]
    [DataRow(1.0, "inner", Sentence)]
    [DataRow(1.5, "inner", Sentence)]
    [DataRow(0.8, "second", "Another post about the weather.")]
    [DataRow(1.0, "host", "A text inside a component.")]
    public Task Paragraph_UnderTheMouseIsTranslated(double zoom, string element, string expected) => With(async place =>
    {
        var (app, view) = (place.App, place.App.Deck.Views[0]);
        view.SetZoom(zoom);
        await Ui.Until(async () => Math.Abs(double.Parse(await app.Js(view, "innerWidth"), System.Globalization.CultureInfo.InvariantCulture) * zoom - view.Web!.ActualWidth) < 4, "zoom");
        var labels = await RightClick(app, view, element, "翻译并讲解这一段");
        CollectionAssert.AreEqual(new[] { "翻译并讲解这一段", "" }, labels.Take(2).ToArray());
        await Translated(place);
        Assert.AreEqual(expected, place.Translate.SourceBox.Text);
    });

    [TestMethod]
    [DataRow("gap")]
    [DataRow("frame")]
    public Task EmptyPlace_SendsNothingAndSaysWhatToDo(string element) => With(async place =>
    {
        // Also inside a page within the page, whose words cannot be read: not the words around it instead.
        await RightClick(place.App, place.App.Deck.Views[0], element, "翻译并讲解这一段");
        await Ui.Until(() => place.Translate.StatusText.IsVisible, "message");
        Assert.StartsWith("点击的位置没有找到", place.Translate.StatusText.Text);
        Assert.IsEmpty(place.Requests);
    });

    [TestMethod]
    public Task PastedText_BelongsToNoPage() => With(async place =>
    {
        place.App.Window.Assistant.Show();
        await place.App.Window.Assistant.TranslateAsync(Sentence, TextOrigin.Of(place.App.Deck.Views[0]));
        Assert.IsTrue(place.Translate.SaveButton.IsVisible);
        place.Translate.SourceBox.Text = "Another text.";
        Assert.AreEqual("", place.Translate.OriginText.Text);
        await place.Translate.TranslateAsync(explain: false);
        Assert.AreEqual("只有译文", place.Translate.Answers.Single().Text);
        Assert.IsFalse(place.Translate.SaveButton.IsVisible, "it is not from that page");
        Assert.IsTrue(place.Translate.CopyButton.IsVisible);
    });

    [TestMethod]
    public Task NewText_ReplacesTheOneStillBeingTranslated() => With(async place =>
    {
        var gate = new TaskCompletionSource();
        place.Service.Gate = gate.Task;
        var first = place.App.Window.Assistant.TranslateAsync("First text", null);
        await Ui.Until(() => place.Requests.Length == 1, "first request");
        var second = place.App.Window.Assistant.TranslateAsync("Second text", null);
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(place.Translate.StopButton.IsVisible, "the second one still runs");
        gate.SetResult();
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual("Second text", place.Translate.SourceBox.Text);
        Assert.HasCount(4, place.Translate.Answers);
        Assert.IsFalse(place.Translate.StopButton.IsVisible);
        Assert.IsTrue(place.Translate.ExplainButton.IsEnabled);
    });

    // ---- Asking ----

    [TestMethod]
    public Task Question_IsSearchedSummarisedAndCompared() => With(async place =>
    {
        var (app, ask) = (place.App, place.Ask);
        app.Window.Assistant.Toggle();
        app.Window.UpdateLayout();
        CollectionAssert.AreEqual(new[] { ("a.omnideck.test · 甲", false), ("X · 主号", true), ("微博 · 主号", true) }, ask.Rows.Select(r => (r.Title, r.IsChecked)).ToArray());
        ask.QuestionBox.Text = "明天会下雨吗？";
        ask.WordsBox.Text = "天气 雨";
        Ui.Click(ask.SearchButton);
        Assert.AreEqual("已按关键词原样搜索。\r\n已在 2 个栏目中打开搜索页。现在就可以点“只总结”，会等网页载入后再读取。", ask.StatusText.Text);
        var (x, weibo) = (app.Deck.Views[1], app.Deck.Views[2]);
        await Ui.Until(() => x.CurrentUrl.StartsWith("https://x.com/search?q=") && weibo.CurrentUrl.StartsWith("https://s.weibo.com/weibo?q="), "search pages");
        foreach (var view in new[] { x, weibo }) await app.Ready(view);
        Assert.AreEqual("https://x.com/home", x.Column.HomeUrl);
        Assert.AreEqual(Post, app.Deck.Views[0].CurrentUrl);
        Assert.IsEmpty(place.Requests, "searching sends nothing");

        ask.Rows[0].IsChecked = true;
        await ask.SummarizeAsync();
        CollectionAssert.AreEqual(new[] { "综合结论", "a.omnideck.test · 甲", "X · 主号", "微博 · 主号" }, ask.Answers.Select(a => a.Title).ToArray());
        CollectionAssert.AreEqual(new[] { "两个平台都说会下雨。", "总结：a.omnideck.test · 甲", "总结：X · 主号", "总结：微博 · 主号" }, ask.Answers.Select(a => a.Text).ToArray());
        Assert.HasCount(4, place.Requests);
        var sent = place.Requests.Select(r => AssistantRuleTests.Asked(r).Text).ToList();
        Assert.IsTrue(sent.All(t => t.StartsWith("Question: 明天会下雨吗？")));
        StringAssert.Contains(sent.Single(t => t.Contains("Page x.com/search")), "找：?q=天气 雨");
        var post = sent.Single(t => t.Contains(Sentence));
        Assert.DoesNotContain("typed-", post, "what stands in fields is not read");
        StringAssert.Contains(sent[3], "[X · 主号]\n总结：X · 主号");
        Assert.AreEqual("已总结 3 个栏目。", ask.StatusText.Text);
        await Picture(app, "assistant-ask");

        Ui.Click(ask.CopyButton);
        StringAssert.StartsWith(app.System.Copied.Single(), "明天会下雨吗？\r\n\r\n综合结论\r\n两个平台");
        Assert.IsFalse(File.Exists(app.Services.Log.CurrentFile), "nothing went wrong, and nothing is written down");
    });

    /// <summary>Search words alone are enough: they are searched for as they are, and are the topic of the summary.</summary>
    [TestMethod]
    public Task WordsAlone_AreSearchedAndSummarised() => With(async place =>
    {
        place.App.Window.Assistant.Show();
        place.App.Window.UpdateLayout();
        place.Ask.WordsBox.Text = "天气 雨";
        await place.Ask.SearchAsync();
        await place.Ask.SummarizeAsync();
        Assert.AreEqual(Visibility.Visible, place.Ask.After.Visibility, place.Ask.StatusText.Text);
        CollectionAssert.AreEqual(new[] { "综合结论", "X · 主号", "微博 · 主号" }, place.Ask.Answers.Select(a => a.Title).ToArray());
        Assert.IsTrue(place.Requests.All(r => AssistantRuleTests.Asked(r).Text.StartsWith("Question: 天气 雨\n")));
        StringAssert.Contains(Sent(place), "找：?q=天气 雨");
    });

    // ---- From a sentence to keywords ----

    private static void Open(Place place)
    {
        place.App.Window.Assistant.Show();
        place.App.Window.UpdateLayout();
    }

    private static AiRequest[] ForWords(Place place) => [.. place.Requests.Where(AssistantRuleTests.IsWords)];

    private static Task Shows(Place place, string x, string weibo) => Ui.Until(() =>
        place.App.Deck.Views[1].CurrentUrl == "https://x.com/search?q=" + Uri.EscapeDataString(x) && place.App.Deck.Views[2].CurrentUrl == "https://s.weibo.com/weibo?q=" + Uri.EscapeDataString(weibo),
        $"search pages for {x} and {weibo}");

    /// <summary>The words a platform is searched for follow its language, stay visible, and can be changed.</summary>
    [TestMethod]
    public Task Sentence_BecomesKeywordsForEachPlatform() => With(async place =>
    {
        Open(place);
        var ask = place.Ask;
        Assert.IsFalse(ask.OtherWordsBox.IsVisible);
        ask.QuestionBox.Text = "明天会下雨吗？";
        await ask.SearchAsync();
        await Shows(place, "weather rain", "天气 下雨");
        Assert.AreEqual("明天会下雨吗？", AssistantRuleTests.Asked(place.Requests.Single()).Text, "only the question is sent, and nothing of the pages");
        Assert.AreEqual(("天气 下雨", "weather rain"), (ask.WordsBox.Text, ask.OtherWordsBox.Text));
        place.App.Window.UpdateLayout();
        Assert.IsTrue(ask.OtherWordsBox.IsVisible);
        Assert.StartsWith("已把问题转成关键词，可以在上面修改。\r\n已在 2 个栏目中打开搜索页。", ask.StatusText.Text);
        Assert.IsFalse(ask.MakeWordsButton.IsVisible);
        await Picture(place.App, "assistant-words");

        ask.OtherWordsBox.Text = "storm";
        await ask.SearchAsync();
        await Shows(place, "storm", "天气 下雨");
        Assert.StartsWith("已在 2 个栏目中打开搜索页。", ask.StatusText.Text);
        Assert.IsFalse(ask.MakeWordsButton.IsVisible);
        Assert.HasCount(1, ForWords(place), "changed words are used as they are");

        ask.QuestionBox.Text = "后天会下雪吗？";
        Assert.AreEqual(("storm", false), (ask.WordsBox.Text, ask.OtherWords.Visibility == Visibility.Visible), "what the user has typed stays, and what the AI has made goes");
        ask.WordsBox.Text = "";
        await ask.SearchAsync();
        Assert.HasCount(2, ForWords(place));

        ask.QuestionBox.Text = "";
        ask.WordsBox.Text = "自己的词";
        ask.QuestionBox.Text = "另一个问题是什么？";
        Assert.AreEqual("自己的词", ask.WordsBox.Text, "words of the user stay");
        await ask.SearchAsync();
        await Shows(place, "自己的词", "自己的词");
        Assert.HasCount(2, ForWords(place));
    });

    /// <summary>Only words nobody has touched belong to the question before.</summary>
    [TestMethod]
    [DataRow(null, null, "", null)]
    [DataRow("我的词", null, "我的词", null)]
    [DataRow(null, "my words", "my words", null)]
    [DataRow("我的词", "my words", "我的词", "my words")]
    public Task NewQuestion_KeepsTheWordsOfTheUser(string? chinese, string? international, string first, string? second) => With(async place =>
    {
        Open(place);
        var ask = place.Ask;
        ask.QuestionBox.Text = "明天会下雨吗？";
        await ask.SearchAsync();
        if (chinese is not null) ask.WordsBox.Text = chinese;
        if (international is not null) ask.OtherWordsBox.Text = international;
        ask.QuestionBox.Text = "后天会下雪吗？";
        place.App.Window.UpdateLayout();
        Assert.AreEqual((first, second is not null, second ?? ""), (ask.WordsBox.Text, ask.OtherWordsBox.IsVisible, ask.OtherWordsBox.Text));
        ask.QuestionBox.Text = "大后天呢？";
        Assert.AreEqual(first, ask.WordsBox.Text, "also with the question after that");
        await ask.SearchAsync();
        Assert.HasCount(first.Length == 0 ? 2 : 1, ForWords(place), "words of the user are searched as they are");
    });

    [TestMethod]
    public Task Keywords_AreSearchedAsTheyAreAndSentToNobody() => With(async place =>
    {
        Open(place);
        place.Ask.QuestionBox.Text = "台风 停课";
        await place.Ask.SearchAsync();
        await Shows(place, "台风 停课", "台风 停课");
        Assert.IsEmpty(place.Requests);
        Assert.StartsWith("已按关键词原样搜索。\r\n已在 2 个栏目中打开搜索页。", place.Ask.StatusText.Text);
        Assert.IsTrue(place.Ask.MakeWordsButton.IsVisible);
        await Picture(place.App, "assistant-as-typed");
        place.Ask.QuestionBox.Text = "台风";
        Assert.IsFalse(place.Ask.MakeWordsButton.IsVisible, "it belonged to the text before");
        foreach (var row in place.Ask.Rows) row.IsChecked = false;
        await place.Ask.SearchAsync();
        Assert.StartsWith("勾选的栏目都不能搜索", place.Ask.StatusText.Text);
        Assert.IsFalse(place.Ask.MakeWordsButton.IsVisible, "nothing was searched");
    });

    /// <summary>The program can take a sentence for keywords. One click puts that right and repeats what was done.</summary>
    [TestMethod]
    [DataRow("股市 大跌 原因", "", false)]
    [DataRow("", "股市 大跌 原因", false)]
    [DataRow("股市 大跌 原因", "", true)]
    public Task AsTyped_CanStillBeTurnedIntoKeywords(string question, string typed, bool summarises) => With(async place =>
    {
        Open(place);
        var ask = place.Ask;
        var text = question + typed;
        (ask.QuestionBox.Text, ask.WordsBox.Text) = (question, typed);
        await (summarises ? ask.GoAsync() : ask.SearchAsync());
        await Shows(place, text, text);
        Assert.IsEmpty(ForWords(place));
        Assert.StartsWith("已按关键词原样搜索。", ask.StatusText.Text);

        var before = place.Requests.Length;
        Ui.Click(ask.MakeWordsButton);
        await Shows(place, "weather rain", "天气 下雨");
        await Ui.Until(() => ask.GoButton.IsEnabled, "end", 40);
        Assert.AreEqual(text, AssistantRuleTests.Asked(ForWords(place).Single()).Text);
        Assert.HasCount(before + (summarises ? 4 : 1), place.Requests);
        Assert.AreEqual((question, "天气 下雨", "weather rain"), (ask.QuestionBox.Text, ask.WordsBox.Text, ask.OtherWordsBox.Text));
        Assert.StartsWith(summarises ? "已总结 2 个栏目。" : "已把问题转成关键词", ask.StatusText.Text);
        Assert.IsFalse(ask.MakeWordsButton.IsVisible);
    });

    /// <summary>When the AI cannot help, the user's own words are searched again and not lost.</summary>
    [TestMethod]
    public Task AsTyped_StaysWhenNoServiceIsReady() => With(async place =>
    {
        Open(place);
        (place.Ask.QuestionBox.Text, place.Ask.WordsBox.Text) = ("明天会下雨吗？", "天气 雨");
        await place.Ask.SearchAsync();
        Ui.Click(place.Ask.MakeWordsButton);
        await Shows(place, "天气 雨", "天气 雨");
        Assert.StartsWith("没有可用的 AI 接口，不能把问题转成关键词", place.Ask.StatusText.Text);
        Assert.AreEqual("天气 雨", place.Ask.WordsBox.Text);
        Assert.IsTrue(place.Ask.MakeWordsButton.IsVisible);
        Assert.IsEmpty(place.Requests);
    }, hasService: false);

    /// <summary>One click is enough, from the sentence to the diagrams.</summary>
    [TestMethod]
    [DataRow("明天会下雨吗？", "", "weather rain", "天气 下雨", 4)]
    [DataRow("天气 雨", "", "天气 雨", "天气 雨", 3)]
    [DataRow("", "天气 雨", "天气 雨", "天气 雨", 3)]
    public Task Go_SearchesAndSummarises(string question, string typed, string x, string weibo, int requests) => With(async place =>
    {
        Open(place);
        var ask = place.Ask;
        (ask.QuestionBox.Text, ask.WordsBox.Text) = (question, typed);
        Ui.Click(ask.GoButton);
        await Ui.Until(() => ask.After.IsVisible && ask.GoButton.IsEnabled, "summary", 40);
        await Shows(place, x, weibo);
        Assert.HasCount(requests, place.Requests);
        var pages = place.Requests.Select(r => AssistantRuleTests.Asked(r).Text).Where(t => t.Contains("<material>")).ToList();
        Assert.IsTrue(pages.All(t => t.StartsWith($"Question: {(question.Length > 0 ? question : typed)}\n")));
        Assert.ContainsSingle(t => t.Contains("找：?q=" + x) && t.Contains("Posts of x.com"), pages);
        Assert.ContainsSingle(t => t.Contains("找：?q=" + weibo) && t.Contains("Posts of s.weibo.com"), pages);
        Assert.AreEqual((requests == 3 ? "已按关键词原样搜索。\r\n" : "") + "已总结 2 个栏目。", ask.StatusText.Text);
        Assert.AreEqual(requests == 3, ask.MakeWordsButton.IsVisible);
        Assert.IsTrue(ask.TrendsButton.IsVisible);
        await Picture(place.App, "assistant-go");
    });

    /// <summary>Whatever goes wrong with the words, the platforms are searched, and the user knows with what.</summary>
    [TestMethod]
    [DataRow("fails", "对方的服务出错或太忙")]
    [DataRow("other form", "")]
    [DataRow("slow", "")]
    [DataRow("no service", "")]
    public Task Sentence_IsSearchedItselfWithoutKeywords(string how, string reason) => With(async place =>
    {
        const string question = "明天会下雨吗？";
        var (limit, gate) = (AskPage.WordsLimit, new TaskCompletionSource());
        try
        {
            place.Service.Answer = r => !AssistantRuleTests.IsWords(r) ? Answer(r) : how == "fails" ? (503, "", null) : AssistantRuleTests.Reply("天气，下雨");
            if (how == "slow")
            {
                AskPage.WordsLimit = TimeSpan.FromMilliseconds(300);
                place.Service.Gate = gate.Task;
            }
            Open(place);
            place.Ask.QuestionBox.Text = question;
            await place.Ask.SearchAsync();
            await Shows(place, question, question);
            StringAssert.Contains(place.Ask.StatusText.Text, "直接用原文搜索。");
            StringAssert.Contains(place.Ask.StatusText.Text, reason);
            StringAssert.Contains(place.Ask.StatusText.Text, "已在 2 个栏目中打开搜索页。");
            Assert.AreEqual("", place.Ask.WordsBox.Text);
            gate.SetResult();
            await place.Ask.GoAsync();
            if (how == "no service")
            {
                Assert.EndsWith("还没有可用的 AI 接口，请先设置密钥和模型。", place.Ask.StatusText.Text);
                Assert.IsEmpty(place.Requests);
                return;
            }
            Assert.EndsWith("已总结 2 个栏目。", place.Ask.StatusText.Text);
            if (how != "slow") Assert.StartsWith("没能把问题转成关键词", place.Ask.StatusText.Text, "still said at the end");
            Assert.DoesNotContain("下雨", File.ReadAllText(place.App.Services.Log.CurrentFile));
        }
        finally
        {
            AskPage.WordsLimit = limit;
        }
    }, hasService: how != "no service");

    [TestMethod]
    public Task Stop_WhileKeywordsAreMadeSearchesNothing() => With(async place =>
    {
        var gate = new TaskCompletionSource();
        place.Service.Gate = gate.Task;
        Open(place);
        place.Ask.QuestionBox.Text = "明天会下雨吗？";
        var run = place.Ask.GoAsync();
        await Ui.Until(() => place.Requests.Length == 1, "request");
        Assert.AreEqual("正在把问题转成关键词…", place.Ask.StatusText.Text);
        Assert.IsFalse(place.Ask.GoButton.IsEnabled || place.Ask.SearchButton.IsEnabled);
        Ui.Click(place.Ask.StopButton);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        gate.SetResult();
        Assert.AreEqual("已停止。", place.Ask.StatusText.Text);
        Assert.IsTrue(place.Ask.GoButton.IsEnabled);
        Assert.AreEqual("https://x.com/home", place.App.Deck.Views[1].CurrentUrl);
    });

    /// <summary>Some platforms ask visitors to sign in at the address of the search. That must not count as an answer.</summary>
    [TestMethod]
    public Task PagesThatOnlyAskToSignIn_AreLeftOut() => With(async place =>
    {
        Open(place);
        await place.App.Ready(place.App.Deck.Views[1]);
        await place.App.Ready(place.App.Deck.Views[2]);
        await place.App.Js(place.App.Deck.Views[1], "document.body.textContent = 'Not Found'");
        await place.App.Js(place.App.Deck.Views[2], "document.body.innerHTML = '<p>请登录</p><input type=password value=geheim>'");
        place.Ask.QuestionBox.Text = "天气";
        await place.Ask.SummarizeAsync();
        Assert.IsTrue(place.Ask.Answers.All(a => a.State.StartsWith("正在显示登录页")));
        Assert.StartsWith("已总结 0 个栏目，另有 2 个没有总结", place.Ask.StatusText.Text);
        Assert.IsEmpty(place.Requests);
    });

    /// <summary>A platform can answer with an error page of its own. It is no answer to the question.</summary>
    [TestMethod]
    public Task ErrorPagesOfPlatforms_AreNotCounted() => With(async place =>
    {
        Open(place);
        await place.App.Ready(place.App.Deck.Views[1]);
        await place.App.Js(place.App.Deck.Views[1], "document.body.innerText = '综合\\n用户\\n视频\\n直播\\n照片\\n出错了\\n抱歉，服务器出现问题，请重试。\\n重试'");
        place.Ask.QuestionBox.Text = "天气";
        await place.Ask.SummarizeAsync();
        var (x, weibo) = (place.Ask.Answers[0], place.Ask.Answers[1]);
        Assert.AreEqual((false, true, true), (x.HasText, x.IsProblem, weibo.HasText));
        Assert.StartsWith("平台显示出错，没有给出结果", x.State);
        Assert.StartsWith("已总结 1 个栏目，另有 1 个没有总结：X · 主号。", place.Ask.StatusText.Text);
        Assert.IsFalse(place.Service.Requests.Any(r => r.Body.Contains("服务器出现问题")), "its words go to nobody");
    });

    /// <summary>Both belong to the same platform and account, so only the name tells them apart.</summary>
    [TestMethod]
    public Task FileHelper_HasTheNameOfItsColumn() => With(place =>
    {
        Open(place);
        CollectionAssert.AreEqual(new[] { "微信 · 账号 1", "微信文件传输助手 · 账号 1" }, place.Ask.Rows.Select(r => r.Title).ToArray());
        CollectionAssert.AreEqual(place.App.Deck.Views.Select(v => v.DisplayTitle).ToArray(), place.Ask.Rows.Select(r => r.Title).ToArray());
        Preferences.Of(place.App.Services).SetLanguage("en-US");
        CollectionAssert.AreEqual(new[] { "WeChat · 账号 1", "WeChat Files · 账号 1" }, place.Ask.Rows.Select(r => r.Title).ToArray());
        return Task.CompletedTask;
    }, true, ("wechat", "账号 1", "https://wx.qq.com/"), ("wechat", "账号 1", "https://filehelper.weixin.qq.com/"));

    /// <summary>With many columns the buttons used to be below the edge of the window.</summary>
    [TestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public Task Buttons_StayInSight(string language) => With(place =>
    {
        Preferences.Of(place.App.Services).SetLanguage(language);
        Open(place);
        (place.App.Window.Width, place.App.Window.Height) = (1000, 520);
        place.App.Window.UpdateLayout();
        Assert.IsGreaterThan(100, place.Ask.Scroll.ScrollableHeight);
        foreach (var button in new[] { place.Ask.GoButton, place.Ask.SearchButton, place.Ask.SummarizeButton })
            Assert.IsTrue(new Rect(place.Ask.RenderSize).Contains(button.TransformToAncestor(place.Ask).TransformBounds(new Rect(button.RenderSize))), button.Name);
        return Picture(place.App, "assistant-many-" + language);
    }, true, [.. Enumerable.Range(1, 12).Select(i => ("x", "主号", "https://x.com/" + i))]);

    private static readonly (string, (string, string, string)[]) First = ("我的平台", [("x", "主号", "https://x.com/home"), ("wechat", "主号", "https://wx.qq.com/")]);

    /// <summary>One question reaches the platforms of every workspace, also those that were never opened.</summary>
    [TestMethod]
    public Task Question_ReachesAllWorkspaces() => WithWorkspaces(async place =>
    {
        var (app, ask) = (place.App, place.Ask);
        app.Window.Assistant.Toggle();
        app.Window.UpdateLayout();
        CollectionAssert.AreEqual(new[] { "我的平台", "检索" }, ask.Groups.Select(g => g.Workspace).ToArray(), "empty workspaces are left out");
        CollectionAssert.AreEqual(new[] { ("X · 主号", true), ("微信 · 主号", false), ("微博 · 主号", true), ("a.omnideck.test · 甲", false), ("nowhere.invalid · 甲", false) },
            ask.Rows.Select(r => (r.Title, r.IsChecked)).ToArray());
        Assert.AreEqual(((bool?)null, "全选（已勾选 2 / 5）"), (ask.AllBox.IsChecked, ask.AllBox.Content));
        await Picture(app, "assistant-ask-sources");

        ask.QuestionBox.Text = "天气";
        await ask.SearchAsync();
        Assert.StartsWith("已按关键词原样搜索。\r\n已在 2 个栏目中打开搜索页。", ask.StatusText.Text);
        var other = app.Window.Decks.All.Single(d => d != app.Deck);
        await ask.SummarizeAsync(); // at once, without waiting for the search pages
        CollectionAssert.AreEqual(new[] { "综合结论", "X · 主号（我的平台）", "微博 · 主号（检索）" }, ask.Answers.Select(a => a.Title).ToArray());
        Assert.IsTrue(ask.Answers.All(a => a.HasText));
        var weibo = AssistantRuleTests.Asked(place.Requests.Single(r => r.Body.Contains("Page s.weibo.com"))).Text;
        StringAssert.Contains(weibo, "找：?q=天气");
        StringAssert.Contains(weibo, "Posts of s.weibo.com", "posts that are loaded only when they are drawn");
        CollectionAssert.AreEqual(new[] { true, false, false }, other.Views.Select(v => v.Web is not null).ToArray(), "what was not chosen stays closed");
        Assert.DoesNotContain(r => r.Body.Contains("wx.qq.com"), place.Requests);

        // Now everything. What cannot be read is named.
        Ui.Click(ask.AllBox);
        Assert.AreEqual((true, "全选（已勾选 5 / 5）"), (ask.AllBox.IsChecked, ask.AllBox.Content));
        await ask.SummarizeAsync();
        Assert.HasCount(6, ask.Answers);
        var missing = ask.Answers.Single(a => !a.HasText);
        Assert.AreEqual(("nowhere.invalid · 甲（检索）", true), (missing.Title, missing.IsProblem));
        Assert.StartsWith("网页打不开", missing.State);
        Assert.AreEqual("已总结 4 个栏目，另有 1 个没有总结：nowhere.invalid · 甲（检索）。原因见下面对应的栏目。", ask.StatusText.Text);
        Assert.DoesNotContain(r => r.Body.Contains("检索"), place.Requests, "names of workspaces are not sent");
        await Picture(app, "assistant-ask-all");
        Ui.Click(ask.CopyButton);
        StringAssert.Contains(app.System.Copied.Single(), "nowhere.invalid · 甲（检索）\r\n网页打不开");

        Ui.Click(ask.AllBox);
        Assert.IsTrue(ask.Rows.All(r => !r.IsChecked) && ask.AllBox.IsChecked == false);

        // Showing the workspace opens what is still closed, and reloads nothing.
        await app.Js(other.Views[0], "window.mark = 1");
        await WorkspaceManager.Of(app.Services).ShowNumberAsync(3, app.Window);
        Assert.AreEqual((other, Visibility.Visible, new Thickness()), (app.Deck, other.Visibility, other.Margin));
        Assert.AreEqual("1", await app.Js(other.Views[0], "window.mark"));
    }, true, First, ("空的", []), ("检索", [("weibo", "主号", "https://weibo.com/home"), ("a.omnideck.test", "甲", Post), ("nowhere.invalid", "甲", "https://nowhere.invalid/")]));

    /// <summary>A page beside the screen or in the background goes on while it is read, and is paused again afterwards.</summary>
    [TestMethod]
    public Task PausedPages_AreWokenAndPausedAgain() => WithWorkspaces(async place =>
    {
        var (app, ask, before) = (place.App, place.Ask, DeckView.PauseDelay);
        DeckView.PauseDelay = TimeSpan.FromMilliseconds(200);
        try
        {
            app.Window.Assistant.Toggle();
            app.Window.UpdateLayout();
            await WorkspaceManager.Of(app.Services).ShowNumberAsync(2, app.Window);
            var deck = app.Window.Decks.All.Single(d => d != app.Deck);
            var x = deck.Views[0];
            await Ui.Until(() => x.IsPaused, "paused page");
            foreach (var row in ask.Rows) row.IsChecked = row.Title.StartsWith("X");
            ask.QuestionBox.Text = "天气";

            await ask.SearchAsync();
            Assert.IsFalse(x.IsPaused);
            Assert.AreEqual((Visibility.Visible, DeckView.OutOfSight), (deck.Visibility, deck.Margin.Left), "drawn, but outside the window");
            Assert.IsTrue(deck.InBackground && x.Web!.CoreWebView2.IsMuted);
            await Ui.Until(() => x.IsPaused, "paused again", 20);
            Assert.AreEqual((Visibility.Hidden, 0.0), (deck.Visibility, deck.Margin.Left));

            await ask.SummarizeAsync();
            StringAssert.Contains(Sent(place), "Posts of x.com");
            await Ui.Until(() => x.IsPaused, "paused after reading", 20);
            Assert.AreNotEqual(deck, app.Deck, "the workspace on screen stays");
        }
        finally
        {
            DeckView.PauseDelay = before;
        }
    }, true, First, ("检索", [("weibo", "主号", "https://weibo.com/home")]));

    /// <summary>A workspace in another window is read where it is, not opened a second time.</summary>
    [TestMethod]
    public Task OtherWindow_KeepsItsWorkspace() => WithWorkspaces(async place =>
    {
        var (app, ask, manager) = (place.App, place.Ask, WorkspaceManager.Of(place.App.Services));
        var second = await manager.OpenInNewWindowAsync(manager.Store.All()[1].Id, app.Window);
        app.Window.Assistant.Toggle();
        app.Window.UpdateLayout();
        foreach (var row in ask.Rows) row.IsChecked = row.Workspace == "检索";
        ask.QuestionBox.Text = "天气";
        await ask.SearchAsync();
        await ask.SummarizeAsync();
        StringAssert.Contains(Sent(place), "Posts of s.weibo.com");
        Assert.StartsWith("https://s.weibo.com/", second.Deck.Views.Single().CurrentUrl);
        Assert.HasCount(1, app.Window.Decks.All);
        Assert.AreEqual(new Thickness(), second.Deck.Margin);
        second.Close();
    }, true, First, ("检索", [("weibo", "主号", "https://weibo.com/home")]));

    /// <summary>Columns that do not fit into the window are drawn too while they are read.</summary>
    [TestMethod]
    public Task ColumnsBesideTheScreen_AreReadCompletely() => With(async place =>
    {
        var (app, ask) = (place.App, place.Ask);
        app.Window.Assistant.Toggle();
        app.Window.UpdateLayout();
        var last = app.Deck.Views[^1];
        Assert.AreEqual(Visibility.Hidden, last.Visibility);
        foreach (var row in ask.Rows) row.IsChecked = row.ColumnId == last.Column.Id;
        ask.QuestionBox.Text = "天气";
        await ask.SearchAsync();
        await ask.SummarizeAsync();
        StringAssert.Contains(Sent(place), "Posts of s.weibo.com");
        await Ui.Until(() => last.Visibility == Visibility.Hidden, "hidden again");
    }, true, [.. Enumerable.Range(1, 5).Select(i => ("x", "主号", "https://x.com/" + i)), ("weibo", "主号", "https://weibo.com/home")]);

    /// <summary>Reading must leave no trace: the page, its place and what was typed stay the same.</summary>
    [TestMethod]
    public Task Reading_LeavesThePageAlone() => With(async place =>
    {
        var view = place.App.Deck.Views[0];
        const string state = "JSON.stringify([document.documentElement.outerHTML, Object.keys(window).length, scrollY, typed.value, sessionStorage.length, document.activeElement.id])";
        await place.App.Js(view, "typed.focus(); typed.value = 'abc'; scrollTo(0, 300)");
        var before = await place.App.Js(view, state);
        place.App.Window.Assistant.Toggle();
        place.App.Window.UpdateLayout();
        var core = view.Web!.CoreWebView2;
        Assert.IsNotNull(await PageText.ReadPageAsync(core));
        await PageText.ReadPartAsync(core, 30, 30);
        Assert.AreEqual(before, await place.App.Js(view, state));
    });

    [TestMethod]
    public Task PrivateAndSignInPages_AreLeftOut() => With(async place =>
    {
        var (app, ask) = (place.App, place.Ask);
        app.Window.Assistant.Toggle();
        app.Window.UpdateLayout();
        CollectionAssert.AreEqual(new[] { false, true }, ask.Rows.Select(r => r.IsChecked).ToArray());
        Assert.StartsWith("可能有聊天", ask.Rows[0].Note);
        Assert.DoesNotContain(l => l.StartsWith("翻译"), await RightClick(app, app.Deck.Views[1], "document.querySelector('p')", null));

        ask.QuestionBox.Text = "问题";
        await ask.SummarizeAsync();
        Assert.StartsWith("正在显示登录页", ask.Answers.Single().State);
        Assert.IsTrue(ask.Answers.Single().IsProblem);
        Assert.IsEmpty(place.Requests);
        Assert.IsFalse(ask.After.IsVisible);

        // The choice stays while the list is made again.
        ask.Rows[0].IsChecked = true;
        app.Deck.Move(app.Deck.Views[0], 1);
        CollectionAssert.AreEqual(new[] { ("X · 主号", true), ("微信 · 主号", true) }, ask.Rows.Select(r => (r.Title, r.IsChecked)).ToArray());
    }, true, ("wechat", "主号", "https://wx.qq.com/"), ("x", "主号", "https://x.com/i/flow/login"));

    [TestMethod]
    public Task OnePlatformFailing_LeavesTheOthers() => With(async place =>
    {
        place.Service.Answer = r => AssistantRuleTests.Asked(r).Instructions.Contains("X · 主号") ? (429, """{"error":{"message":"slow down"}}""", null) : Answer(r);
        place.App.Window.Assistant.Toggle();
        place.App.Window.UpdateLayout();
        place.Ask.QuestionBox.Text = "问题";
        await place.Ask.SummarizeAsync();
        Assert.HasCount(2, place.Ask.Answers, "one summary needs no comparison");
        Assert.AreEqual("请求太频繁，请稍后再试。（错误 429）\r\n对方的说明：slow down", place.Ask.Answers[0].State);
        Assert.AreEqual("总结：微博 · 主号", place.Ask.Answers[1].Text);
        var log = File.ReadAllText(place.App.Services.Log.CurrentFile);
        StringAssert.Contains(log, "assistant-failed");
        foreach (var secret in new[] { "slow down", "问题", "x.com", FakeAiService.Key }) Assert.DoesNotContain(secret, log);
    });

    [TestMethod]
    public Task Stop_EndsEverything() => With(async place =>
    {
        var gate = new TaskCompletionSource();
        place.Service.Gate = gate.Task;
        place.App.Window.Assistant.Toggle();
        place.App.Window.UpdateLayout();
        place.Ask.QuestionBox.Text = "问题";
        var run = place.Ask.SummarizeAsync();
        await Ui.Until(() => place.Requests.Length == 2, "requests");
        Assert.IsFalse(place.Ask.SummarizeButton.IsEnabled);
        Ui.Click(place.Ask.StopButton);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        gate.SetResult();
        Assert.IsTrue(place.Ask.Answers.All(a => a.State == "已停止。"));
        Assert.IsTrue(place.Ask.SummarizeButton.IsEnabled && !place.Ask.StopButton.IsVisible);
        Assert.HasCount(2, place.Requests);
    });

    [TestMethod]
    public Task MissingInput_IsNamed() => With(async place =>
    {
        var (window, ask) = (place.App.Window, place.Ask);
        window.Assistant.Toggle();
        window.UpdateLayout();
        Assert.IsTrue(place.Panel.NoServiceText.IsVisible && !place.Panel.ServiceRow.IsVisible);
        async Task Expect(string text)
        {
            await ask.SummarizeAsync();
            Assert.AreEqual(text, ask.StatusText.Text);
        }
        await Expect("请先输入问题或关键词。");
        await ask.SearchAsync();
        Assert.AreEqual("请先输入问题或关键词。", ask.StatusText.Text);
        ask.QuestionBox.Text = "问题";
        await Expect("还没有可用的 AI 接口，请先设置密钥和模型。");
        foreach (var row in ask.Rows) row.IsChecked = false;
        await Expect("请至少勾选一个栏目。");
        await ask.SearchAsync();
        Assert.StartsWith("勾选的栏目都不能搜索", ask.StatusText.Text);
        ask.Rows[0].IsChecked = true;
        await Expect("还没有可用的 AI 接口，请先设置密钥和模型。");
        Preferences.Of(place.App.Services).SetLanguage("en-US"); // the message is written again and must still be known as the same one
        Assert.StartsWith("No AI service is ready", ask.StatusText.Text);
        Preferences.Of(place.App.Services).SetLanguage("zh-CN");
        await window.Assistant.TranslateAsync(Sentence, null);
        Assert.AreEqual("还没有可用的 AI 接口，请先设置密钥和模型。", place.Translate.StatusText.Text);
        Assert.AreEqual(Sentence, place.Translate.SourceBox.Text, "the text waits until a service is set up");

        SetUp(place.App.Services, place.Service, "deepseek");
        Assert.IsTrue(place.Panel.ServiceRow.IsVisible && !place.Panel.NoServiceText.IsVisible);
        Assert.AreEqual(("", Visibility.Collapsed), (ask.StatusText.Text, ask.StatusText.Visibility), "the message goes away by itself");
        Assert.AreEqual(("", Visibility.Collapsed), (place.Translate.StatusText.Text, place.Translate.StatusText.Visibility));
        ask.QuestionBox.Text = "";
        await Expect("请先输入问题或关键词。");
        SetUp(place.App.Services, place.Service, "openai");
        Assert.AreEqual("请先输入问题或关键词。", ask.StatusText.Text, "other messages stay");
        await place.Translate.TranslateAsync(explain: true);
        Assert.HasCount(4, place.Translate.Answers);
    }, hasService: false);

    // ---- Panel ----

    [TestMethod]
    public Task Panel_FollowsWorkspaceServiceAndLanguage() => With(async place =>
    {
        var (app, panel) = (place.App, place.Panel);
        app.Window.Favorites.Toggle();
        app.Window.Assistant.Toggle();
        Assert.IsTrue(app.Window.Assistant.IsOpen && !app.Window.Favorites.IsOpen, "one side panel at a time");

        SetUp(app.Services, place.Service, "anthropic");
        Assert.AreEqual("openai", panel.Connection!.Provider.Id);
        panel.Services.SelectedIndex = 1;
        Assert.AreEqual("anthropic", panel.Connection!.Provider.Id);
        SetUp(app.Services, place.Service, "deepseek");
        Assert.AreEqual("anthropic", panel.Connection!.Provider.Id, "the choice stays");
        AiAccess.Of(app.Services).Settings.RemoveKey(AiProviders.Find("anthropic")!);
        Assert.AreEqual("openai", panel.Connection!.Provider.Id, "back to the default");

        var manager = WorkspaceManager.Of(app.Services);
        var id = await manager.CreateAsync("空的", app.Window);
        Assert.HasCount(3, place.Ask.Rows, "the other workspace is still there");
        await app.Deck.AddAsync(app.Services.Accounts.ForSite("x")[0], new Uri("https://x.com/home"));
        Assert.AreEqual("X · 主号（空的）", place.Ask.Rows[^1].FullTitle);
        manager.Rename(id, "新名字");
        Assert.AreEqual("新名字", place.Ask.Groups[^1].Workspace);
        await manager.ShowNumberAsync(1, app.Window);
        Assert.HasCount(4, place.Ask.Rows);
        await manager.DeleteAsync(id);
        Assert.HasCount(3, place.Ask.Rows);
        Assert.IsFalse(place.Ask.NoSources.IsVisible);

        Preferences.Of(app.Services).SetTheme(AppTheme.Dark);
        Preferences.Of(app.Services).SetLanguage("en-US");
        app.Window.UpdateLayout();
        Assert.AreEqual("Weibo · 主号", place.Ask.Rows[2].Title);
        place.Ask.QuestionBox.Text = "Rain?";
        await place.Ask.SummarizeAsync();
        Assert.AreEqual("Overall answer", place.Ask.Answers[0].Title);
        StringAssert.Contains(AssistantRuleTests.Asked(place.Requests[^1]).Instructions, "Answer in English");
        await Picture(app, "assistant-ask-dark");
    });

    /// <summary>The wheel must move the whole page also while the mouse is over an answer.</summary>
    [TestMethod]
    public Task Wheel_ScrollsOverALongAnswer() => With(async place =>
    {
        place.Service.Answer = _ => AssistantRuleTests.Reply(string.Join("\n", Enumerable.Range(1, 80).Select(i => $"第 {i} 行")));
        await place.App.Window.Assistant.TranslateAsync(Sentence, null);
        place.App.Window.UpdateLayout();
        var scroll = place.Translate.Scroll;
        Assert.IsGreaterThan(500, scroll.ScrollableHeight, "the answer is shown in full");
        var text = Ui.Find<TextBox>(place.Translate.Results).First();
        text.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.MouseWheelEvent });
        place.App.Window.UpdateLayout();
        Assert.IsGreaterThan(0, scroll.VerticalOffset);
    });

    [TestMethod]
    public Task Closing_WhileAskingIsQuiet() => With(async place =>
    {
        place.Service.Gate = new TaskCompletionSource().Task;
        place.App.Window.Assistant.Toggle();
        place.App.Window.UpdateLayout();
        place.Ask.QuestionBox.Text = "问题";
        var run = place.Ask.SummarizeAsync();
        await Ui.Until(() => place.Requests.Length > 0, "request");
        place.App.Window.Close();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(File.Exists(place.App.Services.Log.CurrentFile));
    });
}
