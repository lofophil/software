using System.IO;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;
using OmniDeck.Core.Workspaces;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Workspaces;

[TestClass]
public sealed class WorkspaceRuleTests
{
    private static void WithStore(Action<WorkspaceStore, Database> test)
    {
        using var db = Database.Open(Path.Combine(TestApp.NewFolder(), "omnideck.db"));
        test(new WorkspaceStore(db), db);
    }

    // ---- Store ----

    [TestMethod]
    public void Names_MustBeUniqueAndShort() => WithStore((store, _) =>
    {
        var news = store.Create("  News ");
        Assert.AreEqual("News", store.All().Single().Name);
        Assert.AreEqual(WorkspaceNameProblem.Used, store.CheckName("news"));
        Assert.AreEqual(WorkspaceNameProblem.None, store.CheckName("NEWS", except: news));
        Assert.AreEqual(WorkspaceNameProblem.Empty, store.CheckName("   "));
        Assert.AreEqual(WorkspaceNameProblem.TooLong, store.CheckName(new string('长', 31)));
        Assert.AreEqual(WorkspaceNameProblem.None, store.CheckName(new string('长', 30)));
        Assert.ThrowsExactly<ArgumentException>(() => store.Create("News"));
        store.Rename(news, "新闻");
        Assert.AreEqual("新闻", store.All().Single().Name);
    });

    [TestMethod]
    public void Delete_KeepsAccountsFavoritesAndTheLastWorkspace() => WithStore((store, db) =>
    {
        var (first, second) = (store.Create("一"), store.Create("二"));
        var account = new AccountStore(db).Create("x", "主号");
        new ColumnStore(db).Add(first, account.Id, "https://x.com/");
        db.Insert("INSERT INTO favorites(url, site, account_id, created_at) VALUES('https://x.com/1', 'x', $a, '2026-01-01')", ("$a", account.Id));
        store.AddWindow(first, new PixelRect(0, 0, 800, 600), false);

        Assert.IsTrue(store.Delete(first));
        Assert.IsFalse(store.Delete(second), "one workspace always stays");

        Assert.AreEqual("二", store.All().Single().Name);
        Assert.AreEqual(0, db.Scalar<long>("SELECT COUNT(*) FROM columns"));
        Assert.IsEmpty(store.Windows());
        Assert.IsNotNull(new AccountStore(db).Find(account.Id));
        Assert.AreEqual(1, db.Scalar<long>("SELECT COUNT(*) FROM favorites"));
    });

    [TestMethod]
    public void Layout_IsSavedAndUnknownNamesFallBack() => WithStore((store, _) =>
    {
        var id = store.Create("一");
        store.SaveLayout(id, LayoutKind.Main, 0.6);
        var saved = store.All().Single();
        Assert.AreEqual((LayoutKind.Main, 0.6), (WorkspaceStore.ParseLayout(saved.Layout), saved.MainRatio));
        Assert.AreEqual(LayoutKind.Columns, WorkspaceStore.ParseLayout("free"));
        Assert.AreEqual(LayoutKind.Columns, WorkspaceStore.ParseLayout("7"));
        Assert.AreEqual(0.45, WorkspaceStore.ClampRatio(double.NaN));
    });

    [TestMethod]
    public void Windows_AreSavedOncePerWorkspace() => WithStore((store, _) =>
    {
        var (a, b) = (store.Create("一"), store.Create("二"));
        var row = store.AddWindow(a, new PixelRect(-1900, 20, 1200, 800), true);
        store.AddWindow(a, new PixelRect(1, 2, 3, 4), false);
        Assert.AreEqual(new SavedWindow(row, a, new PixelRect(-1900, 20, 1200, 800), true), store.Windows().Single());
        store.SaveWindow(new SavedWindow(row, b, new PixelRect(5, 6, 700, 500), false));
        Assert.HasCount(2, store.Windows());
        store.RemoveWindow(row);
        Assert.HasCount(1, store.Windows());
    });

    // ---- Screens ----

