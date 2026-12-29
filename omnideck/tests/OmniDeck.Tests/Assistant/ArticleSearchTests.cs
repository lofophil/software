using System.IO;
using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Assistant;
using OmniDeck.App.Columns;
using OmniDeck.App.Library;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Trends;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Settings;
using OmniDeck.Tests.Columns;
using OmniDeck.Tests.Settings;
using OmniDeck.Tests.WeChat;
using Place = OmniDeck.Tests.Assistant.AssistantTests.Place;

namespace OmniDeck.Tests.Assistant;

/// <summary>The articles of WeChat accounts in the real program. Sogou and WeChat are pages on this computer, see <see cref="Articles"/>.</summary>
[TestClass]
public sealed class ArticleSearchTests
{
    private const string Name = "微信公众号 · 主号", Words = "天气 雨";
    private const string AfterTheUser = "https://weixin.sogou.com/weixin?type=2&query=1";

    private static readonly (string, string, string) X = ("x", "主号", "https://x.com/home"), Weibo = ("weibo", "主号", "https://weibo.com/home"),
        Sogou = (Platform.WeChatArticles, "主号", ArticleSearch.StartPage);

    private static Task With(string answer, Func<Place, Task> test, bool hasService = true, params (string, string, string)[] columns)
    {
        Articles.Reset(answer);
        return AssistantTests.With(place =>
        {
            place.App.Window.Assistant.Show();
            place.App.Window.UpdateLayout();
            place.Ask.QuestionBox.Text = Words;
            return test(place);
        }, hasService, columns.Length > 0 ? columns : [X, Weibo, Sogou]);
    }

    private static ColumnView Column(Place place) => place.App.Deck.Views.Single(v => v.Account.Site == Platform.WeChatArticles && ArticleSearch.IsSearchColumn(v.Account.Site, v.Column.HomeUrl));
    private static AnswerRow Answer(Place place) => place.Ask.Answers.Single(a => a.Title == Name);
    private static AiRequest[] Maps(Place place) => [.. place.Service.Requests.Where(AssistantRuleTests.IsMap)];
    private static string Text(AiRequest request) => AssistantRuleTests.Asked(request).Text;

    /// <summary>What the user does: search by hand until the list of articles is there.</summary>
    private static async Task SearchByHand(Place place, string url = AfterTheUser)
    {
        await Column(place).VisitAsync(url);
        await Ui.Until(() => Column(place).CurrentUrl == url, "page the user has opened");
        await place.App.Ready(Column(place));
    }

    private static Task Finished(Place place) => Ui.Until(() => place.Ask.GoButton.IsEnabled && !place.App.Window.Trends.Panel.IsWorking, "end", 40);

    private static async Task Picture(Place place, string name)
    {
        if (Environment.GetEnvironmentVariable("OMNIDECK_SHOTS") is null) return;
        await Task.Delay(600);
        Shots.Write(Shots.Capture(place.App.Window).Picture, name);
    }

    // ---- The search address shows the articles ----

    [TestMethod]
    [DataRow("results")]
    [DataRow("later")]
    public Task Results_AreSummarisedComparedAndDrawn(string answer) => With(answer, async place =>
    {
        Assert.IsTrue(place.Ask.Rows.Single(r => r.Title == Name).IsChecked, "chosen by itself");
        Assert.IsFalse(place.Ask.ArticlesBox.IsVisible);
        await place.Ask.GoAsync();
        await Finished(place);
        CollectionAssert.AreEqual(new[] { "综合结论", "X · 主号", "微博 · 主号", Name }, place.Ask.Answers.Select(a => a.Title).ToArray());
        Assert.EndsWith("已总结 3 个栏目。", place.Ask.StatusText.Text);
        var sent = Text(place.Requests.Single(r => AssistantRuleTests.Asked(r).Instructions.Contains($"\"{Name}\"")));
        foreach (var part in new[] { "1. 标题：寒潮来了", "公众号：气象播报", "日期：昨天", "摘要：全国多地降温。", "2. 标题：下雪前要做的事", "公众号：生活小帮手", "日期：2026年12月26日", "摘要：先检查供暖。" })
            StringAssert.Contains(sent, part);
        Assert.DoesNotContain(Articles.Menu, sent, "only the articles are sent");
        StringAssert.Contains(Text(place.Requests[^1]), $"[{Name}]\n总结：{Name}");
        StringAssert.Contains(Text(Maps(place).Single()), $"[3] {Name}");
        StringAssert.EndsWith(Articles.Asked.Last(), "query=" + Uri.EscapeDataString(Words));
        Assert.IsEmpty(place.App.System.Copied, "nothing has to be done by hand");
        Assert.AreEqual("", Column(place).Steps);
    });

