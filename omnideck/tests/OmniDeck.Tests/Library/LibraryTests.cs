using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Columns;
using OmniDeck.App.Library;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Themes;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Library;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Library;

/// <summary>AC6 on the real window with real WebView2 pages, on local test pages only.</summary>
[TestClass]
public sealed class LibraryTests
{
    private const string SiteA = "a.omnideck.test";
    private const string SiteB = "b.omnideck.test";
    private const string Next = "https://b.omnideck.test/next.html";

    private static readonly (string, string, string)[] TwoColumns = [(SiteA, "甲", TestApp.A), (SiteA, "乙", TestApp.A)];

    private static Task With(Func<TestApp, FavoriteService, Task> test, params (string, string, string)[] columns) => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, columns.Length > 0 ? columns : TwoColumns);
        var app = await TestApp.StartAsync(folder, ServePlatforms);
        try
        {
            await test(app, FavoriteService.Of(app.Services));
        }
        finally
        {
            await app.CloseAsync();
        }
    });

    /// <summary>Answers the platforms' addresses used here inside the test. Nothing reaches the internet.</summary>
    private static void ServePlatforms(AppServices services) => services.Web.PageCreated += core =>
    {
        foreach (var host in new[] { "www.youtube.com", "youtu.be", "accounts.google.com" })
            core.AddWebResourceRequestedFilter($"https://{host}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (new Uri(e.Request.Uri).Host.EndsWith("omnideck.test")) return;
            e.Response = core.Environment.CreateWebResourceResponse(
                new MemoryStream("<!doctype html><meta charset=utf-8><title>本机替代页</title><p id=words>本机替代页"u8.ToArray()), 200, "OK", "Content-Type: text/html; charset=utf-8");
        };
    };

    private static FavoriteButton Star(ColumnView view) => Ui.Find<FavoriteButton>(view).Single();

    private static (TextBox Tags, TextBox Note, Button Remove, Button Done) Parts(FavoritePopup popup) =>
        (popup.TagsBox, popup.NoteBox, popup.RemoveButton, popup.DoneButton);

    // ---- F6: saving the page ----

    [TestMethod]
    public Task Star_SavesThePageThenTagsAndNote() => With(async (app, favorites) =>
    {
        var (view, other) = (app.Deck.Views[0], app.Deck.Views[1]);
        Assert.IsFalse(Star(view).IsSaved);
        Ui.Click(Star(view));
        var saved = favorites.Store.All().Single();
        Assert.AreEqual((TestApp.A, "测试网页", SiteA, (long?)view.Account.Id), (saved.Url, saved.Title, saved.Site, saved.AccountId), "saved at once");
        Assert.IsTrue(Star(view).IsSaved);
        Assert.IsTrue(Star(other).IsSaved, "the other column shows the same address");

        var popup = favorites.Popup;
        Assert.IsTrue(popup.IsOpen);
        await Task.Delay(300);
        Assert.IsTrue(popup.IsOpen, "it stays until the user is done");
        SaveShot(popup, "favorite-popup");
        var (tags, note, _, done) = Parts(popup);
        (tags.Text, note.Text) = ("天气 天气 周末", "出门前再看一次");
        Ui.Click(done);
        Assert.IsFalse(popup.IsOpen);
        saved = favorites.Store.Get(saved.Id)!;
        Assert.AreEqual(("天气 周末", "出门前再看一次"), (saved.Tags, saved.Note));

        // The same address again opens the same favourite.
        Ui.Click(Star(other));
        Assert.AreEqual(1, favorites.Store.Count());
        Assert.AreEqual("天气 周末", tags.Text);
        Ui.Click(popup.RemoveButton);
        Assert.IsFalse(popup.IsOpen);
        Assert.IsFalse(Star(view).IsSaved || Star(other).IsSaved);
        Assert.AreEqual((0, 1), (favorites.Store.Count(), favorites.Store.TrashCount()));
        Assert.AreEqual(1, await app.Loads(view));
    });

    [TestMethod]
    public Task Star_FollowsThePageOnScreen() => With(async (app, favorites) =>
    {
        var view = app.Deck.Views[0];
        app.Window.Favorites.SaveCurrentPage();
        Assert.IsTrue(Star(view).IsSaved);
        view.Web!.CoreWebView2.Navigate("https://a.omnideck.test/next.html");
        await Ui.Until(() => !Star(view).IsSaved, "empty star on another page");
        view.GoBack();
        await Ui.Until(() => Star(view).IsSaved, "filled star again");
        // Pages such as X change the address without loading.
        await app.Js(view, "history.pushState(null, '', '/post/1')");
        await Ui.Until(() => !Star(view).IsSaved, "empty star after an address change inside the page");
    });

    [TestMethod]
    public Task SignInPages_CannotBeSaved() => With(async (app, favorites) =>
    {
        var view = app.Deck.Views[0];
        view.SignIn();
        await Ui.Until(() => view.CurrentUrl.StartsWith("https://accounts.google.com/"), "sign-in page");
        await Ui.Until(() => !Star(view).IsEnabled, "star switched off");
        Assert.AreEqual("登录页不能收藏，因为网址中可能有登录信息", Star(view).ToolTip);
        app.Window.UpdateLayout();
        Shots.Save(app.Window, "star-sign-in-page");
        await Ui.Until(async () => await app.Js(view, "!!window.words") == "true", "sign-in page on screen");
        await app.Js(view, "getSelection().selectAllChildren(words)");
        Assert.DoesNotContain("收藏选中的文字", await Choose(app, view, "words", null));
        app.Window.Favorites.SaveCurrentPage(); // Ctrl+D
        favorites.SaveText(view, "文字");
        Assert.AreEqual(0, favorites.Store.Count());
        Assert.IsFalse(favorites.Popup.IsOpen);

        view.GoBack();
        await Ui.Until(() => Star(view).IsEnabled, "star on again");
        Assert.AreEqual("收藏当前网页", Star(view).ToolTip);
        Ui.Click(Star(view));
        var saved = favorites.Store.All().Single();
        Assert.AreEqual(("https://www.youtube.com/", "youtube"), (saved.Url, saved.Site));
    }, ("youtube", "主号", "https://www.youtube.com/"));

    [TestMethod]
    public Task Popup_NextFavoriteDoesNotTakeOverWhatWasTyped() => With((app, favorites) =>
    {
        var view = app.Deck.Views[0];
        favorites.SavePage(view);
        favorites.Popup.TagsBox.Text = "第一条";
        favorites.SaveLink(view, new Uri(Next), "链接");
        Assert.AreEqual("", favorites.Popup.TagsBox.Text);
        favorites.Popup.TagsBox.Text = "第二条";
        favorites.SavePage(view);
        Assert.AreEqual("第一条", favorites.Popup.TagsBox.Text);
        CollectionAssert.AreEquivalent(new[] { (TestApp.A, "第一条"), (Next, "第二条") }, favorites.Store.All().ConvertAll(f => (f.Url, f.Tags)));
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task Popup_KeepsWhatWasTypedWhenTheWindowCloses() => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, TwoColumns);
        var app = await TestApp.StartAsync(folder);
        app.Window.Favorites.SaveCurrentPage();
        FavoriteService.Of(app.Services).Popup.NoteBox.Text = "还没点完成";
        await app.CloseAsync();
        using var db = Core.Data.Database.Open(new Core.Data.DataPaths(folder).Database);
        Assert.AreEqual("还没点完成", new FavoriteStore(db).All().Single().Note);
    });

    private sealed class DiagramDock(MainWindow window, FrameworkElement panel) : SideDock(window, panel, 900, "Icon.Zoom", "Add.Title");

    /// <summary>Beside a wide panel the current column can be scrolled away or cut off. Its star is then no place for the popup.</summary>
    [TestMethod]
    [DataRow(1, false)]
    [DataRow(2, false)]
    [DataRow(2, true)]
    public Task Popup_StaysInTheWindowWhenTheColumnIsOutOfSight(int current, bool inUse) => With(async (app, favorites) =>
    {
        var (window, deck, popup) = (app.Window, app.Deck, favorites.Popup);
        window.Width = 1400;
        window.UpdateLayout();
        var view = deck.Views[current];
        deck.SetCurrent(view);
        static Rect OnScreen(FrameworkElement element) =>
            new(element.PointToScreen(new Point()), element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight)));
        Rect Place()
        {
            Assert.IsTrue(popup.IsOpen);
            return OnScreen((FrameworkElement)popup.Child);
        }
        bool StarInSight() => Star(view).IsVisible && OnScreen(window.Root).Contains(OnScreen(Star(view)));

        Assert.IsTrue(StarInSight());
        window.Favorites.SaveCurrentPage();
        var usual = Place();
        Assert.AreEqual(OnScreen(Star(view)).Bottom, usual.Top, 1, "below the star");
        popup.IsOpen = false;

        var dock = new DiagramDock(window, new Border());
        dock.Show();
        window.UpdateLayout();
        using (inUse ? view.Use() : null)
        {
            window.UpdateLayout();
            Assert.IsFalse(StarInSight());
            window.Favorites.SaveCurrentPage(); // Ctrl+D
            var (inside, box) = (OnScreen(window.Root), Place());
            Assert.IsTrue(inside.Contains(box), $"popup {box} in window {inside}");
            popup.TagsBox.Text = "图";
            popup.IsOpen = false;
        }

        dock.Show(false);
        window.UpdateLayout();
        window.Favorites.SaveCurrentPage();
        Assert.AreEqual(usual, Place(), "below the star again");
        Assert.AreEqual("图", popup.TagsBox.Text);
        Assert.AreEqual(1, favorites.Store.Count());
        foreach (var v in deck.Views) Assert.AreEqual(1, await app.Loads(v));
    }, [.. Enumerable.Repeat((SiteA, "甲", TestApp.A), 4)]);

    /// <summary>A page pulled down to its lowest height leaves little room below its star.</summary>
    [TestMethod]
    [DataRow(0.1, 0)]
    [DataRow(0.9, 1)]
    public Task Popup_IsWhollyOnTheScreenBesideALowPage(double split, int low) => With(async (app, favorites) =>
    {
        var (window, deck, popup) = (app.Window, app.Deck, favorites.Popup);
        window.WindowState = WindowState.Maximized; // its lower edge is the edge of the screen
        deck.SetLayout(OmniDeck.Core.Workspaces.LayoutKind.Grid);
        deck.SetSplit(new DeckSplit(split, 0.5));
        await Ui.Until(() => Math.Abs(deck.Views[low].ActualHeight - DeckSplit.MinHeight) < 1, "low page");
        window.UpdateLayout();
        var star = Star(deck.Views[low]);
        Ui.Click(star);
        await Task.Delay(300);
        Assert.IsTrue(popup.IsOpen);
        var child = (FrameworkElement)popup.Child;
        var box = new Rect(child.PointToScreen(new Point()), child.PointToScreen(new Point(child.ActualWidth, child.ActualHeight)));
        var button = new Rect(star.PointToScreen(new Point()), star.PointToScreen(new Point(star.ActualWidth, star.ActualHeight)));
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)button.X, (int)button.Y)).Bounds;
        Assert.IsTrue(new Rect(screen.X, screen.Y, screen.Width, screen.Height).Contains(box), $"popup {box} on screen {screen}");
        Assert.IsTrue(Math.Abs(box.Top - button.Bottom) < 2 || Math.Abs(box.Bottom - button.Top) < 2, $"popup {box} at the star {button}");
        popup.TagsBox.Text = "矮栏";
        Ui.Click(popup.DoneButton);
        Assert.AreEqual("矮栏", favorites.Store.All().Single().Tags);
        foreach (var view in deck.Views) Assert.AreEqual(1, await app.Loads(view));
    }, [.. Enumerable.Repeat((SiteA, "甲", TestApp.A), 4)]);

    // ---- F7: right click ----

    /// <summary>Right-clicks the middle of an element and chooses an entry of the page's menu by its text.</summary>
    private static async Task<List<string>> Choose(TestApp app, ColumnView view, string element, string? entry)
    {
        var labels = new List<string>();
        var seen = false;
        void OnMenu(ColumnView _, Microsoft.Web.WebView2.Core.CoreWebView2ContextMenuRequestedEventArgs e)
        {
            e.Handled = true; // the test chooses instead of showing the menu
            if (seen) return;
            seen = true;
            labels.AddRange(e.MenuItems.Select(i => i.Label));
            if (entry is not null) e.SelectedCommandId = e.MenuItems.First(i => i.Label == entry).CommandId;
        }
        app.Deck.PageMenuOpening += OnMenu;
        var at = JsonSerializer.Deserialize<double[]>(await app.Js(view, $"(r => [r.left + 8, r.top + r.height / 2])({element}.getBoundingClientRect())"))!;
        // A page that has not drawn its first picture yet ignores clicks, so click again until it answers.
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

    [TestMethod]
    public Task RightClick_SavesTheLink() => With(async (app, favorites) =>
    {
        var view = app.Deck.Views[0];
        var labels = await Choose(app, view, "blank", null);
        CollectionAssert.AreEqual(new[] { "收藏这条链接", "在新栏目打开", "翻译并讲解这一段", "" }, labels[..4]);
        await Task.Delay(200);
        Assert.AreEqual(0, favorites.Store.Count(), "opening the menu saves nothing");

        await Choose(app, view, "blank", "收藏这条链接");
        await Ui.Until(() => favorites.Store.Count() == 1, "saved link");
        var saved = favorites.Store.All().Single();
        Assert.AreEqual((Next, "新窗口链接", SiteB, (long?)null, ""), (saved.Url, saved.Title, saved.Site, saved.AccountId, saved.Text));
        Assert.IsTrue(favorites.Popup.IsOpen);
        Assert.IsFalse(Star(view).IsSaved, "the page itself is not saved");

        await Choose(app, view, "next", "收藏这条链接");
        await Ui.Until(() => favorites.Store.Count() == 2, "second link");
        Assert.AreEqual(view.Account.Id, favorites.Store.All()[0].AccountId, "a link inside the same site keeps the account");
    });

    [TestMethod]
    public Task RightClick_SavesTheSelectedText() => With(async (app, favorites) =>
    {
        var view = app.Deck.Views[0];
        Assert.DoesNotContain("收藏选中的文字", await Choose(app, view, "document.querySelector('h1')", null));
        await app.Js(view, "host.textContent = '地点在中心广场，名额 60 人'; getSelection().selectAllChildren(host)");
        var labels = await Choose(app, view, "host", "收藏选中的文字");
        Assert.AreEqual("收藏选中的文字", labels[0]);
        Assert.AreEqual("翻译并讲解选中的文字", labels[1]);
        Assert.AreEqual("", labels[2], "a separator follows");
        await Ui.Until(() => favorites.Store.Count() == 1, "saved text");
        var saved = favorites.Store.All().Single();
        Assert.AreEqual((TestApp.A, "测试网页", "地点在中心广场，名额 60 人"), (saved.Url, saved.Title, saved.Text));
        Assert.AreEqual(1, favorites.Search.Find("广场").Count);
    });

    [TestMethod]
    public Task RightClick_SelectedLinkOffersBoth() => With(async (app, _) =>
    {
        var view = app.Deck.Views[0];
        await app.Js(view, "getSelection().selectAllChildren(blank)");
        var labels = await Choose(app, view, "blank", null);
        CollectionAssert.AreEqual(new[] { "收藏这条链接", "在新栏目打开", "收藏选中的文字", "翻译并讲解选中的文字", "" }, labels[..5]);
        await app.Js(view, "getSelection().removeAllRanges(); blank.href = 'http://b.omnideck.test/old.html'");
        labels = await Choose(app, view, "blank", null);
        CollectionAssert.AreEqual(new[] { "收藏这条链接", "翻译并讲解这一段", "" }, labels[..3], "http cannot become a column, but can be saved");
        await app.Js(view, "blank.href = 'https://name:secret@example.com/'");
        Assert.DoesNotContain("收藏这条链接", await Choose(app, view, "blank", null), "no passwords in favourites");
    });

    [TestMethod]
    public Task RightClick_WorksInAWorkspaceOpenedLaterAndOnlyOnce() => With(async (app, favorites) =>
    {
        var manager = WorkspaceManager.Of(app.Services);
        var second = await manager.CreateAsync("第二个", app.Window);
        var view = await app.Deck.AddAsync(app.Services.Accounts.ForSite(SiteA)[0], new Uri(TestApp.A));
        await app.Ready(view);
        Assert.AreEqual(second, app.Deck.WorkspaceId);
        var labels = await Choose(app, view, "blank", "收藏这条链接");
        Assert.AreEqual(1, labels.Count(l => l == "收藏这条链接"));
        await Ui.Until(() => favorites.Store.Count() == 1, "saved link");
    });

    // ---- The panel ----

    private static FavoritesPanel OpenPanel(TestApp app)
    {
        Ui.Click(app.Window.RailBottom.Children.OfType<Button>().First());
        Assert.IsTrue(app.Window.Favorites.IsOpen);
        app.Window.UpdateLayout();
        return app.Window.Favorites.Panel;
    }

    /// <summary>A button inside the row of a favourite. The row is selected first, as a click would do.</summary>
    private static Button InRow(FavoritesPanel panel, string title, string button)
    {
        var item = panel.Shown.Single(i => i.Title == title);
        panel.List.SelectedItem = item;
        panel.UpdateLayout();
        var row = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromItem(item);
        var found = Ui.Find<Button>(row).Single(b => b.Name == button);
        Assert.IsTrue(found.IsVisible, $"{button} is hidden");
        return found;
    }

    private static string Titles(FavoritesPanel panel) => string.Join(",", panel.Shown.Select(i => i.Title));

    private static void Add(FavoriteService favorites, string url, string title, string tags = "", string note = "", string text = "", long? account = null)
    {
        var saved = favorites.Store.Save(new Uri(url), title, account, text);
        favorites.Edit(saved, title, tags, note);
    }

    private static void AddSamples(FavoriteService favorites)
    {
        Add(favorites, "https://truthsocial.com/@sample/1", "本周直播时间改为周四", "直播");
        Add(favorites, "https://library.example/maps", "图书馆地图资料开放借阅", "地图", text: "周三起开放借阅，每人每次最多三张。");
        Add(favorites, "https://www.instagram.com/p/sample/", "sample_photo 的照片", "摄影 海边", "构图可以参考");
        Add(favorites, "https://www.facebook.com/sample/1", "社区活动报名开始", "活动", text: "地点在中心广场，名额 60 人，周五下午六点截止。请提前十分钟到场签到。");
        Add(favorites, "https://x.com/sample/status/1", "示例用户甲：天气预报更新", "天气 周末", "出门前再看一次");
    }

    private static async Task Answer<T>(Action<T> answer, Action open) where T : Window
    {
        var answering = Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            await Ui.Until(() => Application.Current.Windows.OfType<T>().Any(w => w.IsLoaded), typeof(T).Name);
            var dialog = Application.Current.Windows.OfType<T>().Single();
            try
            {
                answer(dialog);
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close(); // a failed check must not leave the dialog waiting
            }
        }).Task.Unwrap();
        open();
        await answering;
    }

    [TestMethod]
    public Task Panel_TakesItsOwnPlaceBesideTheColumns() => With(async (app, favorites) =>
    {
        AddSamples(favorites);
        var deck = app.Deck;
        var leftBefore = deck.TranslatePoint(new Point(), app.Window).X;
        var panel = OpenPanel(app);
        var edge = panel.TranslatePoint(new Point(panel.ActualWidth, 0), app.Window).X;
        Assert.AreEqual(420, panel.ActualWidth);
        Assert.IsGreaterThanOrEqualTo(edge, deck.TranslatePoint(new Point(), app.Window).X, "a page would cover the panel");
        Shots.Save(app.Window, "library");
        app.Window.Width = 700;
        await Ui.Until(() => panel.ActualWidth == 300, "narrow panel in a small window");
        app.Window.Width = 1400;
        Ui.Click(panel.CloseButton);
        app.Window.UpdateLayout();
        Assert.IsFalse(app.Window.Favorites.IsOpen);
        Assert.AreEqual(leftBefore, deck.TranslatePoint(new Point(), app.Window).X);
        foreach (var view in deck.Views) Assert.AreEqual(1, await app.Loads(view));
    });

    [TestMethod]
    public Task Panel_SearchesWhileTyping() => With(async (app, favorites) =>
    {
        var panel = OpenPanel(app);
        Assert.AreEqual(Texts.Get("Library.NoFavorites"), panel.EmptyText.Text);
        Shots.Save(app.Window, "library-empty");
        AddSamples(favorites);
        Assert.HasCount(5, panel.Shown, "an open panel follows");
        Assert.AreEqual("5", panel.AllCount.Text);
        foreach (var (word, title) in new[]
                 {
                     ("天气", "示例用户甲：天气预报更新"), ("出门", "示例用户甲：天气预报更新"), ("海边", "sample_photo 的照片"),
                     ("广场", "社区活动报名开始"), ("photo", "sample_photo 的照片"), ("借阅 地图", "图书馆地图资料开放借阅"),
                 })
        {
            panel.SearchBox.Text = word;
            await Ui.Until(() => Titles(panel) == title, word, 3);
        }
        panel.SearchBox.Text = "没有的";
        await Ui.Until(() => panel.Shown.Count == 0, "no match", 3);
        Assert.AreEqual(Texts.Get("Library.NoMatch"), panel.EmptyText.Text);
        panel.SearchBox.Clear();
        await Ui.Until(() => panel.Shown.Count == 5, "all again", 3);
    });

    [TestMethod]
    public Task Panel_EditDeleteRestoreAndDeleteForever() => With(async (app, favorites) =>
    {
        AddSamples(favorites);
        var panel = OpenPanel(app);
        const string weather = "示例用户甲：天气预报更新";
        await Answer<EditFavoriteWindow>(dialog =>
        {
            Assert.AreEqual((weather, "天气 周末", "出门前再看一次"), (dialog.TitleBox.Text, dialog.TagsBox.Text, dialog.NoteBox.Text));
            dialog.TitleBox.Text = " ";
            Assert.IsFalse(dialog.ConfirmButton.IsEnabled);
            (dialog.TitleBox.Text, dialog.TagsBox.Text, dialog.NoteBox.Text) = ("天气", "出行", "带伞");
            Shots.Save(dialog, "library-edit");
            Ui.Click(dialog.ConfirmButton);
        }, () => Ui.Click(InRow(panel, weather, "EditButton")));
        var edited = favorites.Store.All()[0];
        Assert.AreEqual(("天气", "出行", "带伞"), (edited.Title, edited.Tags, edited.Note));

        Ui.Click(InRow(panel, "天气", "DeleteButton"));
        Ui.Click(InRow(panel, "社区活动报名开始", "DeleteButton"));
        Assert.HasCount(3, panel.Shown);
        Assert.AreEqual("2", panel.TrashCount.Text);
        panel.TrashTab.IsChecked = true;
        Assert.AreEqual("社区活动报名开始,天气", Titles(panel));
        app.Window.UpdateLayout();
        Shots.Save(app.Window, "library-trash");

        Ui.Click(InRow(panel, "天气", "RestoreButton"));
        Assert.AreEqual(edited, favorites.Store.Get(edited.Id), "back with tags and note");
        await Answer<DeleteForeverWindow>(dialog => dialog.Close(), () => Ui.Click(InRow(panel, "社区活动报名开始", "DeleteForeverButton")));
        Assert.HasCount(1, panel.Shown, "cancelled");
        await Answer<DeleteForeverWindow>(dialog =>
        {
            Assert.AreEqual("“社区活动报名开始”会被永久删除，无法恢复。", dialog.BodyText.Text);
            Shots.Save(dialog, "library-delete");
            Ui.Click(dialog.ConfirmButton);
        }, () => Ui.Click(InRow(panel, "社区活动报名开始", "DeleteForeverButton")));
        Assert.HasCount(0, panel.Shown);
        Assert.AreEqual(Texts.Get("Library.TrashIsEmpty"), panel.EmptyText.Text);
        Assert.IsFalse(panel.EmptyButton.IsEnabled);

        panel.AllTab.IsChecked = true;
        foreach (var title in Titles(panel).Split(',')) Ui.Click(InRow(panel, title, "DeleteButton"));
        panel.TrashTab.IsChecked = true;
        await Answer<DeleteForeverWindow>(dialog =>
        {
            Assert.AreEqual("回收站中的 4 条收藏会被永久删除，无法恢复。", dialog.BodyText.Text);
            Ui.Click(dialog.ConfirmButton);
        }, () => Ui.Click(panel.EmptyButton));
        Assert.AreEqual((0, 0), (favorites.Store.Count(), favorites.Store.TrashCount()));
    });

    [TestMethod]
    public Task Panel_OpensWithTheOriginalAccount() => With(async (app, favorites) =>
    {
        var second = app.Deck.Views[1];
        Add(favorites, "https://a.omnideck.test/next.html", "原账号", account: second.Account.Id);
        Add(favorites, "https://a.omnideck.test/index.html?1", "没有账号");
        Add(favorites, Next, "没有栏目的网站");
        Add(favorites, "http://a.omnideck.test/old.html", "旧网址");
        var panel = OpenPanel(app);

        async Task<ColumnView> Open(string title, int count)
        {
            Ui.Click(InRow(panel, title, "OpenButton"));
            await Ui.Until(() => app.Deck.Views.Count == count && app.Deck.Current!.Web is not null, title);
            return app.Deck.Current!;
        }

        var opened = await Open("原账号", 3);
        Assert.AreEqual(1, app.Deck.Views.ToList().IndexOf(opened), "beside the column that was current");
        Assert.AreEqual(("https://a.omnideck.test/next.html", second.Account), (opened.Column.HomeUrl, opened.Account));
        Assert.AreEqual("甲", (await Open("没有账号", 4)).Account.Name, "the first account of the site");
        var created = await Open("没有栏目的网站", 5);
        Assert.AreEqual((SiteB, "主号"), (created.Account.Site, created.Account.Name));

        Assert.AreEqual(Texts.Get("Library.OpenExternal"), InRow(panel, "旧网址", "OpenButton").Content);
        Ui.Click(InRow(panel, "旧网址", "OpenButton"));
        CollectionAssert.AreEqual(new[] { "http://a.omnideck.test/old.html" }, app.System.Opened);
        Assert.HasCount(5, app.Deck.Views);
    });

    // ---- The panel in a window of its own ----

    private static (FavoritesPanel Panel, PanelWindow Window) OpenOwnWindow(TestApp app)
    {
        var panel = OpenPanel(app);
        app.Window.Favorites.Move(toOwnWindow: true);
        var own = app.Window.Favorites.OwnWindow!;
        own.UpdateLayout();
        return (panel, own);
    }

    [TestMethod]
    public Task OwnWindow_KeepsSearchSelectionAndPlace() => With(async (app, favorites) =>
    {
        for (var i = 0; i < 60; i++) Add(favorites, $"https://example.com/{i}", $"示例 {i:00}", "天气");
        var panel = OpenPanel(app);
        panel.SearchBox.Text = "天气";
        await Ui.Until(() => panel.Shown.Count == 60, "search", 3);
        await Task.Delay(300); // the search runs a moment after typing
        InRow(panel, "示例 59", "EditButton");
        // The list only estimates the height of entries out of sight, so the entry at the top is what counts.
        int Top()
        {
            panel.UpdateLayout();
            return Ui.Find<ListBoxItem>(panel.List).Where(r => r.TranslatePoint(new Point(0, r.ActualHeight), panel.List).Y > 1)
                .Min(r => panel.List.ItemContainerGenerator.IndexFromContainer(r));
        }
        Ui.Find<ScrollViewer>(panel.List).First().ScrollToVerticalOffset(900);
        var top = Top();
        Assert.IsGreaterThan(5, top);

        void Check(string where)
        {
            Assert.AreEqual(top, Top(), 1, where);
            Assert.AreEqual(("天气", "示例 59"), (panel.SearchBox.Text, (panel.List.SelectedItem as FavoriteItem)?.Title), where);
        }
        app.Window.Favorites.Move(toOwnWindow: true);
        await Task.Delay(100);
        Check("in its own window");
        app.Window.Favorites.Move(toOwnWindow: false);
        await Task.Delay(100);
        Check("back in the main window");
    });

    /// <summary>The panel can be on another screen than the main window. Its questions have to appear there.</summary>
    [TestMethod]
    public Task OwnWindow_AsksItsQuestionsThere() => With(async (app, favorites) =>
    {
        AddSamples(favorites);
        var (panel, own) = OpenOwnWindow(app);
        app.Window.WindowState = WindowState.Minimized;
        (own.Width, own.Height) = (700, 600);
        (own.Left, own.Top) = (40, 30);
        own.UpdateLayout();
        Shots.Save(own, "library-own-window");

        void IsThere(Window dialog)
        {
            Assert.AreSame(own, dialog.Owner);
            Assert.AreEqual(own.Left + own.ActualWidth / 2, dialog.Left + dialog.ActualWidth / 2, 2, "in the middle");
            Assert.AreEqual(WindowState.Minimized, app.Window.WindowState);
        }
        await Answer<EditFavoriteWindow>(dialog =>
        {
            IsThere(dialog);
            dialog.TagsBox.Text = "出行";
            Ui.Click(dialog.ConfirmButton);
        }, () => Ui.Click(InRow(panel, "示例用户甲：天气预报更新", "EditButton")));
        Assert.AreEqual("出行", panel.Shown[0].Favorite.Tags);

        Ui.Click(InRow(panel, "社区活动报名开始", "DeleteButton"));
        Ui.Click(InRow(panel, "图书馆地图资料开放借阅", "DeleteButton"));
        panel.TrashTab.IsChecked = true;
        void Confirm(DeleteForeverWindow dialog)
        {
            IsThere(dialog);
            Ui.Click(dialog.ConfirmButton);
        }
        await Answer<DeleteForeverWindow>(Confirm, () => Ui.Click(InRow(panel, "社区活动报名开始", "DeleteForeverButton")));
        await Answer<DeleteForeverWindow>(Confirm, () => Ui.Click(panel.EmptyButton));
        Assert.AreEqual((3, 0), (favorites.Store.Count(), favorites.Store.TrashCount()));
    });

    /// <summary>The new column is in the main window, which can be minimised or behind the panel.</summary>
    [TestMethod]
    public Task OwnWindow_OpeningAColumnShowsTheMainWindow() => With(async (app, favorites) =>
    {
        Add(favorites, "https://a.omnideck.test/next.html", "网页", account: app.Deck.Views[1].Account.Id);
        Add(favorites, "http://a.omnideck.test/old.html", "旧网址");
        var (panel, own) = OpenOwnWindow(app);
        app.Window.WindowState = WindowState.Minimized;

        Ui.Click(InRow(panel, "旧网址", "OpenButton"));
        await Task.Delay(300);
        Assert.HasCount(1, app.System.Opened);
        Assert.AreEqual(WindowState.Minimized, app.Window.WindowState, "that one opened in the browser");

        Ui.Click(InRow(panel, "网页", "OpenButton"));
        await Ui.Until(() => app.Window.WindowState == WindowState.Normal, "main window on screen", 5);
        await Ui.Until(() => app.Deck.Views.Count == 3 && app.Deck.Current!.Web is not null, "new column");
        await app.Ready(app.Deck.Current!);
        Assert.AreEqual(app.Deck.Views[2].Account, app.Deck.Current!.Account);
        Assert.IsTrue(app.Deck.Current.IsVisible && own.IsVisible && app.Window.Favorites.IsDetached, "the panel stays where it is");
        foreach (var view in app.Deck.Views.Where(v => v != app.Deck.Current)) Assert.AreEqual(1, await app.Loads(view));
    });

    /// <summary>A short link seen on another site belongs to its platform, and opens with the account of that platform.</summary>
    [TestMethod]
    public Task Panel_OpensAShortLinkWithThePlatformsAccount() => With(async (app, favorites) =>
    {
        var (custom, youTube) = (app.Deck.Views[0], app.Deck.Views[1]);
        favorites.SaveLink(custom, new Uri("https://youtu.be/1"), "一段视频");
        favorites.Popup.IsOpen = false;
        Assert.AreEqual("youtube", favorites.Store.All().Single().Site);
        Ui.Click(InRow(OpenPanel(app), "一段视频", "OpenButton"));
        await Ui.Until(() => app.Deck.Views.Count == 3 && app.Deck.Current!.Web is not null, "new column");
        Assert.AreEqual(youTube.Account, app.Deck.Current!.Account);
        Assert.HasCount(1, app.Services.Accounts.ForSite("youtube"));
    }, (SiteA, "甲", TestApp.A), ("youtube", "工作号", "https://www.youtube.com/"));

    [TestMethod]
    public Task Platforms_AreNamedInTheLanguageOfTheApp() => With((app, favorites) =>
    {
        Add(favorites, "https://user.qzone.qq.com/1", "空间日志");
        Add(favorites, "https://mp.weixin.qq.com/s/1", "一篇文章");
        Add(favorites, "https://weibo.com/1/a", "一条微博");
        Add(favorites, TestApp.A, "其他网站");
        var panel = OpenPanel(app);
        Shots.Save(app.Window, "library-platforms");
        var file = Path.Combine(TestApp.NewFolder(), "a.csv");

        string Tiles()
        {
            panel.UpdateLayout();
            return string.Join(",", Ui.Find<SiteTile>(panel).Select(t => t.ToolTip));
        }
        string Exported()
        {
            Assert.AreEqual(4, favorites.Export(file));
            return string.Join(",", CsvReader.Read(file).Skip(1).Select(r => r[5]));
        }

        Assert.AreEqual("a.omnideck.test,微博,微信,QQ 空间", Exported());
        Assert.AreEqual("a.omnideck.test,微博,微信,QQ 空间", Tiles());
        try
        {
            Preferences.Of(app.Services).SetLanguage("en-US");
            Assert.AreEqual("a.omnideck.test,Weibo,WeChat,Qzone", Exported());
            Assert.AreEqual("a.omnideck.test,Weibo,WeChat,Qzone", Tiles(), "an open panel follows at once");
        }
        finally
        {
            Preferences.Of(app.Services).SetLanguage("zh-CN");
        }
        return Task.CompletedTask;
    });

    /// <summary>Making the list again would lose the keyboard focus and the place in the list.</summary>
    [TestMethod]
    public Task Panel_KeepsItsRowsWhenOnlyAccountsChange() => With((app, favorites) =>
    {
        AddSamples(favorites);
        var panel = OpenPanel(app);
        var rows = panel.List.ItemsSource;
        app.Services.RaiseAccountsChanged();
        Assert.AreSame(rows, panel.List.ItemsSource);
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task Panel_ExportsCsvAndReportsABlockedFile() => With(async (app, favorites) =>
    {
        AddSamples(favorites);
        Add(favorites, TestApp.A, "=危险", account: app.Deck.Views[0].Account.Id);
        favorites.MoveToTrash(favorites.Search.Find("直播").Single());
        var panel = OpenPanel(app);
        panel.SearchBox.Text = "天气";
        await Ui.Until(() => panel.Shown.Count == 1, "search", 3);

        var file = Path.Combine(TestApp.NewFolder(), "导出.csv");
        panel.AskFile = name =>
        {
            Assert.MatchesRegex(@"^OmniDeck 收藏 \d{4}-\d\d-\d\d\.csv$", name);
            return null;
        };
        Ui.Click(panel.ExportButton);
        Assert.AreEqual(Visibility.Collapsed, panel.StatusText.Visibility, "cancelled");
        panel.AskFile = _ => file;
        Ui.Click(panel.ExportButton);
        Assert.AreEqual("已导出 5 条收藏到 导出.csv。", panel.StatusText.Text, "all of them, not only the search result");
        var rows = CsvReader.Read(file);
        CollectionAssert.AreEqual(new[] { "标题", "网址", "标签", "备注", "文字", "网站", "账号", "收藏时间" }, rows[0]);
        CollectionAssert.AreEqual(new[] { "'=危险", TestApp.A, "", "", "", SiteA, "甲" }, rows[1][..7]);
        CollectionAssert.AreEqual(new[] { "示例用户甲：天气预报更新", "https://x.com/sample/status/1", "天气 周末", "出门前再看一次", "", "X", "" }, rows[2][..7]);

        var before = File.ReadAllBytes(file);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read)) Ui.Click(panel.ExportButton);
        StringAssert.StartsWith(panel.StatusText.Text, "不能写入 导出.csv。");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(file));
        app.Window.UpdateLayout();
        Shots.Save(app.Window, "library-export-failed");
        var log = File.ReadAllText(app.Services.Log.CurrentFile);
        StringAssert.Contains(log, "favorites-export-failed");
        foreach (var secret in new[] { "导出.csv", "omnideck.test", "天气", "x.com" }) Assert.DoesNotContain(secret, log);
    });

    [TestMethod]
    public Task Panel_FollowsLanguageAndTheme() => With((app, favorites) =>
    {
        AddSamples(favorites);
        var panel = OpenPanel(app);
        InRow(panel, "示例用户甲：天气预报更新", "OpenButton");
        try
        {
            Texts.Apply("en-US");
            ThemeSwitch.ShowWindows(dark: true);
            app.Window.UpdateLayout();
            Assert.AreEqual("Open in new column", InRow(panel, "示例用户甲：天气预报更新", "OpenButton").Content);
            Assert.IsTrue(Ui.Find<TextBlock>(panel).Any(t => new System.Windows.Documents.TextRange(t.ContentStart, t.ContentEnd).Text == "Note: 出门前再看一次"));
            Shots.Save(app.Window, "library-english-dark");
        }
        finally
        {
            Texts.Apply("zh-CN");
            ThemeSwitch.ShowWindows(dark: false);
        }
        return Task.CompletedTask;
    });

    /// <summary>A popup is a window of its own, so it gets a picture of its own.</summary>
    private static void SaveShot(FavoritePopup popup, string name)
    {
        if (Environment.GetEnvironmentVariable("OMNIDECK_SHOTS") is not { } folder) return;
        var content = (FrameworkElement)popup.Child;
        content.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)content.ActualWidth + 16, (int)content.ActualHeight + 16, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(bitmap) } };
        using var file = File.Create(Path.Combine(Directory.CreateDirectory(folder).FullName, name + ".png"));
        encoder.Save(file);
    }
}
