using System.IO;
using System.Text.Json;
using OmniDeck.App.Columns;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;
using OmniDeck.Core.Settings;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Assistant;

/// <summary>What a page of Sogou is, what stands in a list of articles, and which pages are only errors. Without a window.</summary>
[TestClass]
public sealed class ArticleRuleTests
{
    private const string Search = "https://www.sogou.com/iweixin?tab=weixin_vertical&query=1";

    [TestMethod]
    public void Platform_IsBuiltInAndSearchedInChinese()
    {
        var platform = Platform.BySite(Platform.WeChatArticles)!;
        Assert.AreEqual("https://www.sogou.com/iweixin?tab=weixin_vertical&query=%E5%A4%A9%E6%B0%94%20%26%20%E9%9B%A8", SearchPages.For(platform.Site, " 天气 & \n雨"));
        Assert.IsTrue(SearchPages.IsChinese(platform.Site));
        Assert.IsFalse(platform.HasSignIn);
        Assert.HasCount(1, Platform.All.Where(p => !p.HasSignIn));
        Assert.DoesNotContain(platform, Platform.OpenedAtFirst);
        Assert.AreEqual("wechat", Platform.SiteOf(new Uri("https://mp.weixin.qq.com/s/1")), "articles copied from WeChat stay where they were");
    }

    [TestMethod]
    [DataRow(Search, "随便什么", 3, ArticlePage.Results)]
    [DataRow("https://weixin.sogou.com/weixin?type=2&query=1", "随便什么", 1, ArticlePage.Results)]
    [DataRow(Search, "抱歉，没有找到相关的文章", 0, ArticlePage.None)]
    [DataRow(Search, "", 0, ArticlePage.Blank)]
    [DataRow(Search, " \n ", 0, ArticlePage.Blank)]
    [DataRow(Search, "网页 微信 图片", 0, ArticlePage.Blank)]
    [DataRow("about:blank", "", 0, ArticlePage.Blank)]
    [DataRow("https://www.sogou.com/captcha?from=1", "", 0, ArticlePage.Captcha)]
    [DataRow("https://www.sogou.com/captcha", "随便什么", 5, ArticlePage.Captcha)]
    [DataRow("https://weixin.sogou.com/antispider/?from=1", "随便什么", 0, ArticlePage.Captcha)]
    [DataRow(Search, "请输入验证码", 0, ArticlePage.Captcha)]
    [DataRow(Search, "一篇讲“请输入验证码”的文章", 2, ArticlePage.Results)]
    [DataRow("https://www.sogou.com/", "网页 微信 图片", 0, ArticlePage.Other)]
    [DataRow("https://www.sogou.com/web?query=1", "没有找到", 0, ArticlePage.Other)]
    [DataRow("https://www.sogou.com/captchas", "网页", 0, ArticlePage.Other)]
    public void Page_IsJudged(string url, string text, int articles, ArticlePage expected) => Assert.AreEqual(expected, ArticleSearch.Judge(url, text, articles));

    [TestMethod]
    [DataRow("https://mp.weixin.qq.com/s/abc", true)]
    [DataRow("https://mp.weixin.qq.com/s?src=11&timestamp=1", true)]
    [DataRow("https://weixin.sogou.com/link?url=1", true)]
    [DataRow("https://mp.weixin.qq.com/cgi-bin/home", false)]
    [DataRow("https://www.sogou.com/web?query=1", false)]
    [DataRow("https://mp.weixin.qq.com.evil.example/s/1", false)]
    [DataRow("https://notsogou.com/link?url=1", false)]
    public void Article_IsKnownByItsAddress(string url, bool expected) => Assert.AreEqual(expected, ArticleSearch.IsArticle(url));

    private static string Json(string title, string account, params string[] lines) => JsonSerializer.Serialize(new[] { new { title, account, lines } });

    [TestMethod]
    [DataRow("城市天气", "2026-12-27", "明天转冷|气温下降十度。|城市天气 2026-12-27", "", DisplayName = "account and date on one line")]
    [DataRow("城市天气", "3小时前", "明天转冷|气温下降十度。|城市天气|3小时前", "", DisplayName = "account before the date")]
    [DataRow("城市天气", "昨天", "明天转冷|气温下降十度。|昨天|城市天气", "", DisplayName = "account after the date")]
    [DataRow("城市天气", "12月27日", "明天转冷|气温下降十度。|城市天气|12月27日", "城市天气", DisplayName = "account marked by the page")]
    [DataRow("", "2026年12月27日", "明天转冷|气温下降十度。|2026年12月27日", "", DisplayName = "no account")]
    [DataRow("", "", "明天转冷|气温下降十度。", "", DisplayName = "neither")]
    public void Articles_KeepTitleAccountDateAndAbstract(string account, string date, string lines, string marked)
    {
        var article = ArticleSearch.Parse(Json("明天转冷", marked, lines.Split('|'))).Single();
        Assert.AreEqual(new FoundArticle("明天转冷", account, date, "气温下降十度。"), article);
        var text = ArticleSearch.Write([article]);
        Assert.StartsWith("1. 标题：明天转冷", text);
        Assert.AreEqual(account.Length > 0, text.Contains("\n公众号：城市天气"));
        Assert.AreEqual(date.Length > 0, text.Contains("\n日期：" + date));
        StringAssert.Contains(text, "\n摘要：气温下降十度。");
    }