    private static readonly ScreenArea Left = new(new PixelRect(0, 0, 1920, 1040), true);
    private static readonly ScreenArea Right = new(new PixelRect(1920, 0, 1920, 1040), false);

    [TestMethod]
    [DataRow(100, 100, true)]
    [DataRow(1950, 100, true)] // on the second screen
    [DataRow(3740, 100, true)] // exactly 100 pixels left
    [DataRow(3741, 100, false)]
    [DataRow(100, 1010, true)] // exactly 30 pixels left
    [DataRow(100, 1011, false)]
    [DataRow(-1100, 100, true)]
    [DataRow(-1101, 100, false)]
    [DataRow(100, -14, true)]
    [DataRow(100, -200, false)] // the body is visible, the title bar is not
    public void Screen_TitleBarMustStayReachable(int x, int y, bool reachable)
    {
        var window = new PixelRect(x, y, 1200, 800);
        Assert.AreEqual(reachable, ScreenRule.IsReachable(window, [Left, Right]));
        var placed = ScreenRule.Fit(window, [Left, Right]);
        Assert.AreEqual(reachable ? window : new PixelRect(360, 120, 1200, 800), placed);
    }

    [TestMethod]
    public void Screen_WindowOfARemovedScreenComesBackAndShrinksToFit()
    {
        var window = new PixelRect(2000, 50, 1800, 1000);
        Assert.AreEqual(window, ScreenRule.Fit(window, [Left, Right]));
        var small = new ScreenArea(new PixelRect(0, 0, 1280, 680), true);
        Assert.AreEqual(new PixelRect(0, 0, 1280, 680), ScreenRule.Fit(window, [small]));
        Assert.AreEqual(window, ScreenRule.Fit(window, []), "no screen at all, for example while remote desktop reconnects");
    }

    [TestMethod]
    public void Screen_NewWindowPrefersAFreeScreen()
    {
        var first = new PixelRect(100, 100, 1200, 800);
        var second = ScreenRule.PlaceNew(first, [first], [Left, Right]);
        Assert.AreEqual(new PixelRect(2280, 120, 1200, 800), second);
        Assert.AreEqual(new PixelRect(132, 132, 1200, 800), ScreenRule.PlaceNew(first, [first, second], [Left, Right]));
        Assert.AreEqual(new PixelRect(0, 0, 1920, 1040), ScreenRule.PlaceNew(new PixelRect(0, 0, 1920, 1040), [], [Left]));
    }

    // ---- Failures ----

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Now;
        public override long GetTimestamp() => Now.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    [TestMethod]
    public void Restart_HappensOncePerMinute()
    {
        var clock = new Clock();
        var limiter = new RestartLimiter(clock);
        Assert.IsTrue(limiter.ShouldRestart());
        clock.Now = TimeSpan.FromSeconds(59);
        Assert.IsFalse(limiter.ShouldRestart());
        clock.Now = TimeSpan.FromSeconds(118);
        Assert.IsFalse(limiter.ShouldRestart(), "it failed again less than a minute after the last failure");
        clock.Now = TimeSpan.FromSeconds(179);
        Assert.IsTrue(limiter.ShouldRestart());
    }

    [TestMethod]
    [DataRow(CoreWebView2WebErrorStatus.OperationCanceled, null)]
    [DataRow(CoreWebView2WebErrorStatus.Unknown, null)]
    [DataRow(CoreWebView2WebErrorStatus.Disconnected, "Failure.Offline")]
    [DataRow(CoreWebView2WebErrorStatus.HostNameNotResolved, "Failure.NoServer")]
    [DataRow(CoreWebView2WebErrorStatus.Timeout, "Failure.Timeout")]
    [DataRow(CoreWebView2WebErrorStatus.CertificateExpired, "Failure.Certificate")]
    [DataRow(CoreWebView2WebErrorStatus.ConnectionReset, "Failure.Other")]
    public void Failure_HasOneSentencePerReason(CoreWebView2WebErrorStatus status, string? key) => Assert.AreEqual(key, FailureText.For(status));
}