    [TestMethod]
    public Task Nothing_IsSaidAndNotCounted() => With("none", async place =>
    {
        await place.Ask.GoAsync();
        await Finished(place);
        Assert.AreEqual((false, true, false), (Answer(place).HasText, Answer(place).IsProblem, Answer(place).IsWaiting));
        Assert.StartsWith("搜狗没有找到公众号文章", Answer(place).State);
        StringAssert.Contains(place.Ask.StatusText.Text, $"已总结 2 个栏目，另有 1 个没有总结：{Name}。");
        Assert.DoesNotContain(r => r.Body.Contains(Articles.Menu), place.Service.Requests);
        Assert.DoesNotContain(ArticleSearch.StartPage, Articles.Asked.Skip(1), "there is nothing to do by hand");
    });

    // ---- The user has to search by hand ----

    /// <summary>The whole way: the others are finished first, the user searches, and then this platform is added.</summary>
    [TestMethod]
    [DataRow("captcha", "搜狗要求验证")]
    [DataRow("blank", "搜狗没有显示文章列表")]
    [DataRow("menu", "搜狗没有显示文章列表")]
    public Task ByHand_TheOthersFinishAndThisOneIsAddedLater(string answer, string reason) => With(answer, async place =>
    {
        var (ask, trends) = (place.Ask, place.App.Window.Trends.Panel);
        await ask.GoAsync();
        await Finished(place);
        CollectionAssert.AreEqual(new[] { "综合结论", "X · 主号", "微博 · 主号" }, ask.Answers.Where(a => a.HasText).Select(a => a.Title).ToArray());
        StringAssert.Contains(ask.StatusText.Text, $"已总结 2 个栏目，另有 1 个没有总结：{Name}。");
        StringAssert.Contains(ask.StatusText.Text, $"“{Name}”在等你完成搜索");
        Assert.AreEqual("没有读到 1 个栏目：微信公众号 · 主号。", trends.MissingText.Text);
        var view = Column(place);
        await Ui.Until(() => view.CurrentUrl == ArticleSearch.StartPage, "start page of Sogou");
        Assert.HasCount(1, Articles.Asked.Where(a => a.Contains("/iweixin")), "the address is tried once");
        CollectionAssert.AreEqual(new[] { Words }, place.App.System.Copied);

        var row = Answer(place);
        Assert.IsTrue(row.IsWaiting && !row.HasText);
        Assert.StartsWith(reason, row.State);
        foreach (var part in new[] { $"已复制关键词：{Words}", "按 Ctrl+V 粘贴", "切换到“微信”", "点“继续”" })
        {
            StringAssert.Contains(row.State, part);
            StringAssert.Contains(view.Steps, part);
        }
        place.App.Window.UpdateLayout();
        CollectionAssert.IsSubsetOf(new[] { "继续", "显示栏目", "复制关键词" }, Ui.Find<Button>(ask.Results).Where(b => b.IsVisible).Select(b => b.Content as string).ToArray());
        await Picture(place, "articles-waiting-" + answer);
        var before = place.Requests.Length;

        // Too early: a list of ordinary pages is no success either.
        await SearchByHand(place, "https://www.sogou.com/web?query=1");
        row.GoOn!.Execute(null);
        await Finished(place);
        Assert.StartsWith("这个栏目现在显示的不是“微信”文章列表", row.State);
        Assert.IsTrue(row.IsWaiting);
        await SearchByHand(place, "https://www.sogou.com/captcha");
        row.GoOn!.Execute(null);
        await Finished(place);
        Assert.StartsWith("搜狗要求验证", row.State);
        Assert.HasCount(before, place.Requests, "nothing is sent for that");
        Assert.HasCount(1, Maps(place));

        await SearchByHand(place);
        Ui.Click(view.GoOnButton!); // above the page
        await Ui.Until(() => row.HasText, "summary");
        await Finished(place);
        CollectionAssert.AreEqual(new[] { "综合结论", "X · 主号", "微博 · 主号", Name }, ask.Answers.Select(a => a.Title).ToArray());
        Assert.HasCount(before + 2, place.Requests, "only this summary and the overall answer are new");
        var added = Text(place.Requests[before]);
        foreach (var part in new[] { "1. 标题：明天天气转冷", "公众号：城市天气", "日期：2026-12-27", "摘要：气温下降十度，请注意保暖。", "公众号：交通之声", "日期：3小时前" }) StringAssert.Contains(added, part);
        foreach (var name in new[] { "X · 主号", "微博 · 主号", Name }) StringAssert.Contains(Text(place.Requests[^1]), $"[{name}]");
        Assert.HasCount(2, Maps(place));
        StringAssert.Contains(Text(Maps(place)[1]), $"[3] {Name}");
        Assert.EndsWith("已总结 3 个栏目。", ask.StatusText.Text);
        Assert.AreEqual((Visibility.Collapsed, ""), (trends.MissingText.Visibility, view.Steps));
        Assert.DoesNotContain(r => r.Body.Contains("验证码") || r.Body.Contains(Articles.Menu), place.Service.Requests, "pages without articles go to nobody");
        Assert.HasCount(1, place.App.System.Copied);
        Assert.DoesNotContain("天气", File.ReadAllText(place.App.Services.Log.CurrentFile));
    });