    /// <summary>Whatever cannot be told apart stays in the abstract.</summary>
    [TestMethod]
    public void Articles_LoseNoWords()
    {
        var article = ArticleSearch.Parse(Json("标题", "", "标题", "2026-12-01 起，新规定开始实行，请大家提前安排好自己的时间。", "一个没有标点的短行", "新闻早知道 · 2026-12-27", "阅读 100")).Single();
        Assert.AreEqual(("新闻早知道", "2026-12-27"), (article.Account, article.Date));
        foreach (var part in new[] { "2026-12-01 起", "一个没有标点的短行", "阅读 100" }) StringAssert.Contains(article.Abstract, part);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("{}")]
    [DataRow("[1,null,{\"title\":\" \"},{\"title\":3}]")]
    [DataRow("[{")]
    public void Articles_InAnotherFormAreNone(string? json) => Assert.IsEmpty(ArticleSearch.Parse(json));

    // ---- New windows ----

    [TestMethod]
    [DataRow("http://mp.weixin.qq.com/s?id=1", "wechat_articles", true, NewWindowAction.Column)]
    [DataRow("https://weixin.sogou.com/link?url=1", "wechat_articles", true, NewWindowAction.Column)]
    [DataRow("https://weixin.sogou.com/weixin?type=2", "wechat_articles", true, NewWindowAction.Here)]
    [DataRow("https://www.example.com/", "wechat_articles", true, NewWindowAction.External)]
    [DataRow("https://mp.weixin.qq.com/s?id=1", "wechat_articles", false, NewWindowAction.Ignore)]
    [DataRow("https://mp.weixin.qq.com/s?id=1", "weibo", true, NewWindowAction.External)]
    [DataRow("https://www.sogou.com/web", "sogou.com", true, NewWindowAction.External)]
    public void NewWindow_ArticlesStayInTheApp(string url, string site, bool isUser, NewWindowAction expected)
    {
        Assert.AreEqual(expected, NewWindowRule.Decide(url, hasSizeOrPosition: false, isUser, 0, site));
        Assert.AreEqual("https", NewWindowRule.Secure(url).Scheme);
    }

    [TestMethod]
    public void NewWindow_AddressKeepsItsWordsWhenItIsSecured() =>
        Assert.AreEqual("https://mp.weixin.qq.com/s?src=11&signature=a*b%2Bc", NewWindowRule.Secure("http://mp.weixin.qq.com/s?src=11&signature=a*b%2Bc").AbsoluteUri);

    // ---- Pages that are only errors ----

    [TestMethod]
    [DataRow("综合\n用户\n视频\n直播\n照片\n出错了\n抱歉，服务器出现问题，请重试。\n重试", true)] // TikTok, December 2026
    [DataRow("Something went wrong. Try reloading.\nRetry", true)]
    [DataRow("首页\n發生錯誤\n重試", true)]
    [DataRow("You\u2019ve been blocked by network security.", true)]
    [DataRow("", false)]
    [DataRow("天气预报：明天有雨", false)]
    [DataRow("小林\n昨天\n我的电脑出错了，谁知道怎么办？\n小周\n今天\n先重启一次，再看一看是什么提示，然后把提示的文字发给我，我帮你查一查，也可以去店里问一问，一般半天就能修好，不用太担心，带上保修卡和发票，周末店里人比较多，最好早一点去排队。", false)]
    public void ErrorPage_IsRecognised(string text, bool expected) => Assert.AreEqual(expected, ErrorPages.IsOnlyError(text));

    [TestMethod]
    public void ErrorPage_WithPostsIsNoErrorPage() => Assert.IsFalse(ErrorPages.IsOnlyError("出错了\n重试\n" + new string('字', 700)));

    // ---- Data from before ----

    /// <summary>Who has added Sogou as an address of their own keeps it exactly as it was.</summary>
    [TestMethod]
    public void Upgrade_LeavesASogouColumnAlone()
    {
        var folder = TestApp.NewFolder();
        using var db = Database.Open(Path.Combine(folder, "omnideck.db"));
        var (accounts, columns) = (new AccountStore(db), new ColumnStore(db));
        var account = accounts.Create("sogou.com", "主号");
        var column = columns.Add(columns.AddWorkspace("w"), account.Id, "https://www.sogou.com/");
        SiteUpgrade.Apply(db, new AppLog(Path.Combine(folder, "logs")));
        Assert.AreEqual(account, accounts.Find(account.Id));
        Assert.AreEqual(column, columns.Column(column.Id));
    }

    [TestMethod]
    public void Settings_AreOnUntilTheUserTurnsThemOff()
    {
        using var db = Database.Open(Path.Combine(TestApp.NewFolder(), "omnideck.db"));
        var settings = new AppSettings(db);
        Assert.IsTrue(settings.CopiesWords && settings.AddsArticles);
        (settings.CopiesWords, settings.AddsArticles) = (false, false);
        Assert.IsFalse(new AppSettings(db).CopiesWords || new AppSettings(db).AddsArticles);
    }
}
