using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Columns;
using OmniDeck.App.Shell;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;
using OmniDeck.Core.Workspaces;
using OmniDeck.Tests.Assistant;
using OmniDeck.Tests.Columns;
using OmniDeck.Tests.Settings;
using LayoutKind = OmniDeck.Core.Workspaces.LayoutKind;

namespace OmniDeck.Tests.Workspaces;

internal static class Native
{
    public static void Move(Window window, PixelRect to) =>
        SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, to.X, to.Y, to.Width, to.Height, 0x0014 /* no z-order, no activation */);

    public static PixelRect Bounds(Window window)
    {
        GetWindowRect(new WindowInteropHelper(window).Handle, out var r);
        return new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    /// <summary>What Windows says, whatever the window itself believes.</summary>
    public static bool IsShown(Window window) => IsWindowVisible(new WindowInteropHelper(window).Handle);

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);

    [StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Edges{ public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Edges rect);
}

/// <summary>AC4, AC5 and AC7 on the real window with real WebView2 pages, on local test pages only.</summary>
[TestClass]
public sealed class WorkspaceTests
{
    private const string SiteA = "a.omnideck.test";
    private const string SiteB = "b.omnideck.test";

    private static readonly (string, string, string)[] ThreeColumns =
        [(SiteA, "甲", TestApp.A), (SiteA, "乙", TestApp.A), (SiteB, "甲", TestApp.B)];

    /// <summary>Two workspaces: "测试" with the given columns, and "影像" with one column of site B.</summary>
    private static Task With((string, string, string)[] columns, Func<TestApp, WorkspaceManager, long, Task> test, Action<AppServices>? prepare = null) =>
        Ui.Run(async () =>
        {
            var app = await TestApp.StartAsync(Seed(columns), prepare);
            var manager = WorkspaceManager.Of(app.Services);
            try
            {
                await test(app, manager, manager.Store.All()[1].Id);
            }
            finally
            {
                await CloseAsync(app);
            }
        });