    /// <summary>The user is faster than the other platforms. Nothing of theirs is stopped or asked for twice.</summary>
    [TestMethod]
    public Task GoOn_WhileTheOthersAreStillSummarised() => With("captcha", async place =>
    {
        var gate = new TaskCompletionSource();
        place.Service.Gate = gate.Task;
        var run = place.Ask.GoAsync();
        await Ui.Until(() => place.Requests.Length == 2 && Answer(place).IsWaiting, "waiting", 40);
        await SearchByHand(place);
        Answer(place).GoOn!.Execute(null);
        Answer(place).GoOn?.Execute(null); // twice changes nothing
        Assert.StartsWith("其他平台总结完后", Answer(place).State);
        gate.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(40));
        await Finished(place);
        Assert.IsTrue(place.Ask.Answers.All(a => a.HasText));
        Assert.HasCount(4, place.Requests, "three summaries and one overall answer");
        Assert.HasCount(1, Maps(place));
    });

    [TestMethod]
    public Task Stop_WhileAddingLeavesTheStepsOnOffer() => With("captcha", async place =>
    {
        await place.Ask.GoAsync();
        await Finished(place);
        var row = Answer(place);
        // Still not done, and reading takes a moment. Stopping must not lose the way back.
        await SearchByHand(place, "https://www.sogou.com/captcha");
        row.GoOn!.Execute(null);
        Ui.Click(place.Ask.StopButton);
        await Finished(place);
        Assert.IsTrue(row.IsWaiting, row.State);
        Assert.HasCount(3, place.Ask.Answers.Where(a => a.HasText), "what was finished stays");
        await SearchByHand(place);
        row.GoOn!.Execute(null);
        await Ui.Until(() => row.HasText, "summary");
        await Finished(place);
    });

    [TestMethod]
    public Task RemovedKey_IsNotUsedToGoOn() => With("captcha", async place =>
    {
        await place.Ask.GoAsync();
        await Finished(place);
        var before = place.Service.Requests.Count();
        AiAccess.Of(place.App.Services).Settings.RemoveKey(AiProviders.Find("openai")!);
        await SearchByHand(place);
        Answer(place).GoOn!.Execute(null);
        Assert.StartsWith("还没有可用的 AI 接口", place.Ask.StatusText.Text);
        Assert.IsTrue(Answer(place).IsWaiting);
        Assert.HasCount(before, place.Service.Requests);
    });

    [TestMethod]
    public Task OnlySearch_SaysWhatToDoAndSummarizeReadsIt() => With("captcha", async place =>
    {
        await place.Ask.SearchAsync();
        await Ui.Until(() => place.Ask.StatusText.Text.Contains($"“{Name}”要请你自己搜索"), "message", 30);
        var view = Column(place);
        StringAssert.Contains(view.Steps, "点“只总结”");
        Assert.IsNull(view.GoOnButton, "there is no answer to add it to");
        CollectionAssert.AreEqual(new[] { Words }, place.App.System.Copied);
        await SearchByHand(place);
        await place.Ask.SummarizeAsync();
        await Finished(place);
        Assert.IsTrue(Answer(place).HasText);
        Assert.AreEqual(("", "已总结 3 个栏目。"), (view.Steps, place.Ask.StatusText.Text));
        Assert.HasCount(1, Articles.Asked.Where(a => a.Contains("/iweixin")));
    });

    /// <summary>The next search tries the direct address again, and what was asked for before is over.</summary>
    [TestMethod]
    public Task NextSearch_BeginsWithTheAddressAgain() => With("captcha", async place =>
    {
        await place.Ask.GoAsync();
        await Finished(place);
        var before = Answer(place);
        Articles.Answer = "results";
        place.Ask.QuestionBox.Text = "停课";
        await place.Ask.SearchAsync();
        Assert.AreEqual((false, "已开始新的搜索，没有总结。"), (before.IsWaiting, before.State));
        Assert.AreEqual("", Column(place).Steps);
        await place.Ask.SummarizeAsync();
        await Finished(place);
        Assert.IsTrue(Answer(place).HasText);
        CollectionAssert.AreEqual(new[] { Words }, place.App.System.Copied, "not needed this time");
    });

    [TestMethod]
    public Task SwitchedOff_NothingIsCopiedByItself() => With("captcha", async place =>
    {
        var settings = new SettingsWindow(place.App.Services) { Owner = place.App.Window, ShowActivated = false };
        settings.Show();
        Assert.IsTrue(settings.CopySwitch.IsChecked);
        Ui.Click(settings.CopySwitch);
        settings.Close();
        await place.Ask.GoAsync();
        await Finished(place);
        Assert.IsEmpty(place.App.System.Copied);
        var row = Answer(place);
        StringAssert.Contains(row.State, $"\r\n关键词：{Words}\r\n");
        row.CopyWords!.Execute(null);
        CollectionAssert.AreEqual(new[] { Words }, place.App.System.Copied, "a click still copies");
        Preferences.Of(place.App.Services).SetLanguage("en-US");
        StringAssert.Contains(row.State, "Sogou asks for a check.");
        StringAssert.Contains(Column(place).Steps, "Sogou asks for a check.");
    });

    /// <summary>With WeChat docked, the words of every search can be pasted there, unless the user does not want that.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task DockedWeChat_GetsAPromptAfterTheSearch(bool copies) => With("captcha", async place =>
    {
        using var standIn = await StandIn.StartAsync(140, 120, 957, 648);
        StandIn.Offer(standIn);
        var (app, dock) = (place.App, place.App.Window.WeChat);
        dock.Open();
        await WeChatDockTests.Aligned(app, standIn);
        Preferences.Of(app.Services).CopiesWords = copies;
        var usual = dock.Panel.Hint;
        await place.Ask.GoAsync();
        await Finished(place);
        app.Window.UpdateLayout();
        CollectionAssert.AreEqual(copies ? new[] { Words } : [], app.System.Copied, "once, although Sogou needs them too");
        Assert.AreEqual((copies ? "已复制关键词。在微信搜索框按 Ctrl+V 和回车。" : usual, copies), (dock.Panel.Hint, dock.Panel.ToFrontButton.IsVisible));
        Assert.IsTrue(WeChatDockTests.IsAligned(app, standIn));
        await dock.UndockAsync();
        app.System.Copied.Clear();
        Articles.Answer = "results";
        await place.Ask.SearchAsync();
        await Finished(place);
        Assert.IsEmpty(app.System.Copied, "without WeChat there is nothing to paste");
    });

    [TestMethod]
    public Task ShowColumn_LeadsToItFromAnotherWorkspace() => With("captcha", async place =>
    {
        await place.Ask.GoAsync();
        await Finished(place);
        var manager = WorkspaceManager.Of(place.App.Services);
        var deck = place.App.Deck;
        await manager.CreateAsync("另一个", place.App.Window);
        Assert.AreNotEqual(deck, place.App.Deck);
        Answer(place).ShowColumn!.Execute(null);
        await Ui.Until(() => place.App.Deck == deck && deck.Current == Column(place), "column");
        place.App.Window.UpdateLayout();
        Assert.AreEqual(Visibility.Visible, Column(place).Visibility);
        await Picture(place, "articles-column");
    });

    // ---- Users of earlier versions ----

    [TestMethod]
    public Task Upgrade_TheFirstSearchAddsTheColumn() => With("results", async place =>
    {
        var (ask, app) = (place.Ask, place.App);
        Preferences.Of(app.Services).AddsArticles = true; // as it is without any setting
        ask.QuestionBox.Text = "";
        app.Window.Assistant.Toggle();
        app.Window.Assistant.Toggle();
        app.Window.UpdateLayout();
        Assert.AreEqual((true, true), (ask.ArticlesBox.IsVisible, ask.ArticlesBox.IsChecked));
        await Picture(place, "articles-upgrade");
        var before = app.Services.Columns.Columns(app.Deck.WorkspaceId);
        var current = app.Deck.Current;
        await ask.GoAsync();
        Assert.HasCount(2, app.Deck.Views, "not before there is something to search for");

        ask.QuestionBox.Text = Words;
        await ask.GoAsync();
        await Finished(place);
        var after = app.Services.Columns.Columns(app.Deck.WorkspaceId);
        CollectionAssert.AreEqual(before, after.Take(2).ToList(), "nothing else has changed");
        Assert.AreEqual((3, ArticleSearch.StartPage, current), (after.Count, after[2].HomeUrl, app.Deck.Current));
        Assert.IsTrue(Answer(place).HasText);
        Assert.IsFalse(ask.ArticlesBox.IsVisible);
        await ask.SearchAsync();
        Assert.HasCount(3, app.Deck.Views, "only one");
    }, columns: [X, Weibo]);

    [TestMethod]
    public Task Upgrade_TheUserCanSayNo() => With("results", async place =>
    {
        Preferences.Of(place.App.Services).AddsArticles = true;
        place.App.Window.Assistant.Toggle();
        place.App.Window.Assistant.Toggle();
        place.App.Window.UpdateLayout();
        Ui.Click(place.Ask.ArticlesBox);
        Assert.IsFalse(Preferences.Of(place.App.Services).AddsArticles, "remembered for the next start");
        await place.Ask.SearchAsync();
        Assert.HasCount(2, place.App.Deck.Views);
        Assert.IsEmpty(Articles.Asked);
    }, columns: [X, Weibo]);

    // ---- Articles ----

    [TestMethod]
    public Task Article_OpensInAColumnOfItsOwn() => With("results", async place =>
    {
        var (app, search) = (place.App, Column(place));
        await SearchByHand(place);
        await TestApp.Gesture(search.Web!.CoreWebView2, "document.getElementById('one').click()");
        await Ui.Until(() => app.Deck.Views.Count == 4, "column with the article");
        var article = app.Deck.Views[3];
        await Ui.Until(() => article.CurrentUrl == "https://mp.weixin.qq.com/s/1", "article");
        Assert.AreEqual((search.Account, "公众号文章 · 主号"), (article.Account, article.DisplayTitle), "with the cookies of the search");
        Assert.AreEqual(AfterTheUser, search.CurrentUrl);
        Assert.IsEmpty(app.System.Opened, "not in another browser");
        Assert.IsNull(article.SignInUrl);

        // It can be summarised and saved like any page, but a search does not take it away.
        var row = place.Ask.Rows.Single(r => r.ColumnId == article.Column.Id);
        Assert.AreEqual(("公众号文章 · 主号", false, false), (row.Title, row.IsChecked, row.CanSearch));
        foreach (var other in place.Ask.Rows) other.IsChecked = other == row;
        await place.Ask.SearchAsync();
        Assert.StartsWith("勾选的栏目都不能搜索", place.Ask.StatusText.Text);
        await place.Ask.SummarizeAsync();
        StringAssert.Contains(Text(place.Requests.Single()), "文章的正文，说的是明天的天气。");
        var favorites = FavoriteService.Of(app.Services);
        Assert.AreEqual("wechat", favorites.Store.Save(new Uri(article.CurrentUrl), "文章", null, "").Site);
    });

    [TestMethod]
    public Task OtherPagesOfSogou_StayInTheirColumn() => With("results", async place =>
    {
        var search = Column(place);
        await SearchByHand(place, ArticleSearch.StartPage);
        await TestApp.Gesture(search.Web!.CoreWebView2, "document.getElementById('wechat').click()");
        await Ui.Until(() => search.CurrentUrl == AfterTheUser, "the part for WeChat, over a secure connection");
        Assert.HasCount(3, place.App.Deck.Views);
        Assert.IsEmpty(place.App.System.Opened);
    });

    /// <summary>There is nothing to sign in to.</summary>
    [TestMethod]
    public Task Column_OffersNoSignIn() => With("results", place =>
    {
        var menu = Column(place).BuildMenu();
        Assert.DoesNotContain("登录", menu.Items.OfType<MenuItem>().Select(i => i.Header as string));
        var model = new AddColumnModel(place.App.Services.Accounts, Texts.Get, Texts.SiteName);
        model.Choice = model.Choices.Single(c => c.Site == Platform.WeChatArticles);
        model.UseNew = true;
        Assert.AreEqual((false, false, ArticleSearch.StartPage), (model.CanSignInFirst, model.OpensSignIn, model.UrlText));
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task Hints_SayWhatIsNotSearched() => With("results", place =>
    {
        foreach (var (language, chats, moments) in new[] { ("zh-CN", "聊天记录", "朋友圈"), ("en-US", "chats", "Moments") })
        {
            Preferences.Of(place.App.Services).SetLanguage(language);
            foreach (var key in new[] { "Ask.Hint", "WeChat.About", "Settings.PrivacyWeChat" })
            {
                Assert.Contains(chats, Texts.Get(key), StringComparison.OrdinalIgnoreCase);
                Assert.Contains(moments, Texts.Get(key));
            }
            StringAssert.Contains(Texts.Get("Ask.WordsChinese"), Texts.SiteName(Platform.WeChatArticles));
        }
        return Task.CompletedTask;
    });
}
