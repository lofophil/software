using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Columns;
using OmniDeck.App.Shell;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.Tests.Columns;

/// <summary>The real window with real WebView2 pages, on local test pages only.</summary>
[TestClass]
public sealed class DeckTests
{
    private const string SiteA = "a.omnideck.test";
    private const string SiteB = "b.omnideck.test";
    private const string SignedOut = "||";

    public TestContext TestContext { get; set; } = null!;

    private static Task With((string, string, string)[] columns, Func<TestApp, Task> test) => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, columns);
        var app = await TestApp.StartAsync(folder);
        try
        {
            await test(app);
        }
        finally
        {
            await app.CloseAsync();
        }
    });

    private static readonly (string, string, string)[] ThreeColumns =
        [(SiteA, "甲", TestApp.A), (SiteA, "乙", TestApp.A), (SiteB, "甲", TestApp.B)];

    // ---- AC2: accounts ----

    [TestMethod]
    public Task Accounts_AreSeparateAndClearingOneLeavesTheOther() => With(
        [(SiteA, "甲", TestApp.A), (SiteA, "甲", TestApp.A), (SiteA, "乙", TestApp.A)], async app =>
    {
        var (first, sameAccount, other) = (app.Deck.Views[0], app.Deck.Views[1], app.Deck.Views[2]);
        await app.Login(first, "jia");
        Assert.AreEqual("jia|jia|jia", await app.Who(first));
        Assert.AreEqual("jia|jia|jia", await app.Who(sameAccount), "columns of one account share the login");
        Assert.AreEqual(SignedOut, await app.Who(other));
        await app.Login(other, "yi");

        var oldProfile = first.Account.Profile;
        var oldFolder = app.Services.AccountCleaner.ProfileFolder(oldProfile);
        Assert.IsTrue(Directory.Exists(oldFolder), "the test must look at the folder the browser really uses");
        var otherLoads = await app.Loads(other);

        Assert.AreEqual(ClearResult.Cleared, await app.Services.ClearAccountAsync(first.Account.Id));

        Assert.IsFalse(Directory.Exists(oldFolder));
        Assert.IsEmpty(app.Services.AccountCleaner.Pending());
        await app.Ready(first);
        await app.Ready(sameAccount);
        Assert.AreNotEqual(oldProfile, first.Web!.CoreWebView2.Profile.ProfileName);
        Assert.AreEqual(SignedOut, await app.Who(first));
        Assert.AreEqual(SignedOut, await app.Who(sameAccount));
        Assert.AreEqual("yi|yi|yi", await app.Who(other));
        Assert.AreEqual(otherLoads, await app.Loads(other), "the other account's page must not reload");
    });

    [TestMethod]
    public Task Clear_WorksForAnAccountWithoutOpenColumns() => With(ThreeColumns, async app =>
    {
        var view = app.Deck.Views[0];
        await app.Login(view, "jia");
        var account = view.Account;
        app.Deck.Remove(view);
        Assert.IsTrue(Directory.Exists(app.Services.AccountCleaner.ProfileFolder(account.Profile)), "closing a column keeps the login");

        Assert.AreEqual(ClearResult.Cleared, await app.Services.ClearAccountAsync(account.Id));

        Assert.IsFalse(Directory.Exists(app.Services.AccountCleaner.ProfileFolder(account.Profile)));
        var reopened = await app.Deck.AddAsync(app.Services.Accounts.Find(account.Id)!, new Uri(TestApp.A));
        await app.Ready(reopened);
        Assert.AreEqual(SignedOut, await app.Who(reopened));
    });

    [TestMethod]
    public async Task Login_SurvivesRestartOfTheProgram()
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, (SiteA, "甲", TestApp.A), (SiteA, "乙", TestApp.A));
        await TestHost.StartAsync(folder, "login", "0", "jia");
        CollectionAssert.AreEqual(new[] { "jia|jia|jia", SignedOut }, await TestHost.StateAsync(folder));
        await TestHost.StartAsync(folder, "login", "1", "yi");
        CollectionAssert.AreEqual(new[] { "jia|jia|jia", "yi|yi|yi" }, await TestHost.StateAsync(folder));
    }

    // ---- AC3: column operations ----

    [TestMethod]
    public Task Columns_AddCloseMoveResizeMaximize_WithoutReloadingPages() => With(ThreeColumns, async app =>
    {
        var deck = app.Deck;
        var (a, b, c) = (deck.Views[0], deck.Views[1], deck.Views[2]);
        foreach (var view in deck.Views) await app.Js(view, "text.value='草稿'");
        long[] Saved() => [.. app.Services.Columns.Columns(deck.WorkspaceId).Select(x => x.Id)];

        deck.Move(c, 0);
        CollectionAssert.AreEqual(new[] { c, a, b }, deck.Views.ToArray());
        CollectionAssert.AreEqual(new[] { c.Column.Id, a.Column.Id, b.Column.Id }, Saved());
        Assert.IsLessThan(Canvas.GetLeft(a), Canvas.GetLeft(c));

        deck.SetWidth(a, 600);
        Assert.AreEqual(600, a.Width);
        Assert.AreEqual(600, app.Services.Columns.Column(a.Column.Id)!.Width);
        deck.SetWidth(a, 10);
        Assert.AreEqual(DeckColumn.MinWidth, a.Width);

        var maximize = (Button)a.FindName("MaximizeButton");
        Ui.Click(maximize);
        Assert.IsTrue(a.IsMaximized && a.Width > 1000);
        Assert.AreEqual(Visibility.Hidden, b.Visibility);
        Assert.AreEqual(a.Column.Id, app.Services.Columns.Workspace(deck.WorkspaceId)!.MaximizedColumnId);
        Ui.Click(maximize);
        Assert.AreEqual(DeckColumn.MinWidth, a.Width);
        Assert.AreEqual(Visibility.Visible, b.Visibility);

        var added = await deck.AddAsync(a.Account, new Uri(TestApp.B), index: 1);
        await app.Ready(added);
        Assert.AreEqual(added, deck.Views[1]);
        Assert.AreEqual(added, deck.Current);

        deck.Remove(added);
        CollectionAssert.AreEqual(new[] { c.Column.Id, a.Column.Id, b.Column.Id }, Saved());
        Assert.AreEqual(a, deck.Current, "the neighbour becomes current");

        foreach (var view in deck.Views)
        {
            Assert.AreEqual(1, await app.Loads(view));
            Assert.AreEqual("\"草稿\"", await app.Js(view, "text.value"));
        }
    });

    [TestMethod]
    public Task Deck_ScrollsAndRestoresItsView() => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, [.. ThreeColumns, .. ThreeColumns]);
        var app = await TestApp.StartAsync(folder);
        app.Deck.ScrollTo(99);
        Assert.AreEqual(3, app.Deck.ScrollIndex);
        Assert.AreEqual(Visibility.Hidden, app.Deck.Views[0].Visibility);
        Assert.AreEqual(Visibility.Visible, app.Deck.Views[5].Visibility);
        app.Deck.SetCurrent(app.Deck.Views[4]);
        await app.CloseAsync();

        app = await TestApp.StartAsync(folder);
        Assert.AreEqual(3, app.Deck.ScrollIndex);
        Assert.AreEqual(app.Deck.Views[4], app.Deck.Current);
        await app.CloseAsync();
    });

    [TestMethod]
    public Task Deck_LastColumnClosed_ShowsAddButton() => With([(SiteA, "甲", TestApp.A)], app =>
    {
        app.Deck.Remove(app.Deck.Views[0]);
        Assert.IsNull(app.Deck.Current);
        Assert.AreEqual(Visibility.Visible, ((FrameworkElement)app.Deck.FindName("EmptyPanel")).Visibility);
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task Column_ClosedWhileStillOpening_LeavesNothingBehind() => With([(SiteB, "甲", TestApp.B)], async app =>
    {
        var account = app.Services.Accounts.Create(SiteA, "快");
        var adding = app.Deck.AddAsync(account, new Uri(TestApp.A));
        app.Deck.Remove(app.Deck.Views[1]);
        // Clearing right away must wait for the page that is still starting, or it would bring the profile back.
        Assert.AreEqual(ClearResult.Cleared, await app.Services.ClearAccountAsync(account.Id));
        await adding.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(500);
        Assert.IsFalse(Directory.Exists(app.Services.AccountCleaner.ProfileFolder(account.Profile)));
        Assert.HasCount(1, app.Deck.Views);
        Assert.HasCount(1, Ui.Find<ColumnView>(app.Deck).ToList());
    });

    /// <summary>The browser used to keep files of such an account open, so its login data stayed until the next start.</summary>
    [TestMethod]
    public Task Column_ClosedBeforeItsFirstPageHasLoaded_CanBeCleared() => With([(SiteB, "甲", TestApp.B)], async app =>
    {
        var account = app.Services.Accounts.Create(SiteA, "快");
        var view = await app.Deck.AddAsync(account, new Uri(TestApp.A)); // returns when the page has only started to load
        app.Deck.Remove(view);
        Assert.AreEqual(ClearResult.Cleared, await app.Services.ClearAccountAsync(account.Id));
        Assert.IsFalse(Directory.Exists(app.Services.AccountCleaner.ProfileFolder(account.Profile)));
    });

    /// <summary>The settings window may be closed while login data is being cleared, so everything else can be used meanwhile.</summary>
    [TestMethod]
    public Task Clear_NothingOpensAPageOfTheAccountMeanwhile() => With([(SiteA, "甲", TestApp.A), (SiteB, "甲", TestApp.B)], async app =>
    {
        var (view, other) = (app.Deck.Views[0], app.Deck.Views[1]);
        await app.Login(view, "jia");
        var old = view.Account;
        var created = 0;
        app.Services.Web.PageCreated += _ => created++;

        var clearing = app.Services.ClearAccountAsync(old.Id);
        await Ui.Until(() => view.Web is null, "closed page");
        Assert.IsFalse(clearing.IsCompleted, "the test must act while the account is being cleared");
        view.Refresh();
        Ui.Click((Button)view.FindName("RefreshButton"));
        await app.Deck.OpenMissingAsync(); // what switching workspaces does
        var added = await app.Deck.AddAsync(old, new Uri(TestApp.A));
        Assert.AreSame(clearing, app.Services.ClearAccountAsync(old.Id), "a second request joins the first");
        other.Refresh();
        Assert.IsFalse(clearing.IsCompleted, "the test must act while the account is being cleared");
        Assert.IsNull(added.Web);

        Assert.AreEqual(ClearResult.Cleared, await clearing);
        await app.Ready(view);
        await app.Ready(added);
        Assert.AreEqual(2, created, "each column of the account is opened once, afterwards");
        Assert.HasCount(1, Ui.Find<Microsoft.Web.WebView2.Wpf.WebView2>(view).ToList());
        var profile = app.Services.Accounts.Find(old.Id)!.Profile;
        Assert.AreNotEqual(old.Profile, profile);
        Assert.AreEqual((profile, profile), (view.Web!.CoreWebView2.Profile.ProfileName, added.Web!.CoreWebView2.Profile.ProfileName));
        Assert.AreEqual(SignedOut, await app.Who(view));
        Assert.IsFalse(Directory.Exists(app.Services.AccountCleaner.ProfileFolder(old.Profile)));
        await app.Ready(other);
        Assert.AreEqual(2, await app.Loads(other), "other accounts still refresh");
        view.Refresh();
        await Ui.Until(async () => await app.Loads(view) == 2, "refresh works again");
    });

    /// <summary>
    /// Without a page of another account the browser ends and is started again only to delete the profile. It used to keep
    /// files of the profile open then, in most runs, so the login data stayed until the next start.
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task Clear_WorksWhenNoOtherAccountIsOpen(bool hasColumn) => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, (SiteA, "甲", TestApp.A));
        var app = await TestApp.StartAsync(folder);
        var account = app.Deck.Views[0].Account;
        await app.Login(app.Deck.Views[0], "jia");
        if (!hasColumn)
        {
            app.Deck.Remove(app.Deck.Views[0]);
            await app.CloseAsync();
            app = await TestApp.StartAsync(folder); // no column, so the browser is not running
        }
        try
        {
            var profile = app.Services.AccountCleaner.ProfileFolder(account.Profile);
            Assert.IsTrue(Directory.Exists(profile));
            Assert.AreEqual(ClearResult.Cleared, await app.Services.ClearAccountAsync(account.Id));
            Assert.IsFalse(Directory.Exists(profile));
            if (!hasColumn) return;
            await app.Ready(app.Deck.Views[0]);
            Assert.AreEqual(SignedOut, await app.Who(app.Deck.Views[0]));
        }
        finally
        {
            await app.CloseAsync();
        }
    });

    /// <summary>A dialog that was opened earlier can still hold the account as it was before clearing.</summary>
    [TestMethod]
    public Task Clear_AnOldCopyOfTheAccountCannotBringTheProfileBack() => With([(SiteA, "甲", TestApp.A)], async app =>
    {
        var old = app.Deck.Views[0].Account;
        Assert.AreEqual(ClearResult.Cleared, await app.Services.ClearAccountAsync(old.Id));
        var added = await app.Deck.AddAsync(old, new Uri(TestApp.A));
        await app.Ready(added);
        Assert.AreNotEqual(old.Profile, added.Web!.CoreWebView2.Profile.ProfileName);
        Assert.IsFalse(Directory.Exists(app.Services.AccountCleaner.ProfileFolder(old.Profile)));
    });

    /// <summary>The program used to stop answering for good when its window went away under a page that was just being created.</summary>
    [TestMethod]
    public Task Window_WaitsForAPageThatIsBeingCreated() => With([(SiteA, "甲", TestApp.A)], async app =>
    {
        var closed = false;
        app.Window.Closed += (_, _) => closed = true;
        var adding = app.Deck.AddAsync(app.Deck.Views[0].Account, new Uri(TestApp.A));
        var added = app.Deck.Views[1];
        app.Window.Close();
        app.Window.Close(); // the user is impatient
        Assert.IsFalse(added.Creating.IsCompleted);
        Assert.IsFalse(closed);
        await Ui.Until(() => closed, "closed window", 11);
        Assert.IsTrue(added.Creating.IsCompletedSuccessfully);
        await adding.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsNull(added.Web);
    });

    [TestMethod]
    public Task Popup_WaitsForItsPageBeforeItCloses() => With([(SiteA, "甲", TestApp.A)], async app =>
    {
        PopupWindow? popup = null;
        // Later than the program's own handler, so the window has just appeared.
        app.Deck.Views[0].Web!.CoreWebView2.NewWindowRequested += (_, _) =>
        {
            popup = app.Services.Popups.Single();
            popup.Close();
        };
        await TestApp.Gesture(app.Deck.Views[0].Web!.CoreWebView2, "openLogin()");
        await Ui.Until(() => popup is not null, "popup");
        await Ui.Until(() => app.Services.Popups.Count == 0, "closed popup", 11);
        Assert.IsTrue(popup!.Creating.IsCompletedSuccessfully);
        await app.Loads(app.Deck.Views[0]); // the page that opened it still answers
    });

    /// <summary>The page that opened the window used to stop for good, in about one of thirty attempts.</summary>
    [TestMethod]
    public Task Popup_ClosedRightAfterItOpened_DoesNotStopItsPage() => With([(SiteA, "甲", TestApp.A)], async app =>
    {
        var core = app.Deck.Views[0].Web!.CoreWebView2;
        for (var round = 0; round < 15; round++)
        {
            var opening = TestApp.Gesture(core, "openLogin()");
            await Ui.Until(() => app.Services.Popups is [{ Web: not null }], "popup");
            app.Services.Popups[0].Close();
            await opening.WaitAsync(TimeSpan.FromSeconds(10));
            await Ui.Until(() => app.Services.Popups.Count == 0, "closed popup", 5);
            await app.Loads(app.Deck.Views[0]).WaitAsync(TimeSpan.FromSeconds(5));
        }
    });

    // ---- AC3: the seven toolbar operations ----

    [TestMethod]
    public Task Toolbar_BackForwardRefresh() => With([(SiteA, "甲", TestApp.A)], async app =>
    {
        var view = app.Deck.Views[0];
        Button B(string name) => (Button)view.FindName(name);
        Assert.IsFalse(B("BackButton").IsEnabled);
        await TestApp.Gesture(view.Web!.CoreWebView2, "next.click()");
        await Ui.Until(() => view.CurrentUrl.EndsWith("next.html") && B("BackButton").IsEnabled, "second page");
        Ui.Click(B("BackButton"));
        await Ui.Until(() => view.CurrentUrl == TestApp.A && B("ForwardButton").IsEnabled, "first page again");
        Ui.Click(B("ForwardButton"));
        await Ui.Until(() => view.CurrentUrl.EndsWith("next.html"), "second page again");
        Ui.Click(B("BackButton"));
        await app.Ready(view);
        var loads = await app.Loads(view);
        Ui.Click(B("RefreshButton"));
        await Ui.Until(async () => await app.Loads(view) == loads + 1, "reload");
    });

    [TestMethod]
    public Task Toolbar_CopyLinkOpenExternalAndMenu() => With([(SiteA, "甲", TestApp.A), (SiteB, "甲", TestApp.B)], async app =>
    {
        var view = app.Deck.Views[0];
        await TestApp.Gesture(view.Web!.CoreWebView2, "next.click()");
        await Ui.Until(() => view.CurrentUrl.EndsWith("next.html"), "second page");
        MenuItem Entry(string key) => view.BuildMenu().Items.OfType<MenuItem>().Single(i => i.Header as string == Texts.Get(key));

        Ui.Click(Entry("Column.CopyLink"));
        Ui.Click(Entry("Column.OpenExternal"));
        CollectionAssert.AreEqual(new[] { "https://a.omnideck.test/next.html" }, app.System.Copied);
        CollectionAssert.AreEqual(new[] { "https://a.omnideck.test/next.html" }, app.System.Opened);

        Ui.Click(Entry("Column.SoundOn"));
        Assert.AreEqual(SoundMode.On, app.Services.Columns.Column(view.Column.Id)!.Sound);
        Assert.IsTrue(Entry("Column.SoundOn").IsChecked);

        Ui.Click(Entry("Column.Close"));
        Assert.HasCount(1, app.Deck.Views);
    });

    [TestMethod]
    public Task Toolbar_CopyText_ReachesTheRealClipboard() => Ui.Run(() =>
    {
        var before = Clipboard.ContainsText() ? Clipboard.GetText() : null;
        new SystemActions().CopyText("https://a.omnideck.test/复制");
        var after = Clipboard.GetText();
        if (before is not null) new SystemActions().CopyText(before);
        Assert.AreEqual("https://a.omnideck.test/复制", after);
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task Toolbar_ZoomStaysAcrossPagesAndSites() => With([(SiteA, "甲", TestApp.A), (SiteA, "甲", TestApp.A)], async app =>
    {
        var view = app.Deck.Views[0];
        var menu = view.BuildMenu();
        var buttons = ((StackPanel)((MenuItem)menu.Items[0]!).Header).Children.OfType<Button>().ToList();
        Ui.Click(buttons[0]);
        Assert.AreEqual(0.9, view.Column.Zoom);
        Assert.AreEqual($"{0.9:P0}", buttons[1].Content);
        var screen = System.Windows.Media.VisualTreeHelper.GetDpi(app.Window).DpiScaleX;
        await Ui.Until(async () => Math.Abs(double.Parse(await app.Js(view, "devicePixelRatio"), CultureInfo.InvariantCulture) - 0.9 * screen) < 0.02, "smaller page");

        view.Web!.CoreWebView2.Navigate("https://b.omnideck.test/next.html");
        await Ui.Until(() => view.CurrentUrl.StartsWith("https://b."), "other site");
        await Task.Delay(500);
        Assert.AreEqual(0.9, view.Web.ZoomFactor, 0.001);
        Assert.AreEqual(0.9, app.Services.Columns.Column(view.Column.Id)!.Zoom);
        Assert.AreEqual(1.0, app.Deck.Views[1].Web!.ZoomFactor, 0.001, "another column of the same account keeps its own zoom");

        for (var i = 0; i < 20; i++) view.ZoomBy(-1);
        Assert.AreEqual(DeckColumn.MinZoom, view.Column.Zoom);
        for (var i = 0; i < 30; i++) view.ZoomBy(+1);
        Assert.AreEqual(DeckColumn.MaxZoom, view.Column.Zoom);
    });

    [TestMethod]
    public Task Sound_FollowsTheCurrentColumn() => With(ThreeColumns, app =>
    {
        var (a, b) = (app.Deck.Views[0], app.Deck.Views[1]);
        bool Muted(ColumnView v) => v.Web!.CoreWebView2.IsMuted;
        var soundOfB = (Button)b.FindName("SoundButton");
        Assert.IsTrue(!Muted(a) && Muted(b));

        app.Deck.SetCurrent(b);
        Assert.IsTrue(Muted(a) && !Muted(b));
        Ui.Click(soundOfB);
        Assert.IsTrue(Muted(b));
        Assert.AreEqual(SoundMode.Muted, app.Services.Columns.Column(b.Column.Id)!.Sound);
        app.Deck.SetCurrent(a);
        Ui.Click(soundOfB);
        Assert.IsTrue(!Muted(b) && Muted(a), "the button makes a silent column heard");
        app.Deck.SetCurrent(a);
        Ui.Click(soundOfB);
        Assert.AreEqual(SoundMode.Auto, b.Column.Sound, "an automatic column only becomes current");
        Assert.IsTrue(!Muted(b));

        a.SetSound(SoundMode.On);
        Assert.IsTrue(!Muted(a) && !Muted(b));
        return Task.CompletedTask;
    });

    // ---- New windows and the page menu ----

    [TestMethod]
    public Task Popup_SharesTheLoginOfItsColumn() => With(ThreeColumns, async app =>
    {
        var view = app.Deck.Views[0];
        await TestApp.Gesture(view.Web!.CoreWebView2, "openLogin()");
        await Ui.Until(() => app.Services.Popups is [{ Web: not null }], "popup");
        var popup = app.Services.Popups[0];
        await Ui.Until(() => popup.Title == "https://a.omnideck.test", "popup shows where it is");
        Assert.AreEqual(view.Account.Profile, popup.Web!.CoreWebView2.Profile.ProfileName);
        Assert.AreEqual("true", await app.Js(view, "!!popup && !popup.closed"), "the page can talk to its popup");

        await Ui.Until(async () => await popup.Web.CoreWebView2.ExecuteScriptAsync("typeof finish") == "\"function\"", "login page");
        await popup.Web.CoreWebView2.ExecuteScriptAsync("finish('jia')");
        await Ui.Until(() => app.Services.Popups.Count == 0, "popup closes itself");
        StringAssert.StartsWith(await app.Who(view), "jia|");
        Assert.AreEqual(SignedOut, await app.Who(app.Deck.Views[1]));
        Assert.IsEmpty(app.System.Opened);
    });

    [TestMethod]
    public Task Popup_IsClosedWhenItsAccountIsCleared() => With(ThreeColumns, async app =>
    {
        var view = app.Deck.Views[0];
        await TestApp.Gesture(view.Web!.CoreWebView2, "openLogin()");
        await Ui.Until(() => app.Services.Popups is [{ Web: not null }], "popup");
        Assert.AreEqual(ClearResult.Cleared, await app.Services.ClearAccountAsync(view.Account.Id));
        Assert.IsEmpty(app.Services.Popups);
    });

    [TestMethod]
    public Task NewWindow_LinksGoToTheBrowserAndScriptsAreIgnored() => With(ThreeColumns, async app =>
    {
        var core = app.Deck.Views[0].Web!.CoreWebView2;
        var requests = new List<bool>();
        core.NewWindowRequested += (_, e) => requests.Add(e.IsUserInitiated);
        // Any script run by a test counts as a user action, so this page has to act on its own.
        core.Navigate("https://a.omnideck.test/ad.html");
        await Ui.Until(() => core.DocumentTitle == "已尝试弹窗" && requests.Count == 1, "window without a click");
        Assert.IsFalse(requests[0]);
        Assert.IsEmpty(app.System.Opened, "no click, no window");
        core.Navigate(TestApp.A);
        await Ui.Until(() => core.DocumentTitle == "测试网页", "test page");
        await app.Ready(app.Deck.Views[0]);
        await TestApp.Gesture(core, "blank.click()");
        await Ui.Until(() => app.System.Opened.Count > 0, "external browser");
        CollectionAssert.AreEqual(new[] { "https://b.omnideck.test/next.html" }, app.System.Opened);
        Assert.IsEmpty(app.Services.Popups);
    });

    /// <summary>The page opens nothing by itself, also not after a reload. The click of the test above still opens the sign-in window.</summary>
    [TestMethod]
    public Task NewWindow_WithASizeButWithoutAClickIsIgnored() => With(ThreeColumns, async app =>
    {
        var core = app.Deck.Views[0].Web!.CoreWebView2;
        var requests = new List<(bool User, bool Sized)>();
        core.NewWindowRequested += (_, e) => requests.Add((e.IsUserInitiated, e.WindowFeatures.HasSize));
        core.Navigate("https://a.omnideck.test/ad-sized.html");
        for (var round = 1; round <= 2; round++)
        {
            await Ui.Until(() => core.DocumentTitle == "已尝试弹窗 false" && requests.Count == 2 * round, "windows without a click");
            await Task.Delay(500);
            Assert.IsEmpty(app.Services.Popups, "no click, no window");
            if (round == 1) core.Reload();
        }
        Assert.IsTrue(requests.All(r => r == (false, true)));
        Assert.IsEmpty(app.System.Opened);
    });

    [TestMethod]
    public Task PageMenu_OpensALinkInANewColumn() => With(ThreeColumns, async app =>
    {
        var view = app.Deck.Views[0];
        var labels = new List<string>();
        app.Deck.PageMenuOpening += (_, e) =>
        {
            labels.AddRange(e.MenuItems.Select(i => i.Label));
            e.SelectedCommandId = e.MenuItems.First(i => i.Label == "在新栏目打开").CommandId;
            e.Handled = true; // the test chooses this entry instead of showing the menu
        };
        var box = System.Text.Json.JsonSerializer.Deserialize<double[]>(
            await app.Js(view, "(r => [r.left + 5, r.top + 5])(blank.getBoundingClientRect())"))!;
        foreach (var type in new[] { "mousePressed", "mouseReleased" })
            await view.Web!.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", System.Text.Json.JsonSerializer.Serialize(
                new { type, x = box[0], y = box[1], button = "right", clickCount = 1 }));

        await Ui.Until(() => app.Deck.Views.Count == 4, "new column");
        CollectionAssert.AreEqual(new[] { "收藏这条链接", "在新栏目打开" }, labels[..2]);
        var added = app.Deck.Views[1];
        Assert.AreEqual("https://b.omnideck.test/next.html", added.Column.HomeUrl);
        Assert.AreEqual(app.Deck.Views[3].Account, added.Account, "a link to another site uses that site's account");
    });

    [TestMethod]
    public Task Link_ToTheSameSiteKeepsTheAccount() => With(ThreeColumns, async app =>
    {
        var second = app.Deck.Views[1];
        var added = await app.Deck.OpenLinkAsync(second, new Uri("https://a.omnideck.test/next.html"));
        Assert.AreEqual(second.Account, added.Account);
        var unknown = await app.Deck.OpenLinkAsync(second, new Uri("https://c.omnideck.test/next.html"));
        Assert.AreEqual(("c.omnideck.test", "主号"), (unknown.Account.Site, unknown.Account.Name));
    });

    // ---- Privacy, dialog, missing runtime ----

    [TestMethod]
    public Task Privacy_EveryPageUsesTheAgreedSettings() => With(ThreeColumns, async app =>
    {
        await TestApp.Gesture(app.Deck.Views[0].Web!.CoreWebView2, "openLogin()");
        await Ui.Until(() => app.Services.Popups is [{ Web: not null }], "popup");
        var pages = app.Deck.Views.Select(v => v.Web!.CoreWebView2).Append(app.Services.Popups[0].Web!.CoreWebView2).ToList();
        var plainAgent = (await CoreWebView2Environment.CreateAsync()).BrowserVersionString.Split('.')[0];
        foreach (var core in pages)
        {
            Assert.IsFalse(core.Settings.IsPasswordAutosaveEnabled);
            Assert.IsFalse(core.Settings.IsGeneralAutofillEnabled);
            Assert.IsTrue(core.Settings.IsReputationCheckingRequired);
            Assert.IsFalse(core.Settings.IsWebMessageEnabled);
            StringAssert.Contains(core.Settings.UserAgent, $"Edg/{plainAgent}.");
        }
        Assert.IsTrue(app.Deck.Views[0].Web!.CoreWebView2.Environment.UserDataFolder.StartsWith(app.Services.Paths.Root, StringComparison.OrdinalIgnoreCase));
    });

    [TestMethod]
    public Task Log_ContainsNoAddressesAfterUse() => With(ThreeColumns, async app =>
    {
        app.Services.Log.Write("test-marker");
        await app.Login(app.Deck.Views[0], "jia");
        app.Deck.Views[1].Web!.CoreWebView2.Navigate("https://missing.omnideck.invalid/secret");
        await Task.Delay(1500);
        await app.Services.ClearAccountAsync(app.Deck.Views[0].Account.Id);
        var text = File.ReadAllText(app.Services.Log.CurrentFile);
        Assert.DoesNotContain("http", text);
        Assert.DoesNotContain("omnideck.test", text);
        Assert.DoesNotContain("jia", text);
    });

    [TestMethod]
    public Task AddDialog_RejectsFtpThenAddsTheColumn() => With([(SiteB, "甲", TestApp.B)], async app =>
    {
        var error = "";
        var refused = false;
        _ = Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            await Ui.Until(() => Application.Current.Windows.OfType<AddColumnWindow>().Any(w => w.IsLoaded), "dialog");
            var dialog = Application.Current.Windows.OfType<AddColumnWindow>().Single();
            var model = (AddColumnModel)dialog.DataContext;
            var url = (TextBox)dialog.FindName("UrlBox");
            var confirm = (Button)dialog.FindName("ConfirmButton");
            var sites = (ListBox)dialog.FindName("Sites");
            sites.SelectedIndex = sites.Items.Count - 1; // custom address
            url.Text = "ftp://example.com/files";
            await Task.Delay(100);
            error = Ui.Find<TextBlock>(dialog).Single(t => t.Text == model.UrlError && t.Text.Length > 0).Text;
            refused = !confirm.IsEnabled;
            Shots.Save(dialog, "add-column-error");
            url.Text = TestApp.A;
            await Task.Delay(100);
            Shots.Save(dialog, "add-column");
            Ui.Click(confirm);
        });
        await app.Deck.ShowAddDialogAsync();
        Assert.AreEqual("只能使用以 https:// 开头的网址。", error);
        Assert.IsTrue(refused);
        Assert.HasCount(2, app.Deck.Views);
        await app.Ready(app.Deck.Views[1]);
        Assert.AreEqual(TestApp.A, app.Deck.Views[1].CurrentUrl);
        Assert.AreEqual((SiteA, "账号 1"), (app.Deck.Views[1].Account.Site, app.Deck.Views[1].Account.Name));
    });

    [TestMethod]
    public Task Accounts_ClearButtonAsksFirst() => With(ThreeColumns, async app =>
    {
        await app.Login(app.Deck.Views[0], "jia");
        var accounts = new OmniDeck.App.Settings.SettingsWindow(app.Services) { Owner = app.Window };
        accounts.Show();
        await Ui.Until(() => Ui.Find<Button>(accounts).Count(b => b.Content as string == "清除登录数据") == 3, "account rows");
        Shots.Save(accounts, "accounts");
        var clear = Ui.Find<Button>(accounts).First(b => b.Content as string == "清除登录数据");

        async Task Answer(bool confirm)
        {
            _ = Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                await Ui.Until(() => Application.Current.Windows.OfType<ClearAccountWindow>().Any(w => w.IsLoaded), "question");
                var question = Application.Current.Windows.OfType<ClearAccountWindow>().Single();
                Assert.AreEqual("清除“a.omnideck.test · 甲”的登录数据？", question.Title);
                Shots.Save(question, "clear-account");
                if (confirm) Ui.Click((Button)question.FindName("ConfirmButton"));
                else question.Close();
            });
            Ui.Click(clear);
            await Ui.Until(() => accounts.Accounts.IsEnabled, "clearing");
        }

        await Answer(confirm: false);
        Assert.AreEqual("jia|jia|jia", await app.Who(app.Deck.Views[0]));
        await Answer(confirm: true);
        await app.Ready(app.Deck.Views[0]);
        Assert.AreEqual(SignedOut, await app.Who(app.Deck.Views[0]));
        accounts.Close();
    });

    [TestMethod]
    public Task MissingRuntime_ShowsInstructionsInsteadOfPages() => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, ThreeColumns);
        var app = await TestApp.StartAsync(folder, services =>
        {
            Assert.IsTrue(services.Web.IsRuntimeInstalled());
            services.Web.FindRuntime = () => throw new WebView2RuntimeNotFoundException();
        });
        Assert.IsEmpty(app.Deck.Views);
        await Ui.Until(() => Ui.Find<Button>(app.Window).Any(b => b.Content as string == "打开微软下载页"), "instructions");
        Shots.Save(app.Window, "runtime-missing");
        Ui.Click(Ui.Find<Button>(app.Window).Single(b => b.Content as string == "打开微软下载页"));
        StringAssert.StartsWith(app.System.Opened.Single(), "https://developer.microsoft.com/");
        await app.CloseAsync();
    });

    // ---- AC1 on the real sites: public start pages only, never signed in ----

    /// <summary>Needs the internet, so it runs only when OMNIDECK_LIVE=1.</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task Live_FivePlatformsOpenSideBySide() => Ui.Run(async () =>
    {
        if (Environment.GetEnvironmentVariable("OMNIDECK_LIVE") != "1") Assert.Inconclusive("Set OMNIDECK_LIVE=1 to open the public start pages.");
        var folder = TestApp.NewFolder();
        var results = new Dictionary<string, (bool Ok, int Status, CoreWebView2WebErrorStatus Error)>();
        var services = new AppServices(new DataPaths(folder)) { System = new FakeSystem() };
        var window = Program.CreateMainWindow(services);
        window.Width = 2100;
        window.Show();
        await window.LoadAsync();
        foreach (var view in window.Deck.Views)
            view.Web!.CoreWebView2.NavigationCompleted += (_, e) => results[view.Account.Site] = (e.IsSuccess, e.HttpStatusCode, e.WebErrorStatus);
        await Ui.Until(() => results.Count == 5, "five platforms", 60);
        await Task.Delay(8000);
        foreach (var view in window.Deck.Views)
            TestContext.WriteLine($"{view.Account.Site}: {results[view.Account.Site]} title={view.Web!.CoreWebView2.DocumentTitle}");
        Shots.Screen(window, "live-five-platforms");
        var hosts = window.Deck.Views.ToDictionary(v => v.Account.Site, v => Platform.SiteOf(new Uri(v.CurrentUrl)));
        window.Close();
        services.Dispose();
        foreach (var platform in Platform.OpenedAtFirst)
        {
            Assert.IsTrue(results[platform.Site].Ok, platform.Site);
            Assert.AreEqual(platform.Site, hosts[platform.Site]);
        }
    });
}
