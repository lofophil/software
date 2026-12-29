using System.Globalization;
using System.IO;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Columns;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.Tests.Columns;

/// <summary>The built-in platforms: their list, their sign-in entry, and accounts from before a site was built in.</summary>
[TestClass]
public sealed class PlatformTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void Platforms_AreConsistent()
    {
        Assert.AreEqual(Platform.All.Count, Platform.All.Select(p => p.Site).Distinct().Count());
        CollectionAssert.IsSubsetOf(new[] { "youtube", "wechat", "qzone", "weibo", "xiaohongshu" }, Platform.All.Select(p => p.Site).ToList());
        foreach (var platform in Platform.All)
        {
            Assert.IsTrue(UrlRule.TryParse(platform.HomeUrl, out var home), platform.Site);
            Assert.AreEqual(platform.Site, Platform.SiteOf(home));
            Assert.IsTrue(UrlRule.TryParse(platform.SignInUrl, out var signIn), platform.Site);
            Assert.IsTrue(platform.SignInUrl == platform.HomeUrl || SignInPages.Contains(signIn), platform.Site);
            Assert.IsFalse(SignInPages.Contains(home), "the start page is not only for signing in: " + platform.Site);
            Assert.IsGreaterThan(4.5, ContrastToWhite(platform.Color), "letter on the tile of " + platform.Site);
        }
    }

    private static double ContrastToWhite(string color)
    {
        double Part(int at)
        {
            var c = int.Parse(color.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 1.05 / (0.2126 * Part(1) + 0.7152 * Part(3) + 0.0722 * Part(5) + 0.05);
    }

    [TestMethod]
    [DataRow("https://m.youtube.com/watch?v=1", "youtube")]
    [DataRow("https://youtu.be/1", "youtube")]
    [DataRow("https://notyoutube.com/", "notyoutube.com")]
    [DataRow("https://mp.weixin.qq.com/s/1", "wechat")]
    [DataRow("https://user.qzone.qq.com/1", "qzone")]
    [DataRow("https://news.qq.com/", "news.qq.com")]
    [DataRow("https://m.weibo.cn/", "weibo")]
    [DataRow("https://xhslink.com/a", "xiaohongshu")]
    [DataRow("https://www.rednote.com/explore", "xiaohongshu")] // where the site sends visitors outside China
    [DataRow("https://www.threads.net/", "threads")]
    public void Site_OfTheNewPlatforms(string url, string site) => Assert.AreEqual(site, Platform.SiteOf(new Uri(url)));

    /// <summary>These open without a size. In the default browser the sign-in would not reach the column.</summary>
    [TestMethod]
    [DataRow("https://accounts.google.com/v3/signin/identifier?x=1", true, NewWindowAction.Popup)]
    [DataRow("https://open.weixin.qq.com/connect/qrconnect?appid=1", true, NewWindowAction.Popup)]
    [DataRow("https://xui.ptlogin2.qq.com/cgi-bin/xlogin", true, NewWindowAction.Popup)]
    [DataRow("https://www.facebook.com/v19.0/dialog/oauth", true, NewWindowAction.Popup)]
    [DataRow("https://www.facebook.com/dialog/oauth?client_id=1", true, NewWindowAction.Popup)]
    [DataRow("https://www.zhihu.com/signin?next=%2F", true, NewWindowAction.Popup)]
    [DataRow("https://x.com/i/jf/onboarding/web?mode=login", true, NewWindowAction.Popup)]
    [DataRow("https://www.linkedin.com/uas/login?session_redirect=1", true, NewWindowAction.Popup)]
    [DataRow("https://x.com/i/bookmarks", true, NewWindowAction.External)]
    [DataRow("https://accounts.google.com/x", false, NewWindowAction.Ignore)]
    [DataRow("http://accounts.google.com/x", true, NewWindowAction.External)]
    [DataRow("https://accounts.google.com.evil.example/", true, NewWindowAction.External)]
    [DataRow("https://www.tiktok.com/loginsample", true, NewWindowAction.External)]
    [DataRow("https://www.youtube.com/watch?v=1", true, NewWindowAction.External)]
    public void NewWindow_SignInPagesStayInTheApp(string uri, bool user, NewWindowAction expected) =>
        Assert.AreEqual(expected, NewWindowRule.Decide(uri, hasSizeOrPosition: false, user, openPopups: 0));

    // ---- Accounts from before a site was built in ----

    private static void WithDatabase(Action<Database, AppLog> test)
    {
        var folder = TestApp.NewFolder();
        using (var db = Database.Open(Path.Combine(folder, "omnideck.db"))) test(db, new AppLog(Path.Combine(folder, "logs")));
        Directory.Delete(folder, recursive: true);
    }

    [TestMethod]
    public void Upgrade_MovesCustomAccountsAndFavoritesToThePlatform() => WithDatabase((db, log) =>
    {
        var accounts = new AccountStore(db);
        var columns = new ColumnStore(db);
        var workspace = columns.AddWorkspace("w");
        var x = accounts.Create("x", "主号");
        var other = accounts.Create("example.com", "主号");
        var first = accounts.Create("youtube.com", "主号");
        var second = accounts.Create("m.youtube.com", "主号");
        var column = columns.Add(workspace, first.Id, "https://www.youtube.com/feed/subscriptions");
        var favorite = db.Insert("INSERT INTO favorites(url, title, site, account_id, created_at) VALUES('https://youtube.com/1', '一段视频', 'youtube.com', $a, '2026-01-01')", ("$a", first.Id));

        SiteUpgrade.Apply(db, log);

        Assert.AreEqual(first with { Site = "youtube" }, accounts.Find(first.Id), "the login (profile) must stay");
        Assert.AreEqual(second with { Site = "youtube", Name = "主号 (2)" }, accounts.Find(second.Id));
        Assert.AreEqual(x, accounts.Find(x.Id));
        Assert.AreEqual(other, accounts.Find(other.Id));
        Assert.AreEqual(column, columns.Column(column.Id));
        Assert.AreEqual("youtube", db.Scalar<string>("SELECT site FROM favorites WHERE id=$id", ("$id", favorite)));
        Assert.AreEqual(1, db.Scalar<long>("SELECT COUNT(*) FROM favorites_fts WHERE favorites_fts MATCH '\"段视频\"'"));
        using (var backup = Database.Open(CopyOfBackup(db)))
            Assert.HasCount(1, new AccountStore(backup).ForSite("youtube.com"), "the backup shows the state before");

        var before = accounts.All();
        SiteUpgrade.Apply(db, log);
        CollectionAssert.AreEqual(before, accounts.All(), "the second start changes nothing");
        Assert.IsFalse(File.Exists(log.CurrentFile));
    });

    private static string CopyOfBackup(Database db)
    {
        var copy = db.FilePath + ".copy";
        File.Copy(Database.BackupOf(db.FilePath), copy);
        return copy;
    }

    [TestMethod]
    public void Upgrade_WithoutABackupChangesNothing() => WithDatabase((db, log) =>
    {
        var accounts = new AccountStore(db);
        var account = accounts.Create("youtube.com", "主号");
        db.BackUp();
        using (File.Open(Database.BackupOf(db.FilePath), FileMode.Open, FileAccess.Read, FileShare.None)) SiteUpgrade.Apply(db, log);
        Assert.AreEqual(account, accounts.Find(account.Id));
        StringAssert.Contains(File.ReadAllText(log.CurrentFile), "site-upgrade-failed");
        SiteUpgrade.Apply(db, log);
        Assert.AreEqual("youtube", accounts.Find(account.Id)!.Site);
    });

    [TestMethod]
    public void Upgrade_LongNamesStayWithinTheLimit() => WithDatabase((db, log) =>
    {
        var accounts = new AccountStore(db);
        var name = new string('长', AccountStore.MaxNameLength);
        accounts.Create("youtube.com", name);
        accounts.Create("m.youtube.com", name);
        SiteUpgrade.Apply(db, log);
        var names = accounts.ForSite("youtube").ConvertAll(a => a.Name);
        Assert.AreEqual(2, names.Distinct().Count());
        Assert.IsTrue(names.TrueForAll(n => n.Length <= AccountStore.MaxNameLength));
    });

    // ---- The sign-in entry, on local pages that stand in for the real addresses ----

    /// <summary>Answers every address of YouTube, Google and WeChat inside the test. Nothing reaches the internet.</summary>
    private static void ServePlatforms(AppServices services) => services.Web.PageCreated += core =>
    {
        foreach (var filter in new[] { "https://www.youtube.com/*", "https://accounts.google.com/*", "https://wx.qq.com/*" })
            core.AddWebResourceRequestedFilter(filter, CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            var uri = new Uri(e.Request.Uri);
            if (uri.Host.EndsWith("omnideck.test")) return;
            e.Response = core.Environment.CreateWebResourceResponse(
                new MemoryStream("<!doctype html><meta charset=utf-8><title>本机替代页</title><p>本机替代页"u8.ToArray()), 200, "OK", "Content-Type: text/html; charset=utf-8");
        };
    };

    private static Task With((string, string, string)[] columns, Func<TestApp, Task> test) => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, columns);
        var app = await TestApp.StartAsync(folder, ServePlatforms);
        try
        {
            await test(app);
        }
        finally
        {
            await app.CloseAsync();
            Texts.Apply(Texts.DefaultLanguage);
        }
    });

    private static readonly (string, string, string)[] YouTubeAndTestPage =
        [("youtube", "主号", "https://www.youtube.com/"), ("a.omnideck.test", "主号", TestApp.A)];

    private static MenuItem? SignInEntry(ColumnView view) =>
        view.BuildMenu().Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == Texts.Get("Column.SignIn"));

    [TestMethod]
    public Task SignIn_MenuOpensThePageInTheSameColumnAndAccount() => With(YouTubeAndTestPage, async app =>
    {
        var (youTube, custom) = (app.Deck.Views[0], app.Deck.Views[1]);
        Assert.IsNull(SignInEntry(custom), "no sign-in page is known for a custom address");
        var profile = youTube.Web!.CoreWebView2.Profile.ProfileName;
        Ui.Click(SignInEntry(youTube)!);
        await Ui.Until(() => youTube.CurrentUrl.StartsWith("https://accounts.google.com/ServiceLogin?service=youtube"), "sign-in page");
        Assert.AreEqual(profile, youTube.Web!.CoreWebView2.Profile.ProfileName);
        Assert.AreEqual("https://www.youtube.com/", app.Services.Columns.Column(youTube.Column.Id)!.HomeUrl, "the next start opens YouTube again");
        Assert.IsEmpty(app.System.Opened);
    });

    [TestMethod]
    public Task SignIn_InANewWindowWithoutASizeKeepsTheAccount() => With(YouTubeAndTestPage, async app =>
    {
        var custom = app.Deck.Views[1];
        await TestApp.Gesture(custom.Web!.CoreWebView2, "void window.open('https://accounts.google.com/signin')");
        await Ui.Until(() => app.Services.Popups is [{ Web: not null }], "sign-in window");
        var popup = app.Services.Popups[0];
        await Ui.Until(() => popup.Title == "https://accounts.google.com", "address in the title");
        Assert.AreEqual(custom.Account.Profile, popup.Web!.CoreWebView2.Profile.ProfileName);
        Assert.IsEmpty(app.System.Opened);
    });

    [TestMethod]
    public Task SignIn_NewColumnStartsOnTheSignInPageOnce() => With(YouTubeAndTestPage, async app =>
    {
        var model = new AddColumnModel(app.Services.Accounts, Texts.Get, Texts.SiteName);
        model.Choice = model.Choices.Single(c => c.Site == "youtube");
        Assert.IsFalse(model.OpensSignIn, "the existing account may be signed in already");
        model.UseNew = true;
        Assert.IsTrue(model.OpensSignIn);
        var dialog = new AddColumnWindow(model) { Owner = app.Window, ShowActivated = false };
        var box = (CheckBox)dialog.FindName("SignInBox");
        dialog.Show();
        await Ui.Until(() => box.IsVisible && box.IsChecked == true, "offer to sign in");
        Shots.Save(dialog, "add-column-youtube");
        model.UseNew = false;
        Assert.IsFalse(box.IsVisible);
        model.UseNew = true;
        dialog.Close();
        var (account, url) = model.Commit();
        var added = await app.Deck.AddAsync(account, url, signInFirst: model.OpensSignIn);
        await Ui.Until(() => added.CurrentUrl.StartsWith("https://accounts.google.com/"), "sign-in page");
        Assert.AreEqual("https://www.youtube.com/", added.Column.HomeUrl);
        Assert.AreNotEqual(app.Deck.Views[0].Account.Profile, added.Account.Profile);

        model.SignInFirst = false;
        Assert.IsFalse(model.OpensSignIn);
        model.SignInFirst = true;
        model.Choice = model.Choices[^1];
        Assert.IsFalse(model.OpensSignIn, "custom address");
    });

    /// <summary>The empty page that every column starts with used to be reloaded instead, and the column stayed empty.</summary>
    [TestMethod]
    public Task Refresh_BeforeTheFirstPageArrives_StillOpensIt() => With(YouTubeAndTestPage, async app =>
    {
        var added = await app.Deck.AddAsync(app.Deck.Views[1].Account, new Uri(TestApp.A));
        Assert.AreEqual("about:blank", added.Web!.CoreWebView2.Source);
        added.Refresh();
        await app.Ready(added);
        Assert.AreEqual(TestApp.A, added.CurrentUrl);
        Assert.AreEqual("测试网页", added.Web.CoreWebView2.DocumentTitle);
    });

    [TestMethod]
    public Task Names_FollowTheLanguage() => With([("wechat", "主号", "https://wx.qq.com/")], app =>
    {
        var title = (TextBlock)app.Deck.Views[0].FindName("TitleText");
        Assert.AreEqual("微信 · 主号", title.Text);
        Preferences.Of(app.Services).SetLanguage("en-US");
        Assert.AreEqual("WeChat · 主号", title.Text);
        Preferences.Of(app.Services).SetLanguage("zh-CN");
        Assert.AreEqual("微信 · 主号", title.Text);
        return Task.CompletedTask;
    });

    // ---- The real sites: public pages only, never signed in ----

    /// <summary>What these search pages answer to visitors who are not signed in (seen in December 2026). Any other failure counts.</summary>
    private static readonly string[] SearchNeedsSignIn = ["facebook search: 404", "zhihu search: 403"];

    /// <summary>Needs the internet, so it runs only when OMNIDECK_LIVE=1. Shows whether start, sign-in and search page of each platform still exist.</summary>
    [TestMethod]
    [TestCategory("Live")]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public Task Live_StartSignInAndSearchPagesOpen(int part) => Ui.Run(async () =>
    {
        if (Environment.GetEnvironmentVariable("OMNIDECK_LIVE") != "1") Assert.Inconclusive("Set OMNIDECK_LIVE=1 to open the public pages.");
        // Lets several processes share the work.
        if (Environment.GetEnvironmentVariable("OMNIDECK_LIVE_PART") is { } only && only != part.ToString()) Assert.Inconclusive("Another part was asked for.");
        // Without the articles of WeChat: Sogou answers with a check whether a person is asking, and that is left to the user.
        var platforms = Platform.All.Where(p => p.HasSignIn).ToList();
        var groups = platforms.Chunk((platforms.Count + 3) / 4).ToList();
        var problems = new List<string>();
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, [.. groups[part].Select(p => (p.Site, "主号", p.HomeUrl))]);
        using var services = new AppServices(new DataPaths(folder)) { System = new FakeSystem() };
        var window = Program.CreateMainWindow(services);
        window.Width = 1750;
        window.Show();
        await window.LoadAsync();
        await CheckAsync(window, "start", () => { foreach (var view in window.Deck.Views) view.Refresh(); });
        await CheckAsync(window, "sign-in", () => { foreach (var view in window.Deck.Views) view.SignIn(); });
        await CheckAsync(window, "search", () => { foreach (var view in window.Deck.Views) view.Visit(SearchPages.For(view.Account.Site, "天气 weather") ?? view.Column.HomeUrl); });
        foreach (var view in window.Deck.Views)
            TestContext.WriteLine($"{view.Account.Site}: the assistant would read {(await App.Assistant.PageText.ReadPageAsync(view.Web!.CoreWebView2))?.Text.Length} characters");
        window.Close();
        Assert.AreEqual("", string.Join("; ", problems));

        async Task CheckAsync(MainWindow window, string step, Action go)
        {
            // WeChat keeps a connection open while it shows its code to scan, so its page never counts as completely loaded.
            var shown = new HashSet<object>();
            var answers = new Dictionary<object, string>();
            void Shown(object? sender, CoreWebView2DOMContentLoadedEventArgs e) => shown.Add(sender!);
            void Done(object? sender, CoreWebView2NavigationCompletedEventArgs e)
            {
                // The page before was still loading when this one was asked for.
                var replaced = e.WebErrorStatus is CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.ConnectionAborted;
                if (e.HttpStatusCode >= 400 || (!e.IsSuccess && !replaced))
                    answers[sender!] = $"{e.HttpStatusCode} {e.WebErrorStatus}";
            }
            var pages = window.Deck.Views.Select(v => v.Web!.CoreWebView2).ToList();
            foreach (var page in pages)
            {
                page.DOMContentLoaded += Shown;
                page.NavigationCompleted += Done;
            }
            go();
            var deadline = DateTime.UtcNow.AddSeconds(40);
            while (shown.Count < pages.Count && DateTime.UtcNow < deadline) await Task.Delay(200);
            await Task.Delay(6000); // the pages build themselves after loading
            foreach (var view in window.Deck.Views)
            {
                var core = view.Web!.CoreWebView2;
                var answer = answers.GetValueOrDefault(core) ?? (shown.Contains(core) && core.Source != "about:blank" ? "shown" : "no answer");
                TestContext.WriteLine($"{view.Account.Site} {step}: {answer} {new Uri(core.Source).GetLeftPart(UriPartial.Path)} \"{core.DocumentTitle}\"");
                var problem = $"{view.Account.Site} {step}: {answer}";
                if (answer != "shown" && !SearchNeedsSignIn.Any(s => problem.StartsWith(s + " "))) problems.Add(problem);
                // The browser never finishes a picture of a page hidden behind a failure message.
                if (Environment.GetEnvironmentVariable("OMNIDECK_SHOTS") is not { } shots || view.HasFailed) continue;
                using var picture = File.Create(Path.Combine(Directory.CreateDirectory(shots).FullName, $"live-{view.Account.Site}-{step}.png"));
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, picture).WaitAsync(TimeSpan.FromSeconds(10));
            }
            foreach (var page in pages)
            {
                page.DOMContentLoaded -= Shown;
                page.NavigationCompleted -= Done;
            }
        }
    });
}