    private static string Seed(params (string, string, string)[] columns)
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, columns);
        using var services = new AppServices(new DataPaths(folder));
        var second = services.Columns.AddWorkspace("影像");
        var account = services.Accounts.ForSite(SiteB).FirstOrDefault() ?? services.Accounts.Create(SiteB, "甲");
        services.Columns.Add(second, account.Id, TestApp.B);
        return folder;
    }

    private static async Task CloseAsync(TestApp app)
    {
        foreach (var other in WorkspaceManager.Of(app.Services).Windows.Where(w => w != app.Window)) other.Close();
        await app.CloseAsync();
    }

    [TestInitialize]
    public void ShortTimes()
    {
        DeckView.PauseDelay = TimeSpan.FromMilliseconds(400);
        DeckView.PauseRetry = TimeSpan.FromMilliseconds(700);
    }

    [TestCleanup]
    public void UsualTimes()
    {
        DeckView.PauseDelay = TimeSpan.FromSeconds(5);
        DeckView.PauseRetry = TimeSpan.FromSeconds(30);
    }

    // ---- AC4: layouts ----

    [TestMethod]
    public Task Layout_SwitchedTenTimes_KeepsPagesAndTypedText() => With([.. ThreeColumns, .. ThreeColumns], async (app, _, _) =>
    {
        var deck = app.Deck;
        foreach (var view in deck.Views) await app.Js(view, "text.value='草稿'");
        var buttons = Ui.Find<RadioButton>(app.Window).ToDictionary(b => b.Name);
        for (var i = 0; i < 10; i++)
            foreach (var (name, kind) in new[] { ("MainButton", LayoutKind.Main), ("GridButton", LayoutKind.Grid), ("ColumnsButton", LayoutKind.Columns) })
            {
                Ui.Click(buttons[name]);
                Assert.AreEqual(kind, deck.Layout);
                Assert.IsTrue(buttons[name].IsChecked);
                await Task.Delay(30);
                if (i == 0) Shots.Save(app.Window, "layout-" + kind);
            }
        foreach (var view in deck.Views)
        {
            Assert.AreEqual(1, await app.Loads(view));
            Assert.AreEqual("\"草稿\"", await app.Js(view, "text.value"));
        }
    });

    [TestMethod]
    public Task Layout_PlacesColumnsAndKeepsTheCurrentOneInView() => With([.. ThreeColumns, .. ThreeColumns], (app, manager, _) =>
    {
        var deck = app.Deck;
        deck.SetCurrent(deck.Views[5]);
        deck.SetLayout(LayoutKind.Grid);
        Assert.AreEqual(1, deck.ScrollIndex);
        Assert.AreEqual(Visibility.Visible, deck.Views[5].Visibility);
        Assert.AreEqual(Visibility.Hidden, deck.Views[0].Visibility);
        Assert.IsGreaterThan(Canvas.GetTop(deck.Views[4]), Canvas.GetTop(deck.Views[5]));
        deck.SetLayout(LayoutKind.Main);
        Assert.AreEqual(Visibility.Visible, deck.Views[0].Visibility, "the first column is always there");
        Assert.AreEqual(Visibility.Visible, deck.Views[5].Visibility);
        deck.SetMainRatio(0.6);
        var saved = manager.Store.All()[0];
        Assert.AreEqual(("main", 0.6), (saved.Layout, saved.MainRatio));

        deck.ToggleMaximize(deck.Views[2]);
        deck.SetLayout(LayoutKind.Columns);
        Assert.IsNull(deck.Maximized, "choosing a layout ends the maximised state");
        return Task.CompletedTask;
    });

    /// <summary>The lines between the pages belong to their workspace. They stay where they are when it goes to the background or to another window.</summary>
    [TestMethod]
    public Task Split_StaysWithItsWorkspace() => With([.. ThreeColumns, (SiteB, "乙", TestApp.B)], async (app, manager, second) =>
    {
        var (first, deck) = (app.Deck.WorkspaceId, app.Deck);
        deck.SetLayout(LayoutKind.Grid);
        deck.SetSplit(new DeckSplit(0.7, 0.4));

        await manager.ShowAsync(second, app.Window);
        await app.Ready(app.Deck.Views[0]);
        Assert.AreEqual((0.5, 0.5), (app.Deck.Split.Rows, app.Deck.Split.Columns));
        app.Deck.SetLayout(LayoutKind.Grid);
        app.Deck.SetSplit(new DeckSplit(0.2, 0.8));
        await Ui.Until(() => deck.Views.All(v => v.IsPaused), "paused");
        app.Window.Height += 60; // also changes the size of the workspace in the background
        app.Window.UpdateLayout();
        await Task.Delay(300);
        Assert.IsTrue(deck.Views.All(v => v.IsPaused));

        var window = await manager.OpenInNewWindowAsync(first, app.Window);
        window.UpdateLayout();
        Assert.AreSame(deck, window.Deck);
        Assert.AreEqual(0.7, deck.Views[0].Height / (deck.Views[0].Height + deck.Views[1].Height), 0.01);
        Assert.AreEqual(0.4, deck.Views[0].Width / (deck.Views[0].Width + deck.Views[2].Width), 0.01);
        await Ui.Until(() => deck.Views.All(v => !v.IsPaused), "running again");
        foreach (var view in deck.Views) Assert.AreEqual(1, await app.Loads(view));
        CollectionAssert.AreEqual(new[] { (0.7, 0.4), (0.2, 0.8) }, manager.Store.All().ConvertAll(w => (w.RowRatio, w.GridRatio)));
    });

    // ---- AC5: workspaces ----

    [TestMethod]
    public Task Workspace_SwitchingKeepsPagesOpen() => With(ThreeColumns, async (app, manager, second) =>
    {
        var (first, deck) = (app.Deck.WorkspaceId, app.Deck);
        await app.Js(deck.Views[0], "text.value='草稿'");
        await manager.ShowAsync(second, app.Window);
        Assert.AreEqual(second, app.Deck.WorkspaceId);
        Assert.AreEqual("影像 — OmniDeck", app.Window.Title);
        await app.Ready(app.Deck.Views[0]);
        Assert.IsFalse(deck.IsVisible);

        var clock = Stopwatch.StartNew();
        await manager.ShowNumberAsync(1, app.Window);
        Assert.IsLessThan(1000, clock.ElapsedMilliseconds, "AC9 allows one second");
        Assert.AreSame(deck, app.Deck);
        Assert.AreEqual(first, app.Deck.WorkspaceId);
        Assert.AreEqual(1, await app.Loads(deck.Views[0]));
        Assert.AreEqual("\"草稿\"", await app.Js(deck.Views[0], "text.value"));
        await manager.ShowNumberAsync(9, app.Window);
        Assert.AreSame(deck, app.Deck);
    });

    [TestMethod]
    public Task Workspace_CreateRenameDeleteFromTheRail() => With(ThreeColumns, async (app, manager, second) =>
    {
        async Task Answer<T>(Action<T> answer, Action open) where T : Window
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

        var rail = Ui.Find<WorkspaceRail>(app.Window).Single();
        List<RailItem> Items() => [.. ((ItemsControl)rail.FindName("Items")).Items.Cast<RailItem>()];
        MenuItem Entry(RailItem item, string key) => rail.BuildMenu(item).Items.OfType<MenuItem>().Single(i => i.Header as string == Texts.Get(key));
        await Ui.Until(() => Ui.Find<Button>(rail).Count() == 3, "rail");
        Shots.Save(app.Window, "rail");

        await Answer<WorkspaceNameWindow>(dialog =>
        {
            var (name, confirm) = ((TextBox)dialog.FindName("NameBox"), (Button)dialog.FindName("ConfirmButton"));
            Assert.IsFalse(confirm.IsEnabled);
            name.Text = "影像";
            Assert.IsFalse(confirm.IsEnabled);
            Assert.AreEqual("已有同名的工作空间。", ((TextBlock)dialog.FindName("ErrorText")).Text);
            Shots.Save(dialog, "workspace-name");
            name.Text = "朋友";
            Ui.Click(confirm);
        }, () => Ui.Click((Button)rail.FindName("NewButton")));
        await Ui.Until(() => app.Window.Title == "朋友 — OmniDeck", "new workspace on screen");
        Assert.IsEmpty(app.Deck.Views);
        CollectionAssert.AreEqual(new[] { ("测试", false), ("影像", false), ("朋友", true) }, Items().ConvertAll(i => (i.Name, i.IsCurrent)));

        await Answer<WorkspaceNameWindow>(dialog =>
        {
            ((TextBox)dialog.FindName("NameBox")).Text = "家人";
            Ui.Click((Button)dialog.FindName("ConfirmButton"));
        }, () => Ui.Click(Entry(Items()[2], "Workspace.Rename")));
        Assert.AreEqual("家人 — OmniDeck", app.Window.Title);

        await Answer<DeleteWorkspaceWindow>(dialog => dialog.Close(), () => Ui.Click(Entry(Items()[2], "Workspace.Delete")));
        Assert.HasCount(3, manager.Store.All());
        await Answer<DeleteWorkspaceWindow>(dialog =>
        {
            Assert.AreEqual("删除工作空间“家人”？", dialog.Title);
            Shots.Save(dialog, "workspace-delete");
            Ui.Click((Button)dialog.FindName("ConfirmButton"));
        }, () => Ui.Click(Entry(Items()[2], "Workspace.Delete")));
        await Ui.Until(() => Items().Count == 2, "deleted");
        Assert.AreEqual("测试", manager.Store.All().Single(w => w.Id == app.Deck.WorkspaceId).Name);
        await manager.DeleteAsync(second);
        Assert.IsFalse(Entry(Items().Single(), "Workspace.Delete").IsEnabled, "the last one stays");
    });

    [TestMethod]
    public Task Workspace_DeletedWhileOpen_ClosesItsPagesAndKeepsTheLogin() => With(ThreeColumns, async (app, manager, second) =>
    {
        var deck = app.Deck;
        var account = deck.Views[0].Account;
        await app.Login(deck.Views[0], "jia");
        await manager.DeleteAsync(deck.WorkspaceId);
        Assert.AreEqual(second, app.Deck.WorkspaceId);
        Assert.IsFalse(app.Services.Decks.Contains(deck));
        Assert.IsTrue(deck.Views.All(v => v.Web is null));
        var again = await app.Deck.AddAsync(account, new Uri(TestApp.A));
        await app.Ready(again);
        Assert.AreEqual("jia|jia|jia", await app.Who(again));
    });

    // ---- AC5: windows ----

    [TestMethod]
    public Task Windows_ShowEachWorkspaceOnce() => With(ThreeColumns, async (app, manager, second) =>
    {
        // Open it here first, so that the pages have to move to the new window.
        await manager.ShowAsync(second, app.Window);
        var moved = app.Deck;
        await app.Ready(moved.Views[0]);
        await app.Js(moved.Views[0], "text.value='草稿'");
        await manager.ShowNumberAsync(1, app.Window);
        await Ui.Until(() => moved.Views[0].IsPaused, "paused before it moves");

        var window = await manager.OpenInNewWindowAsync(second, app.Window);
        Assert.AreSame(moved, window.Deck);
        Assert.HasCount(2, manager.Windows);
        await Ui.Until(() => !moved.Views[0].IsPaused, "running again");
        Assert.AreEqual(1, await app.Loads(moved.Views[0]));
        Assert.AreEqual("\"草稿\"", await app.Js(moved.Views[0], "text.value"));

        Assert.AreSame(window, await manager.OpenInNewWindowAsync(second, app.Window));
        await manager.ShowAsync(second, app.Window);
        Assert.AreNotEqual(second, app.Deck.WorkspaceId, "the other window comes forward instead");
        Assert.HasCount(2, manager.Windows);

        // Only the workspace used last is heard, also across windows.
        window.Deck.SetCurrent(moved.Views[0]);
        Assert.IsFalse(moved.Views[0].Web!.CoreWebView2.IsMuted);
        Assert.IsTrue(app.Deck.Views[0].Web!.CoreWebView2.IsMuted);

        window.Close();
        Assert.HasCount(1, manager.Windows);
        await manager.ShowAsync(second, app.Window);
        await app.Ready(app.Deck.Views[0]);
    });

    /// <summary>The window of the deleted workspace stays a moment longer, because its page is still being created.</summary>
    [TestMethod]
    public Task Delete_WhileItsWindowIsStillOpeningThePage() => With(ThreeColumns, async (app, manager, second) =>
    {
        var opening = manager.OpenInNewWindowAsync(second, app.Window);
        var column = manager.Windows[1].Deck.Views.Single();
        Assert.IsFalse(column.Creating.IsCompleted);
        await manager.DeleteAsync(second); // both workspaces are on screen, so the window closes
        await Ui.Until(() => manager.Windows.Count == 1, "closed window");
        await opening.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.HasCount(1, manager.Store.All());
        Assert.HasCount(1, manager.Store.Windows());
        Assert.IsNull(column.Web);
        Assert.AreEqual(1, await app.Loads(app.Deck.Views[0]));
    });

    private static async Task<(TestApp App, WorkspaceManager Manager)> Reopen(string folder)
    {
        var app = await TestApp.StartAsync(folder);
        var manager = WorkspaceManager.Of(app.Services);
        await manager.OpenOtherWindowsAsync();
        return (app, manager);
    }

    private static void AssertSame(PixelRect expected, PixelRect actual) => Assert.AreEqual(expected, actual);

    [TestMethod]
    public Task Restore_AfterForcedEnd() => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, ThreeColumns);
        await CrashHost.RunAndKillAsync(folder);

        var (app, manager) = await Reopen(folder);
        Assert.HasCount(2, manager.Windows);
        var (deck, other) = (app.Deck, manager.Windows[1]);
        Assert.AreEqual(LayoutKind.Main, deck.Layout);
        Assert.AreEqual(0.6, deck.MainRatio);
        Assert.AreEqual((0.7, 0.4), (deck.Split.Rows, deck.Split.Columns));
        Assert.AreEqual(0.7, deck.Views[1].Height / (deck.Views[1].Height + deck.Views[2].Height), 0.01);
        Assert.AreEqual((0.3, 0.6), (other.Deck.Split.Rows, other.Deck.Split.Columns));
        CollectionAssert.AreEqual(new[] { "b.omnideck.test 甲 400 1", "a.omnideck.test 甲 520 1", "a.omnideck.test 乙 400 0.8" },
            deck.Views.Select(v => FormattableString.Invariant($"{v.Account.Site} {v.Account.Name} {v.Column.Width} {v.Column.Zoom}")).ToArray());
        Assert.AreEqual(0.8, deck.Views[2].Web!.ZoomFactor, 0.001);
        Assert.AreEqual(deck.Views[1], deck.Current);
        Assert.AreEqual("影像 — OmniDeck", other.Title);
        Assert.AreEqual(LayoutKind.Grid, other.Deck.Layout);
        Assert.AreEqual(TestApp.B, other.Deck.Views.Single().Column.HomeUrl);
        AssertSame(CrashHost.FirstBounds, Native.Bounds(app.Window));
        AssertSame(CrashHost.SecondBounds, Native.Bounds(other));
        await CloseAsync(app);
    });

    [TestMethod]
    public Task Restore_AfterNormalClose() => Ui.Run(async () =>
    {
        var folder = Seed(ThreeColumns);
        var app = await TestApp.StartAsync(folder);
        var manager = WorkspaceManager.Of(app.Services);
        var second = manager.Store.All()[1].Id;
        var window = await manager.OpenInNewWindowAsync(second, app.Window);
        var place = new PixelRect(80, 60, 1000, 700);
        Native.Move(window, place);
        window.WindowState = WindowState.Maximized;
        Native.Move(app.Window, new PixelRect(30, 20, 1200, 720));
        await CloseAsync(app); // at once: closing has to save what is still waiting

        (app, manager) = await Reopen(folder);
        Assert.HasCount(2, manager.Windows, "windows closed together come back together");
        AssertSame(new PixelRect(30, 20, 1200, 720), Native.Bounds(app.Window));
        window = manager.Windows[1];
        Assert.AreEqual(second, window.Deck.WorkspaceId);
        Assert.AreEqual(WindowState.Maximized, window.WindowState);
        window.WindowState = WindowState.Normal;
        await Ui.Until(() => Native.Bounds(window) == place, "size before it was maximised", 5);

        // A window closed on its own stays closed.
        WorkspaceManager.ClosedTogether = TimeSpan.FromMilliseconds(100);
        try
        {
            window.Close();
            await Ui.Until(() => manager.Store.Windows().Count == 1, "closed window forgotten");
        }
        finally
        {
            WorkspaceManager.ClosedTogether = TimeSpan.FromSeconds(5);
        }
        await manager.ShowAsync(second, app.Window);
        await app.CloseAsync();
        (app, manager) = await Reopen(folder);
        Assert.HasCount(1, manager.Windows);
        Assert.AreEqual(second, app.Deck.WorkspaceId, "the workspace shown last is shown again");
        await app.CloseAsync();
    });

    [TestMethod]
    public Task Restore_WindowOutsideEveryScreenComesBack() => Ui.Run(async () =>
    {
        var folder = Seed(ThreeColumns);
        using (var db = Database.Open(new DataPaths(folder).Database))
        {
            var store = new WorkspaceStore(db);
            store.AddWindow(store.All()[0].Id, new PixelRect(9000, 9000, 1000, 700), false);
        }
        var app = await TestApp.StartAsync(folder);
        var screens = WindowPlacer.Screens();
        Assert.IsTrue(ScreenRule.IsReachable(Native.Bounds(app.Window), screens));

        // While running: the screen under the window disappears.
        var elsewhere = new ScreenArea(new PixelRect(300, 200, 900, 600), true);
        Native.Move(app.Window, new PixelRect(0, 0, 1000, 700));
        try
        {
            WindowPlacer.Screens = () => [elsewhere];
            WorkspaceManager.Of(app.Services).CheckScreens();
        }
        finally
        {
            WindowPlacer.Screens = () => screens;
        }
        Assert.AreEqual(new PixelRect(300, 200, 900, 600), Native.Bounds(app.Window));
        await app.CloseAsync();
    });

    /// <summary>A side panel in a window of its own can be lost with its screen just like a main window.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task Restore_PanelWindowComesBackWhenItsScreenIsGone(bool maximized) => With(ThreeColumns, async (app, manager, _) =>
    {
        var dock = app.Window.Assistant;
        dock.Show();
        dock.Move(toOwnWindow: true);
        var own = dock.OwnWindow!;
        var screens = WindowPlacer.Screens();
        var elsewhere = new ScreenArea(new PixelRect(300, 200, 900, 600), true);
        Native.Move(own, new PixelRect(0, 0, 1000, 700));
        if (maximized) own.WindowState = WindowState.Maximized;
        try
        {
            WindowPlacer.Screens = () => [elsewhere];
            manager.CheckScreens();
            if (maximized) own.WindowState = WindowState.Normal;
            await Ui.Until(() => Native.Bounds(own) == new PixelRect(300, 200, 900, 600), "back in view", 5);

            // One that can still be reached stays where the user has put it.
            Native.Move(own, new PixelRect(700, 500, 900, 600));
            manager.CheckScreens();
            Assert.AreEqual(new PixelRect(700, 500, 900, 600), Native.Bounds(own));
        }
        finally
        {
            WindowPlacer.Screens = () => screens;
        }
        Assert.IsTrue(dock.IsDetached);
    });

    /// <summary>The further windows of the last session open behind the first one. Later they are windows like any other, also after the notification area.</summary>
    [TestMethod]
    public Task Restore_SecondWindowCanBeHiddenAndShownWhileMaximised() => Ui.Run(async () =>
    {
        var folder = Seed(ThreeColumns);
        using (var db = Database.Open(new DataPaths(folder).Database))
        {
            var store = new WorkspaceStore(db);
            store.AddWindow(store.All()[0].Id, new PixelRect(30, 20, 1200, 720), false);
            store.AddWindow(store.All()[1].Id, new PixelRect(80, 60, 1000, 700), true);
        }
        var (app, manager) = await Reopen(folder);
        var window = manager.Windows[1];
        Assert.AreEqual(WindowState.Maximized, window.WindowState);
        window.Hide();
        window.BringForward();
        Assert.IsTrue(Native.IsShown(window));
        Assert.AreEqual(WindowState.Maximized, window.WindowState);
        await CloseAsync(app);
    });

    /// <summary>While only the icon in the notification area is left, a change of the screens must not bring the windows up.</summary>
    [TestMethod]
    [DataRow(WindowState.Normal)]
    [DataRow(WindowState.Maximized)]
    public Task Restore_HiddenWindowsStayHiddenAndComeBackInView(WindowState state) => With(ThreeColumns, async (app, manager, _) =>
    {
        var dock = app.Window.Assistant;
        dock.Show();
        dock.Move(toOwnWindow: true);
        Window[] both = [app.Window, dock.OwnWindow!];
        foreach (var window in both)
        {
            Native.Move(window, new PixelRect(0, 0, 1000, 700));
            window.WindowState = state;
            window.ShowActivated = true; // as in the program; WPF refuses to show a maximised window without
        }
        var screens = WindowPlacer.Screens();
        app.Window.Hide(); // takes the panel along
        try
        {
            WindowPlacer.Screens = () => [new ScreenArea(new PixelRect(300, 200, 900, 600), true)];
            manager.CheckScreens();
            await Task.Delay(200);
            Assert.IsFalse(both.Any(Native.IsShown));
            app.Window.Show();
            Assert.IsTrue(both.All(Native.IsShown));
            foreach (var window in both)
            {
                await Ui.Until(() => window.WindowState == state, "state", 5);
                await Task.Delay(200);
                window.WindowState = WindowState.Normal;
                await Ui.Until(() => Native.Bounds(window) == new PixelRect(300, 200, 900, 600), $"{window.GetType().Name} back in view", 5);
            }
        }
        finally
        {
            WindowPlacer.Screens = () => screens;
        }
    });

    // ---- AC7: failures ----

    private static FailureView Message(ColumnView view) => (FailureView)((ContentControl)view.FindName("MessageHost")).Content;

    /// <summary>Ends the page's own process the way a crash does.</summary>
    private static void Crash(ColumnView view) => view.Web!.CoreWebView2.Navigate("edge://crash");

    [TestMethod]
    public Task Crash_StaysInItsColumnUntilTheNextPage() => With([(SiteA, "甲", TestApp.A), (SiteB, "甲", TestApp.B)], async (app, _, _) =>
    {
        var (broken, other) = (app.Deck.Views[0], app.Deck.Views[1]);
        await app.Js(other, "text.value='草稿'");
        Crash(broken);
        await Ui.Until(() => broken.HasFailed, "message in the column");
        var message = Message(broken);
        Assert.AreEqual("这个网页停止运行了", ((TextBlock)message.FindName("TitleText")).Text);
        Shots.Save(app.Window, "crash");
        Assert.IsFalse(other.HasFailed);
        Assert.AreEqual("\"草稿\"", await app.Js(other, "text.value"));

        // Reloading the crash address would crash again. The next test covers the button.
        broken.Web!.CoreWebView2.Navigate(TestApp.A);
        await Ui.Until(() => !broken.HasFailed, "page again");
        await app.Ready(broken);
        Assert.AreEqual(1, await app.Loads(other));
    });

    [TestMethod]
    public Task Crash_OfTheRendererProcess_ReloadButtonRestoresTheSamePage() => With([(SiteA, "甲", TestApp.A), (SiteB, "甲", TestApp.B)], async (app, _, _) =>
    {
        var (broken, other) = (app.Deck.Views[0], app.Deck.Views[1]);
        var process = await RendererOf(broken);
        Assert.AreNotEqual(process, await RendererOf(other));
        using (var renderer = Process.GetProcessById(process)) renderer.Kill(); // a page of this test, started by this test
        await Ui.Until(() => broken.HasFailed, "message in the column");
        Ui.Click((Button)Message(broken).FindName("ReloadButton"));
        await Ui.Until(() => !broken.HasFailed, "page again");
        await app.Ready(broken);
        Assert.AreEqual(TestApp.A, broken.CurrentUrl);
        Assert.IsFalse(other.HasFailed);
        Assert.AreEqual(1, await app.Loads(other));
    });

    private static async Task<int> RendererOf(ColumnView view)
    {
        var core = view.Web!.CoreWebView2;
        foreach (var process in await core.Environment.GetProcessExtendedInfosAsync())
            if (process.ProcessInfo.Kind == CoreWebView2ProcessKind.Renderer && process.AssociatedFrameInfos.Any(f => f.FrameId == core.FrameId))
                return process.ProcessInfo.ProcessId;
        throw new AssertFailedException("no renderer process found");
    }

    [TestMethod]
    public Task Browser_FailureReopensPagesOnceThenWaitsForTheUser() => With(ThreeColumns, async (app, manager, second) =>
    {
        await manager.ShowAsync(second, app.Window);
        await app.Ready(app.Deck.Views[0]);
        var hidden = app.Deck;
        await manager.ShowNumberAsync(1, app.Window);

        void EndBrowser()
        {
            using var browser = Process.GetProcessById((int)app.Deck.Views[0].Web!.CoreWebView2.BrowserProcessId);
            browser.Kill(); // started by this test
        }

        var before = app.Deck.Views[0].Web;
        EndBrowser();
        await Ui.Until(() => app.Deck.Views.All(v => v.Web is not null && v.Web != before), "pages opened again", 30);
        foreach (var view in app.Deck.Views) await app.Ready(view);
        Assert.IsTrue(app.Deck.Views.All(v => !v.HasFailed));
        Assert.IsNull(hidden.Views[0].Web, "a workspace in the background waits until it is shown");
        await manager.ShowAsync(second, app.Window);
        await app.Ready(hidden.Views[0]);
        await manager.ShowNumberAsync(1, app.Window);

        EndBrowser();
        await Ui.Until(() => app.Deck.Views.All(v => v.HasFailed), "message in every column", 30);
        await Task.Delay(500);
        Assert.IsTrue(app.Deck.Views.All(v => v.Web is null), "no endless restarts");
        foreach (var view in app.Deck.Views.ToList()) Ui.Click((Button)Message(view).FindName("ReloadButton"));
        foreach (var view in app.Deck.Views) await app.Ready(view);
        Assert.IsTrue(app.Deck.Views.All(v => !v.HasFailed));
    });

    [TestMethod]
    public Task LoadError_ShowsTheReasonAndDisappearsWithTheNextPage() => With([(SiteA, "甲", TestApp.A), (SiteB, "甲", TestApp.B)], async (app, _, _) =>
    {
        var view = app.Deck.Views[0];
        view.Web!.CoreWebView2.Navigate("https://missing.omnideck.invalid/");
        await Ui.Until(() => view.HasFailed, "message", 30);
        var message = Message(view);
        Assert.AreEqual("打不开这个网页", ((TextBlock)message.FindName("TitleText")).Text);
        Shots.Save(app.Window, "load-error");
        Ui.Click((Button)message.FindName("ExternalButton"));
        CollectionAssert.AreEqual(new[] { "https://missing.omnideck.invalid/" }, app.System.Opened);
        view.Web.CoreWebView2.Navigate(TestApp.A);
        await Ui.Until(() => !view.HasFailed, "page");

        // A page that answers with 404 is the site's business.
        view.Web.CoreWebView2.Navigate("https://missing.omnideck.test/");
        await Ui.Until(() => view.PageTitle == "没有这一页", "404 page");
        await Task.Delay(700);
        Assert.IsFalse(view.HasFailed);
        Assert.AreEqual("true", await app.Js(view, "!!document.getElementById('own')"));
        Assert.DoesNotContain("omnideck.invalid", File.ReadAllText(app.Services.Log.CurrentFile));
    });

    /// <summary>
    /// "Sign in" or a link pressed while a slow page is still arriving ends that page early. The browser reports
    /// it like a lost connection, but nothing is wrong and no message may appear, not even for a moment.
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task LoadError_NotShownForAPageThatWasReplaced(bool halfArrived) => With([(SiteA, "甲", TestApp.A)], async (app, _, _) =>
    {
        var view = app.Deck.Views[0];
        var core = view.Web!.CoreWebView2;
        using var slow = new BadServer(halfArrived ? BadServer.Kind.StopsHalfway : BadServer.Kind.Silent);
        var ends = new List<string>();
        core.NavigationCompleted += (_, e) => ends.Add($"{e.WebErrorStatus} failed={view.HasFailed}");
        for (var i = 0; i < 5; i++)
        {
            core.Navigate(slow.Address);
            var asked = i + 1;
            await Ui.Until(() => slow.Requests >= asked, "request to the slow server");
            await Task.Delay(200);
            ends.Clear();
            core.Navigate(TestApp.A);
            await Ui.Until(() => ends.Any(e => e.StartsWith("Unknown", StringComparison.Ordinal)), "next page");
            Assert.IsFalse(ends.Any(e => e.EndsWith("True", StringComparison.Ordinal)), string.Join("; ", ends));
        }
    });

    [TestMethod]
    [DataRow(BadServer.Kind.Refuses, "Failure.Other")]
    [DataRow(BadServer.Kind.HangsUp, "Failure.Other")]
    [DataRow(BadServer.Kind.UnknownCertificate, "Failure.Certificate")]
    public Task LoadError_NamesTheReasonOfRealFailures(BadServer.Kind kind, string hint) => With([(SiteA, "甲", TestApp.A)], async (app, _, _) =>
    {
        var view = app.Deck.Views[0];
        using var server = new BadServer(kind);
        view.Web!.CoreWebView2.Navigate(server.Address);
        await Ui.Until(() => view.HasFailed, "message", 30);
        Assert.AreEqual(Texts.Get(hint), ((TextBlock)Message(view).FindName("HintText")).Text);
    });

    /// <summary>Pages can be dragged down to a small height. Without its button a failed column could not be brought back there.</summary>
    [TestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public Task Failure_ButtonsStayInTheLowestColumn(string language) => With([.. ThreeColumns, (SiteB, "乙", TestApp.B)], (app, _, _) =>
    {
        try
        {
            Texts.Apply(language);
            var (deck, view, reloads) = (app.Deck, app.Deck.Views[0], 0);
            deck.SetLayout(LayoutKind.Grid);
            foreach (var hint in new[] { "Failure.NoServer", "Failure.Certificate" /* the longest */ })
            {
                view.ShowMessage(new FailureView("Failure.CannotOpen", hint, () => reloads++, () => { }));
                foreach (var columns in new[] { 0.5, 0 })
                    foreach (var rows in new[] { 0.5, 0.4, 0.3, 0 })
                    {
                        deck.SetSplit(new DeckSplit(rows, columns));
                        app.Window.UpdateLayout();
                        Shots.Save(app.Window, $"failure-{language}-{hint}-{view.Width:0}x{view.Height:0}");
                        var (name, message) = ($"{hint} {view.Width:0}×{view.Height:0}", Message(view));
                        foreach (var part in new[] { "ReloadButton", "ExternalButton", "TitleText" }.Select(n => (FrameworkElement)message.FindName(n)))
                            foreach (var corner in new[] { new Point(2, 2), new Point(part.ActualWidth - 2, part.ActualHeight - 2) })
                            {
                                var at = part.TranslatePoint(corner, view);
                                Assert.IsTrue(at.X > 0 && at.Y > 36 && at.X < view.ActualWidth && at.Y < view.ActualHeight, $"{name}: {part.Name} at {at}");
                            }
                    }
            }
            Assert.AreEqual((DeckColumn.MinWidth, DeckSplit.MinHeight), (Math.Round(view.Width), Math.Round(view.Height)));
            Ui.Click((Button)Message(view).FindName("ReloadButton"));
            Assert.AreEqual(1, reloads);
        }
        finally
        {
            Texts.Apply("zh-CN");
        }
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task LoadError_NotShownForADownload() => With([(SiteA, "甲", TestApp.A)], async (app, _, _) =>
    {
        var view = app.Deck.Views[0];
        var core = view.Web!.CoreWebView2;
        using var server = new BadServer(BadServer.Kind.SendsAFile);
        bool asked = false, ended = false;
        core.DownloadStarting += (_, e) => asked = e.Cancel = true; // nothing is saved by the test
        core.NavigationCompleted += (_, _) => ended = true;
        core.Navigate(server.Address);
        await Ui.Until(() => asked && ended, "download");
        await Task.Delay(300);
        Assert.IsFalse(view.HasFailed);
        Assert.AreEqual(1, await app.Loads(view), "the page before is still there");
    });

    /// <summary>A server on this computer that fails in one certain way.</summary>
    public sealed class BadServer : IDisposable
    {
        public enum Kind { Silent, StopsHalfway, Refuses, HangsUp, UnknownCertificate, SendsAFile }

        private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
        private readonly List<System.Net.Sockets.TcpClient> _clients = [];
        private int _requests;

        public BadServer(Kind kind)
        {
            _listener.Start();
            var scheme = kind == Kind.UnknownCertificate ? "https" : "http";
            Address = $"{scheme}://127.0.0.1:{((System.Net.IPEndPoint)_listener.LocalEndpoint).Port}/";
            if (kind == Kind.Refuses) _listener.Stop();
            else _ = ServeAsync(kind);
        }

        public string Address { get; }
        public int Requests => Volatile.Read(ref _requests);

        private async Task ServeAsync(Kind kind)
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    _clients.Add(client);
                    _ = AnswerAsync(client, kind);
                }
            }
            catch (Exception e) when (e is System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                // The test is over.
            }
        }

        private async Task AnswerAsync(System.Net.Sockets.TcpClient client, Kind kind)
        {
            try
            {
                var stream = client.GetStream();
                if (kind == Kind.UnknownCertificate)
                {
                    using var certificate = SelfSigned();
                    using var secure = new System.Net.Security.SslStream(stream);
                    await secure.AuthenticateAsServerAsync(certificate);
                    return;
                }
                // The browser also opens connections in reserve, which never ask for anything.
                var asked = new byte[4096];
                if (await stream.ReadAsync(asked) == 0) return;
                if (asked.AsSpan().StartsWith("GET /before "u8))
                {
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 34\r\nConnection: close\r\n\r\n<!doctype html><p>The page before."u8.ToArray());
                    client.Close();
                    return;
                }
                if (asked.AsSpan().StartsWith("GET /favicon.ico "u8)) return;
                if (kind == Kind.StopsHalfway)
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 100000\r\nCache-Control: no-store\r\n\r\n<!doctype html><p>slow"u8.ToArray());
                if (kind == Kind.SendsAFile)
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=a.bin\r\nContent-Length: 3\r\n\r\nabc"u8.ToArray());
                if (kind == Kind.HangsUp) client.Close();
                Interlocked.Increment(ref _requests);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Security.Authentication.AuthenticationException)
            {
                // The browser gave up first.
            }
        }

        /// <summary>Exists only in memory; nothing is added to the certificates of Windows.</summary>
        private static System.Security.Cryptography.X509Certificates.X509Certificate2 SelfSigned()
        {
            using var key = System.Security.Cryptography.RSA.Create(2048);
            var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=127.0.0.1", key,
                System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            // The server side of Windows needs a key that went through this format.
            return System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(
                made.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12), null);
        }

        public void Dispose()
        {
            _listener.Stop();
            foreach (var client in _clients) client.Dispose();
        }
    }

    [TestMethod]
    public Task Offline_BarAppearsAndGoesAway()
    {
        var online = true;
        NetworkState? network = null;
        return With([(SiteA, "甲", TestApp.A)], async (app, _, _) =>
        {
            var bar = Ui.Find<OfflineBar>(app.Window).Single();
            Assert.AreEqual(Visibility.Collapsed, bar.Visibility);
            online = false;
            network!.AdaptersChanged();
            Assert.AreEqual(Visibility.Visible, bar.Visibility);
            app.Window.UpdateLayout();
            Shots.Save(app.Window, "offline");
            Assert.IsGreaterThan(20, bar.ActualHeight);
            var deckTop = app.Deck.TranslatePoint(new Point(), app.Window).Y;
            Assert.IsGreaterThanOrEqualTo(bar.TranslatePoint(new Point(0, bar.ActualHeight), app.Window).Y, deckTop, "the bar must not lie on a page");
            online = true;
            network.AdaptersChanged();
            Assert.AreEqual(Visibility.Collapsed, bar.Visibility);
            network.PageSawNoNetwork();
            Assert.AreEqual(Visibility.Visible, bar.Visibility);
            network.PageLoaded();
            Assert.AreEqual(Visibility.Collapsed, bar.Visibility);
            Assert.AreEqual(1, await app.Loads(app.Deck.Views[0]));
        }, services => services.UseNetwork(network = new NetworkState(() => online)));
    }

    // ---- AC7: pausing ----

    /// <summary>
    /// Longest time in seconds without a tick of a timer inside the page since the last call. The time of the
    /// call counts as the first tick, because a page may be hidden before its timer has ticked at all.
    /// </summary>
    private static async Task<double> LongestPause(TestApp app, ColumnView view) => JsonSerializer.Deserialize<double>(await app.Js(view,
        "(() => { const t = window.ticks || []; let m = 0; for (let i = 1; i < t.length; i++) m = Math.max(m, t[i] - t[i-1]);" +
        "window.ticks = [Date.now()]; clearInterval(window.timer); window.timer = setInterval(() => ticks.push(Date.now()), 100); return m / 1000; })()"));

    [TestMethod]
    public Task Pause_StopsPagesOfHiddenWorkspacesExceptKeepAlive() => With(ThreeColumns, async (app, manager, second) =>
    {
        var deck = app.Deck;
        var (normal, keep) = (deck.Views[0], deck.Views[2]);
        var entry = keep.BuildMenu().Items.OfType<MenuItem>().Single(i => i.Header as string == "不自动暂停");
        Ui.Click(entry);
        Assert.IsTrue(app.Services.Columns.Column(keep.Column.Id)!.KeepAlive);
        foreach (var view in new[] { normal, keep }) await LongestPause(app, view);

        await manager.ShowAsync(second, app.Window);
        Assert.IsTrue(normal.Web!.CoreWebView2.IsMuted, "a hidden workspace is silent at once");
        await Ui.Until(() => normal.IsPaused && deck.Views[1].IsPaused, "paused");
        Assert.IsFalse(keep.IsPaused);
        await Task.Delay(4000);
        await manager.ShowNumberAsync(1, app.Window);
        await Ui.Until(() => !normal.IsPaused, "running again");
        await Task.Delay(500);

        Assert.IsFalse(normal.Web.CoreWebView2.IsMuted);
        Assert.IsGreaterThan(3.5, await LongestPause(app, normal), "the timer stood still");
        Assert.IsLessThan(2.5, await LongestPause(app, keep), "the browser slows hidden timers to one per second, but they go on");
        Assert.AreEqual(1, await app.Loads(normal));
    });

    /// <summary>These pages are created out of sight, so the browser first has to learn that they are hidden.</summary>
    [TestMethod]
    public Task Pause_IncludesColumnsThatWereNeverOnScreen() => With([.. ThreeColumns, .. ThreeColumns], async (app, manager, second) =>
    {
        var deck = app.Deck;
        Assert.AreEqual(Visibility.Hidden, deck.Views[5].Visibility);
        await manager.ShowAsync(second, app.Window);
        await Ui.Until(() => deck.Views.All(v => v.IsPaused), "all paused");
        await manager.ShowNumberAsync(1, app.Window);
        deck.ScrollTo(99);
        await Ui.Until(() => !deck.Views[5].IsPaused, "running once it is on screen");
        Assert.AreEqual("\"visible\"", await app.Js(deck.Views[5], "document.visibilityState"));
        Assert.AreEqual(1, await app.Loads(deck.Views[5]));
    });

    [TestMethod]
    public Task Pause_SwitchedAwayWhilePagesAreStillStarting() => Ui.Run(async () =>
    {
        var folder = Seed(ThreeColumns);
        var services = new AppServices(new DataPaths(folder)) { System = new FakeSystem() };
        var window = Program.CreateMainWindow(services);
        window.ShowActivated = false;
        window.Show();
        var manager = WorkspaceManager.Of(services);
        var deck = window.Deck;
        var loading = window.LoadAsync();
        await manager.ShowAsync(manager.Store.All()[1].Id, window);
        await loading;
        await Ui.Until(() => deck.Views.Count == 3 && deck.Views.All(v => v.IsPaused), "all paused");
        window.Close();
        services.Dispose();
    });

    [TestMethod]
    public Task Pause_AlsoWhileMinimised() => With(ThreeColumns, async (app, _, _) =>
    {
        var view = app.Deck.Views[0];
        app.Window.WindowState = WindowState.Minimized;
        await Ui.Until(() => view.IsPaused, "paused");
        app.Window.WindowState = WindowState.Normal;
        await Ui.Until(() => !view.IsPaused, "running again");
        Assert.AreEqual(1, await app.Loads(view));
    });

    [TestMethod]
    public Task Pause_ClearedAccountInTheBackgroundIsPausedAgain() => With(ThreeColumns, async (app, manager, second) =>
    {
        var view = app.Deck.Views[0];
        await app.Login(view, "jia");
        await manager.ShowAsync(second, app.Window);
        await Ui.Until(() => view.IsPaused, "paused");
        Assert.AreEqual(ClearResult.Cleared, await app.Services.ClearAccountAsync(view.Account.Id));
        await Ui.Until(() => view.IsPaused, "new page paused too");
        await manager.ShowNumberAsync(1, app.Window);
        await app.Ready(view);
        Assert.AreEqual("||", await app.Who(view));
    });

    /// <summary>
    /// Sign-in windows stay in the app. Someone may look into another workspace meanwhile, for example for a code:
    /// the window must go on working while the page that opened it is paused, and that page must get the answer.
    /// </summary>
    [TestMethod]
    public Task Pause_SignInWindowGoesOnAndItsPageGetsTheAnswer() => With(ThreeColumns, async (app, manager, second) =>
    {
        var view = app.Deck.Views[0];
        await app.Js(view, "window.answers=[]; addEventListener('message', e => answers.push(e.data))");
        await TestApp.Gesture(view.Web!.CoreWebView2, "openLogin()");
        await Ui.Until(() => app.Services.Popups is [{ Web: not null }], "sign-in window");
        var popup = app.Services.Popups[0].Web!.CoreWebView2;
        await Ui.Until(async () => await popup.ExecuteScriptAsync("typeof finish") == "\"function\"", "sign-in page");

        await manager.ShowAsync(second, app.Window);
        await Ui.Until(() => view.IsPaused, "paused");
        await popup.ExecuteScriptAsync("window.n = 0; setInterval(() => n++, 50)");
        await Ui.Until(async () => int.Parse(await popup.ExecuteScriptAsync("n")) > 5, "the sign-in page keeps running");
        await popup.ExecuteScriptAsync("opener.postMessage('done', '*'); finish('jia')");
        await Ui.Until(() => app.Services.Popups.Count == 0, "the window closes itself");

        await manager.ShowNumberAsync(1, app.Window);
        await Ui.Until(async () => await app.Js(view, "answers.join()") == "\"done\"", "answer");
        Assert.StartsWith("jia|", await app.Who(view));
        Assert.AreEqual(1, await app.Loads(view));
    });

    // ---- A wide side panel ----

    private sealed class WideDock(MainWindow window, Border panel) : SideDock<Border>(window, panel, 900, "Icon.Zoom", "Add.Title");

    /// <summary>A diagram needs a wide panel, which leaves little room for the columns. They come back exactly as they were.</summary>
    [TestMethod]
    [DataRow(LayoutKind.Main)]
    [DataRow(LayoutKind.Grid)]
    public Task WidePanel_StackedLayoutsMakeRoomAndComeBack(LayoutKind kind) => With([.. ThreeColumns, .. ThreeColumns], async (app, manager, _) =>
    {
        var (window, deck) = (app.Window, app.Deck);
        var dock = new WideDock(window, new Border());
        window.Width = 1400;
        deck.SetLayout(kind);
        deck.SetMainRatio(0.6);
        deck.SetSplit(new DeckSplit(0.7, 0.4));
        deck.SetCurrent(deck.Views[4]);
        window.UpdateLayout();
        deck.ScrollTo(1);
        foreach (var view in deck.Views) await app.Js(view, "text.value='草稿'");
        Rect PlaceOf(FrameworkElement e) => e.TransformToAncestor(window).TransformBounds(new Rect(e.RenderSize));
        Rect[] Places() => [.. deck.Views.Select(v => v.IsVisible ? PlaceOf(v) : Rect.Empty)];
        window.UpdateLayout();
        var (places, saved) = (Places(), manager.Store.All()[0]);

        for (var i = 0; i < 3; i++)
        {
            dock.Show();
            window.UpdateLayout();
            Assert.AreEqual(900, dock.Panel.ActualWidth, 1);
            var shown = Places().Where(r => !r.IsEmpty).ToList();
            Assert.IsGreaterThan(1, shown.Count);
            if (i == 0) Console.WriteLine($"{kind}: {string.Join(", ", shown.Select(r => $"{r.Width:0}×{r.Height:0}"))}");
            foreach (var place in shown)
            {
                Assert.IsGreaterThanOrEqualTo(PlaceOf(dock.Panel).Right, place.Left, "a page would cover the panel");
                Assert.IsLessThanOrEqualTo(window.ActualWidth, place.Right);
            }
            dock.Show(false);
            window.UpdateLayout();
            CollectionAssert.AreEqual(places, Places());
        }
        Assert.AreEqual(saved, manager.Store.All()[0], "layout, ratio, scrolling and current column");
        foreach (var view in deck.Views)
        {
            Assert.AreEqual(1, await app.Loads(view));
            Assert.AreEqual("\"草稿\"", await app.Js(view, "text.value"));
        }
    });

    /// <summary>The panel changes the size of every workspace of the window, also of those nobody sees. That must not wake their pages.</summary>
    [TestMethod]
    public Task WidePanel_StaysOpenWhileSwitchingAndWakesNoPausedPage() => With(ThreeColumns, async (app, manager, second) =>
    {
        var (window, deck) = (app.Window, app.Deck);
        var dock = new WideDock(window, new Border());
        window.Width = 1400;
        await manager.ShowAsync(second, window);
        await Ui.Until(() => deck.Views.All(v => v.IsPaused), "paused");
        for (var i = 0; i < 3; i++)
        {
            dock.Toggle();
            window.UpdateLayout();
            await Task.Delay(300);
            Assert.IsTrue(deck.Views.All(v => v.IsPaused));
        }
        Assert.IsTrue(dock.IsOpen);

        await manager.ShowNumberAsync(1, window);
        Assert.IsTrue(dock.IsOpen);
        window.UpdateLayout();
        Assert.IsGreaterThanOrEqualTo(dock.Panel.TranslatePoint(new Point(dock.Panel.ActualWidth, 0), window).X, deck.TranslatePoint(new Point(), window).X);
        await Ui.Until(() => !deck.Views[0].IsPaused, "running again");
        foreach (var view in deck.Views) Assert.AreEqual(1, await app.Loads(view));
    });

    // ---- Reading a page for the assistant ----

    /// <summary>
    /// While a new page does not answer, the browser goes on showing the page before. Its words must not be summarised as if they
    /// were the new page. This relies on the browser, which answers no script until the new page begins, so the first case takes
    /// over 20 seconds. A page of which a part has arrived is read as far as it has come.
    /// </summary>
    [TestMethod]
    [DataRow(BadServer.Kind.Silent, false)]
    [DataRow(BadServer.Kind.StopsHalfway, true)]
    public Task Reading_NeverTakesThePageBeforeForTheNewOne(BadServer.Kind kind, bool isRead) => With([(SiteA, "甲", TestApp.A)], async (app, _, _) =>
    {
        var limit = ColumnView.ArriveLimit;
        using var service = new FakeAiService { Answer = AssistantTests.Answer };
        using var slow = new BadServer(kind);
        try
        {
            ColumnView.ArriveLimit = TimeSpan.FromSeconds(2);
            AssistantTests.SetUp(app.Services, service, "openai");
            var (view, ask) = (app.Deck.Views[0], app.Window.Assistant.Panel.Ask);
            app.Window.Assistant.Show();
            app.Window.UpdateLayout();
            foreach (var row in ask.Rows) row.IsChecked = row.ColumnId == view.Column.Id;
            ask.QuestionBox.Text = "问题";

            view.Visit(slow.Address + "before"); // the same site, as when a platform opens its search page
            await Ui.Until(async () => await app.Js(view, "document.body.innerText") == "\"The page before.\"", "page before");
            view.Visit(slow.Address);
            await Ui.Until(() => slow.Requests > 0, "request to the slow server");
            await ask.SummarizeAsync();
            var answer = ask.Answers.Single();
            Assert.AreEqual((isRead, !isRead), (answer.HasText, answer.IsProblem), answer.State);
            if (isRead) Assert.Contains("\nslow\n", AssistantRuleTests.Asked(service.Requests.Single(r => !AssistantRuleTests.IsMap(r))).Text);
            else Assert.IsEmpty(service.Requests, "nothing is sent");

            view.Visit(TestApp.B); // the next page is read as usual
            await ask.SummarizeAsync();
            Assert.IsTrue(ask.Answers.Single().HasText);
        }
        finally
        {
            ColumnView.ArriveLimit = limit;
        }
    });

    /// <summary>With the assistant in a window of its own, the main window may be minimised meanwhile. Its pages must still load and be read.</summary>
    [TestMethod]
    public Task Reading_WorksWhileTheMainWindowIsMinimised() => AssistantTests.With(async place =>
    {
        var (app, ask) = (place.App, place.Ask);
        app.Window.Assistant.Show();
        app.Window.Assistant.Move(toOwnWindow: true);
        app.Window.Assistant.OwnWindow!.UpdateLayout();
        var x = app.Deck.Views[1];
        foreach (var row in ask.Rows) row.IsChecked = row.ColumnId == x.Column.Id;
        ask.QuestionBox.Text = "天气";
        app.Window.WindowState = WindowState.Minimized;
        Assert.IsTrue(app.Window.Assistant.OwnWindow.IsVisible);
        await Ui.Until(() => x.IsPaused, "paused");

        await ask.SearchAsync();
        await ask.SummarizeAsync();
        var sent = AssistantRuleTests.Asked(place.Requests.Single()).Text;
        Assert.Contains("Page x.com/search", sent);
        Assert.Contains("Posts of x.com", sent, "posts that are loaded only when they are drawn");
        await Ui.Until(() => x.IsPaused, "paused again", 20);
        Assert.AreEqual(WindowState.Minimized, app.Window.WindowState);
        app.Window.WindowState = WindowState.Normal;
        await Ui.Until(() => !x.IsPaused, "running again");
        Assert.AreEqual(Visibility.Visible, x.Visibility);
    });

    // ---- All platforms in one workspace ----

    /// <summary>One column for each of the 17 built-in platforms is the most to expect. Every column has an account of its own here.</summary>
    [TestMethod]
    public Task SeventeenColumns_EveryLayoutSwitchAndPauseStillWorks() => With(
        [.. Enumerable.Range(0, Platform.All.Count).Select(i => ($"{"abcdef"[i % 6]}.omnideck.test", $"账号 {i}", $"https://{"abcdef"[i % 6]}.omnideck.test/index.html"))],
        async (app, manager, second) =>
        {
            var deck = app.Deck;
            Assert.HasCount(17, deck.Views);
            var last = deck.Views[^1];
            await app.Js(last, "text.value='草稿'");
            foreach (var kind in new[] { LayoutKind.Main, LayoutKind.Grid, LayoutKind.Columns })
            {
                deck.SetCurrent(last);
                deck.SetLayout(kind);
                Assert.AreEqual(Visibility.Visible, last.Visibility, $"{kind}");
                app.Window.UpdateLayout();
                Shots.Save(app.Window, "seventeen-" + kind);
                deck.ScrollTo(0);
                Assert.AreEqual(Visibility.Visible, deck.Views[0].Visibility, $"{kind}");
                Assert.AreEqual(Visibility.Hidden, last.Visibility, $"{kind}");
            }

            await manager.ShowAsync(second, app.Window);
            await Ui.Until(() => deck.Views.All(v => v.IsPaused), "all paused", 30);
            var clock = Stopwatch.StartNew();
            await manager.ShowNumberAsync(1, app.Window);
            Assert.IsLessThan(1000, clock.ElapsedMilliseconds, "AC9 allows one second");
            await Ui.Until(() => !deck.Views[0].IsPaused, "running again");
            foreach (var view in deck.Views) Assert.AreEqual(1, await app.Loads(view));
            Assert.AreEqual("\"草稿\"", await app.Js(last, "text.value"));
        });

    // ---- Texts ----

    [TestMethod]
    public Task Texts_OfThisModuleExistInBothLanguages() => Ui.Run(() =>
    {
        static ResourceDictionary Load(string language) =>
            new() { Source = new Uri($"/OmniDeck;component/Workspaces/Strings.{language}.xaml", UriKind.Relative) };
        var (chinese, english) = (Load("zh-CN"), Load("en-US"));
        CollectionAssert.AreEquivalent(chinese.Keys, english.Keys);
        foreach (var key in chinese.Keys)
        {
            Assert.AreEqual(((string)chinese[key]).Contains("{0}"), ((string)english[key]).Contains("{0}"), $"{key}");
            Assert.DoesNotMatchRegex(@"\p{IsCJKUnifiedIdeographs}", (string)english[key]);
        }
        return Task.CompletedTask;
    });
}
