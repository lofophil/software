using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using OmniDeck.App.Shell;
using OmniDeck.App.WeChat;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Data;
using OmniDeck.Core.Workspaces;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.WeChat;

/// <summary>Docking with the stand-in, in the complete app. The tests with the real mouse are in <see cref="WeChatInputTests"/>.</summary>
[TestClass]
public sealed class WeChatDockTests
{
    private static readonly PixelRect Before = new(140, 120, 957, 648);

    /// <summary>The app with two columns and the stand-in docked.</summary>
    internal static Task With(Func<TestApp, StandIn, Task> test, bool open = true, bool activate = false, double width = 1400) => Ui.Run(async () =>
    {
        using var standIn = await StandIn.StartAsync(Before.X, Before.Y, Before.Width, Before.Height);
        StandIn.Offer(standIn);
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, ("a.omnideck.test", "甲", TestApp.A), ("b.omnideck.test", "甲", TestApp.B));
        var app = await TestApp.StartAsync(folder, activate: activate);
        try
        {
            app.Window.Width = width;
            if (open)
            {
                app.Window.WeChat.Open();
                await Aligned(app, standIn);
            }
            await test(app, standIn);
        }
        finally
        {
            await app.CloseAsync();
        }
    }, TimeSpan.FromSeconds(240));

    /// <summary>The free place in pixels of the screen, measured without the code under test.</summary>
    internal static PixelRect Place(TestApp app)
    {
        var place = (FrameworkElement)app.Window.WeChat.Panel.Area.Child;
        var (a, b) = (place.PointToScreen(new Point()), place.PointToScreen(new Point(place.ActualWidth, place.ActualHeight)));
        return new PixelRect((int)Math.Round(a.X), (int)Math.Round(a.Y), (int)Math.Round(b.X) - (int)Math.Round(a.X), (int)Math.Round(b.Y) - (int)Math.Round(a.Y));
    }

    internal static bool IsAligned(TestApp app, StandIn standIn)
    {
        if (app.Window.WindowState == WindowState.Minimized || OtherWindow.IsMinimized(standIn.Window) || !OtherWindow.IsShown(standIn.Window)) return false;
        var (place, frame) = (Place(app), standIn.Frame);
        return new[] { place.X - frame.X, place.Y - frame.Y, place.Right - frame.Right, place.Bottom - frame.Bottom }.All(d => Math.Abs(d) <= 1);
    }

    /// <summary>Waits until the stand-in fills its place exactly, and stays so.</summary>
    internal static async Task Aligned(TestApp app, StandIn standIn, double seconds = 8)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        for (var since = DateTime.UtcNow; DateTime.UtcNow - since < TimeSpan.FromMilliseconds(600);)
        {
            if (!IsAligned(app, standIn)) since = DateTime.UtcNow;
            if (DateTime.UtcNow > end) Assert.Fail($"place {Place(app)}, stand-in {standIn.Frame}, state {app.Window.WeChat.Docked?.State}");
            await Task.Delay(30);
        }
        // Nothing may overlap the columns either, and no strip may be left at the right side of the window.
        var window = OtherWindow.Bounds(new WindowInteropHelper(app.Window).Handle);
        Assert.AreEqual(window.Right - (int)Math.Round(app.Window.Root.Margin.Right), standIn.Frame.Right, 2, "right side");
        var columns = app.Window.DeckHost.PointToScreen(new Point(app.Window.DeckHost.ActualWidth, 0)).X;
        Assert.IsLessThanOrEqualTo(standIn.Frame.X, (int)columns + 8, "the columns end before the grip");
    }

    [TestMethod]
    public Task Closed_NothingIsTouched() => With(async (app, standIn) =>
    {
        var looked = 0;
        var offered = WeChatFinder.Processes;
        WeChatFinder.Processes = () => { looked++; return offered(); };
        await Task.Delay(1500);
        Assert.AreEqual((0, Before, false), (looked, standIn.Frame, app.Window.WeChat.IsOpen));
    }, open: false);

    [TestMethod]
    public Task Dock_FillsThePlaceAndStaysAWindowOfItsOwn() => With(async (app, standIn) =>
    {
        var dock = app.Window.WeChat;
        Assert.IsTrue(dock.IsDocked);
        Assert.AreEqual(standIn.Window, OtherWindow.RootOwner(standIn.Window), "no owner");
        Assert.IsTrue(OtherWindow.IsMainKind(standIn.Window), "its style is as before");
        Assert.IsFalse(OtherWindow.IsTopmost(standIn.Window));
        // The grip is beside the invisible border, so that the mouse reaches all of it.
        var border = OtherWindow.Bounds(standIn.Window).X;
        Assert.IsLessThanOrEqualTo(border, (int)dock.Grip.PointToScreen(new Point(dock.Grip.ActualWidth, 0)).X, "grip under the border of the stand-in");
        Shots.Screen(app.Window, "wechat-docked");
        await dock.UndockAsync();
        Assert.AreEqual((Before, false), (standIn.Frame, dock.IsOpen));
        Assert.AreEqual("", app.Services.Db.GetSetting("wechat.place"));
    });

    [TestMethod]
    public Task Window_MovesSizesMinimizesAndMaximizes_WeChatFollows() => With(async (app, standIn) =>
    {
        var window = app.Window;
        for (var i = 0; i < 20; i++)
        {
            (window.Left, window.Top) = (window.Left + (i % 2 == 0 ? 37 : -23), window.Top + 3);
            await Task.Delay(20);
        }
        await Aligned(app, standIn);
        (window.Width, window.Height) = (1250, 700);
        await Aligned(app, standIn);
        for (var i = 0; i < 3; i++)
        {
            window.WindowState = WindowState.Minimized;
            await Ui.Until(() => OtherWindow.IsMinimized(standIn.Window), "minimised together", 5);
            window.WindowState = WindowState.Normal;
            await Aligned(app, standIn);
        }
        window.WindowState = WindowState.Maximized;
        await Aligned(app, standIn);
        window.WindowState = WindowState.Minimized;
        await Ui.Until(() => OtherWindow.IsMinimized(standIn.Window), "minimised together", 5);
        window.WindowState = WindowState.Maximized;
        await Aligned(app, standIn);
        window.WindowState = WindowState.Normal;
        await Aligned(app, standIn);
    });

    [TestMethod]
    public Task Window_GoesToAnotherScreen() => With(async (app, standIn) =>
    {
        var screens = WindowPlacer.Screens();
        if (screens.Count < 2) Assert.Inconclusive("This computer has only one screen.");
        foreach (var screen in screens.Append(screens[0]))
        {
            Workspaces.Native.Move(app.Window, new PixelRect(screen.Work.X + 80, screen.Work.Y + 60, 1300, 800));
            await Aligned(app, standIn);
            Assert.AreEqual(standIn.Frame.Area, standIn.Frame.Intersect(screen.Work).Area, "on that screen");
        }
    });

    [TestMethod]
    public Task WeChat_MakesItselfWiderAndNarrower_ThePlaceFollows() => With(async (app, standIn) =>
    {
        var dock = app.Window.WeChat;
        var columns = app.Window.DeckHost.ActualWidth;
        for (var i = 0; i < 5; i++)
        {
            await standIn.DoAsync("minimum 1100 445"); // like the search
            await standIn.DoAsync("width 1100");
            await Aligned(app, standIn);
            Assert.AreEqual(1100, standIn.Frame.Width, 2);
            Assert.IsLessThan(columns, app.Window.DeckHost.ActualWidth, "the columns give the room");
            if (i == 0) Shots.Screen(app.Window, "wechat-wide");
            await standIn.DoAsync("minimum 486 445");
            await standIn.DoAsync("width 640");
            await Aligned(app, standIn);
            Assert.AreEqual(640, standIn.Frame.Width, 2);
        }
        Assert.IsNull(app.Services.Db.GetSetting("wechat.width"), "only the user's choice is remembered");
    });

    [TestMethod]
    public Task WeChat_NeedsMoreThanTheWindowHas_TheWindowGrows() => With(async (app, standIn) =>
    {
        (app.Window.Left, app.Window.Top) = (100, 60);
        await standIn.DoAsync("minimum 1100 445");
        await standIn.DoAsync("width 1100");
        await Aligned(app, standIn);
        Assert.IsGreaterThan(1300, app.Window.ActualWidth);
        await standIn.DoAsync("minimum 486 760");
        await standIn.DoAsync("width 600");
        await Aligned(app, standIn);
    }, width: 1000);

    [TestMethod]
    public Task WeChat_NeedsMoreThanTheScreenHas_IsLetGoWithAnExplanation() => With(async (app, standIn) =>
    {
        var most = (int)WindowPlacer.Screens().Max(s => s.Work.Width);
        await standIn.DoAsync($"minimum {most + 50} 445");
        await standIn.DoAsync($"width {most + 50}");
        await Ui.Until(() => app.Window.WeChat.Panel.Message == "窗口放不下微信", "let go", 8);
        Assert.IsTrue(app.Window.WeChat is { Docked: null, IsOpen: true });
        Assert.IsLessThanOrEqualTo(most, app.Window.ActualWidth, "the window must not stand out of the screen");
        await standIn.DoAsync("minimum 486 445");
        await standIn.DoAsync("width 700");
        Ui.Click(app.Window.WeChat.Panel.DockButton);
        await Aligned(app, standIn);
    });

    [TestMethod]
    public Task Grip_ChangesTheWidthAndStopsAtTheLimits() => With(async (app, standIn) =>
    {
        var dock = app.Window.WeChat;
        foreach (var width in new[] { 700, 520, 800, 600, 640 })
        {
            dock.BeginDrag();
            for (var step = 1; step <= 5; step++)
            {
                dock.DragTo(dock.Panel.Width + (width - dock.Panel.Width) * step / 5);
                await Task.Delay(20);
            }
            dock.EndDrag();
            await Aligned(app, standIn);
            Assert.AreEqual(width, standIn.Frame.Width, 2);
            Assert.AreEqual(width.ToString(), app.Services.Db.GetSetting("wechat.width"));
        }

        dock.BeginDrag();
        dock.DragTo(350);
        await Task.Delay(500);
        dock.EndDrag();
        await Aligned(app, standIn);
        Assert.AreEqual(486, standIn.Frame.Width, 2, "WeChat does not get narrower");
        StringAssert.StartsWith(dock.Panel.Hint, "已到最小宽度");
        Assert.AreEqual(standIn.Frame.Width.ToString(), app.Services.Db.GetSetting("wechat.width"));

        dock.BeginDrag();
        dock.DragTo(5000);
        dock.EndDrag();
        await Aligned(app, standIn);
        StringAssert.StartsWith(dock.Panel.Hint, "已到最大宽度");
        Assert.AreEqual(336, app.Window.DeckHost.ActualWidth, 2, "room for one column is left");
    });

    /// <summary>One more button in the title bar must not push others out of the smallest window.</summary>
    [TestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public Task TitleBar_FitsIntoTheSmallestWindow(string language) => With(async (app, standIn) =>
    {
        OmniDeck.App.Settings.Preferences.Of(app.Services).SetLanguage(language);
        try
        {
            app.Window.UpdateLayout();
            await Task.Delay(300);
            Shots.Save(app.Window, "title-bar-small-" + language);
            Button[] buttons = [.. Ui.Find<Button>(app.Window.TitleTools), app.Window.AddButton];
            var last = 0.0;
            foreach (var button in buttons)
            {
                var left = button.TranslatePoint(new Point(), app.Window.Root).X;
                Assert.IsGreaterThanOrEqualTo(last, left, $"{language}: one button lies over another");
                last = left + button.ActualWidth;
                Assert.IsGreaterThanOrEqualTo(button.DesiredSize.Width - button.Margin.Left - button.Margin.Right, button.ActualWidth + 0.5, $"{language}: cut off");
            }
            Assert.IsLessThanOrEqualTo(app.Window.Root.ActualWidth - 3 * 46, last, language);
        }
        finally
        {
            OmniDeck.App.Settings.Preferences.Of(app.Services).SetLanguage("zh-CN");
        }
    }, open: false, width: 640);

    /// <summary>A small window must not cover WeChat, and WeChat must not stand out of it.</summary>
    [TestMethod]
    public Task Window_CannotBeSmallerThanWeChatNeeds() => With(async (app, standIn) =>
    {
        (app.Window.Width, app.Window.Height) = (640, 420);
        await Aligned(app, standIn);
        (app.Window.Width, app.Window.Height) = (640, 420);
        await Aligned(app, standIn);
        Assert.IsGreaterThanOrEqualTo(486 - 2, standIn.Frame.Width);
        Assert.IsGreaterThanOrEqualTo(445 - 2, standIn.Frame.Height);
        app.Window.WeChat.Collapse();
        Assert.AreEqual((640, 420), (app.Window.MinWidth, app.Window.MinHeight), "only while WeChat is there");
    });

    [TestMethod]
    public Task WeChat_IsPulledByItsOwnEdge_TheNewWidthCounts() => With(async (app, standIn) =>
    {
        foreach (var (edge, width) in new[] { (0, 700), (1, 560), (0, 520), (1, 760), (0, 620) })
        {
            await standIn.DoAsync($"pull {edge} {width}");
            await Aligned(app, standIn);
            Assert.AreEqual(width, standIn.Frame.Width, 2);
            Assert.AreEqual(width, double.Parse(app.Services.Db.GetSetting("wechat.width")!), 2);
        }
        await standIn.DoAsync("move -300 120");
        await Aligned(app, standIn);
        Assert.AreEqual(620, standIn.Frame.Width, 2, "moving is not a new width");
        await standIn.DoAsync("maximize");
        await Aligned(app, standIn);
        Assert.IsFalse(OtherWindow.IsMaximized(standIn.Window));
    });

    /// <summary>After a pull at the left edge the window stands in its place at once, so nothing is asked of it. It must still be free to change.</summary>
    [TestMethod]
    public Task WeChat_ChangesItsWidthAfterAPull_ThePlaceFollows() => With(async (app, standIn) =>
    {
        foreach (var (pulled, itself) in new[] { (700, 620), (540, 800), (660, 500) })
        {
            await standIn.DoAsync($"pull 0 {pulled}");
            await Aligned(app, standIn);
            await standIn.DoAsync($"width {itself}");
            await Aligned(app, standIn);
            Assert.AreEqual(itself, standIn.Frame.Width, 2);
            Assert.AreEqual(pulled, double.Parse(app.Services.Db.GetSetting("wechat.width")!), 2, "only the user's choice is remembered");
        }
    });

    /// <summary>OmniDeck learns of the pull only when all is over. It once took the new width for the old one then and pulled the window back.</summary>
    [TestMethod]
    public Task WeChat_IsPulledWhileOmniDeckIsBusy_TheNewWidthCounts() => With(async (app, standIn) =>
    {
        foreach (var (edge, width) in new[] { (0, 700), (1, 560), (0, 520), (1, 760) })
        {
            await WhileBusy($"pull {edge} {width}");
            await Aligned(app, standIn);
            Assert.AreEqual(width, standIn.Frame.Width, 2);
            Assert.AreEqual(width, double.Parse(app.Services.Db.GetSetting("wechat.width")!), 2);
        }
        await WhileBusy("move -300 120");
        await Aligned(app, standIn);
        Assert.AreEqual(760, standIn.Frame.Width, 2, "moving is not a new width");

        async Task WhileBusy(string command)
        {
            var done = Task.Run(() => standIn.DoAsync(command));
            Thread.Sleep(500); // holds up the thread of the window. Waiting for the task would let the events through.
            Assert.IsTrue(done.IsCompleted, "it was over before OmniDeck went on");
            await done;
        }
    });

    [TestMethod]
    public Task WeChat_GoesToTheTrayAndComesBack() => With(async (app, standIn) =>
    {
        var dock = app.Window.WeChat;
        await standIn.DoAsync("hide");
        await Ui.Until(() => dock.Panel.Message == "微信已收到托盘", "explanation", 5);
        Assert.IsTrue(dock.Panel.DockButton.IsVisible);
        Shots.Screen(app.Window, "wechat-hidden");
        await standIn.DoAsync("show");
        await Aligned(app, standIn);
        Assert.AreEqual("微信停靠在这里", dock.Panel.Message);

        await standIn.DoAsync("minimize");
        await Ui.Until(() => dock.Panel.Message == "微信已最小化", "explanation", 5);
        Ui.Click(dock.Panel.DockButton);
        await Aligned(app, standIn);

        await standIn.DoAsync("hide");
        await Ui.Until(() => dock.Docked is { State: DockedState.Hidden }, "hidden", 5);
        await dock.UndockAsync();
        Assert.IsFalse(OtherWindow.IsShown(standIn.Window), "it is not opened against the user's will");
        await standIn.DoAsync("show");
        Assert.AreEqual(Before, standIn.Frame);
    });

    [TestMethod]
    public Task WeChat_IsClosedAndStartedAgain() => With(async (app, standIn) =>
    {
        var dock = app.Window.WeChat;
        await standIn.DoAsync("close");
        await Ui.Until(() => dock.Panel.Message == "微信已关闭", "explanation", 5);
        Assert.AreEqual("", app.Services.Db.GetSetting("wechat.place"));
        using var next = await StandIn.StartAsync(300, 200, 800, 600);
        StandIn.Offer(next);
        await Aligned(app, next);
        await dock.UndockAsync();
        Assert.AreEqual(new PixelRect(300, 200, 800, 600), next.Frame);
    });

    /// <summary>A chat in a window of its own looks like the main window from outside. It must never take its place.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task OtherWindow_OfTheSameWeChatIsNeverDockedByItself(bool isOpenBefore) => With(async (app, standIn) =>
    {
        var dock = app.Window.WeChat;
        if (isOpenBefore) await standIn.DoAsync("second 220 180");
        await standIn.DoAsync("hide");
        await Ui.Until(() => dock.Panel.Message == "微信已收到托盘", "explanation", 5);
        if (!isOpenBefore) await standIn.DoAsync("second 220 180");
        Assert.HasCount(1, WeChatFinder.Find(), "the other window can be found");
        await Task.Delay(2500);
        Ui.Click(dock.Panel.DockButton);
        await Task.Delay(1500);
        Assert.AreEqual((false, DockedState.Hidden, "微信已收到托盘"), (dock.IsDocked, dock.Docked!.State, dock.Panel.Message));
        Assert.AreEqual((220, 180), Corner(WeChatFinder.Find().Single()), "it was not moved");
        await standIn.DoAsync("show");
        await Aligned(app, standIn);
        Assert.AreEqual((220, 180), Corner(WeChatFinder.Find().Single(w => w.Handle != standIn.Window)));
    });

    private static (int, int) Corner(WeChatWindow window) => (OtherWindow.Frame(window.Handle).X, OtherWindow.Frame(window.Handle).Y);

    /// <summary>The main window is gone for good, but WeChat still runs. Only the user can say which window is the new one.</summary>
    [TestMethod]
    public Task MainWindow_IsClosedWhileWeChatRuns_TheUserDecides() => With(async (app, standIn) =>
    {
        var dock = app.Window.WeChat;
        await standIn.DoAsync("second 220 180");
        await standIn.DoAsync("main");
        await Ui.Until(() => dock.Panel.Message == "微信主窗口已关闭", "explanation", 5);
        await Task.Delay(2500);
        Assert.IsFalse(dock.IsDocked);
        Assert.AreEqual("微信主窗口已关闭", dock.Panel.Message);
        var other = WeChatFinder.Find().Single();
        Assert.AreEqual((220, 180), Corner(other));
        Shots.Save(app.Window, "wechat-main-closed");

        Ui.Click(dock.Panel.DockButton);
        Assert.AreEqual("找到一个微信窗口", dock.Panel.Message);
        app.Window.UpdateLayout();
        Shots.Save(app.Window, "wechat-one");
        Assert.AreEqual((220, 180), Corner(other), "nothing is moved before the choice");
        Ui.Click(Ui.Find<Button>(dock.Panel.Choices).Single(b => b.Content as string == "停靠这个"));
        await Ui.Until(() => dock.IsDocked && Corner(other) != (220, 180), "docked", 5);
    });

    /// <summary>A second WeChat is no reason to leave the first one. Once the first one has ended, the new one takes its place.</summary>
    [TestMethod]
    public Task NewProcess_IsDockedOnlyWhenTheOldOneHasEnded() => With(async (app, standIn) =>
    {
        var dock = app.Window.WeChat;
        await standIn.DoAsync("hide");
        await Ui.Until(() => dock.Panel.Message == "微信已收到托盘", "explanation", 5);
        var place = new PixelRect(300, 200, 800, 600);
        using var next = await StandIn.StartAsync(place.X, place.Y, place.Width, place.Height);
        StandIn.Offer(standIn, next);
        await Task.Delay(2500);
        Assert.AreEqual((place, false), (next.Frame, dock.IsDocked), "the old one still runs");
        await standIn.DoAsync("close");
        await Aligned(app, next);
    });

    // ---- After a search ----

    [TestMethod]
    public Task Prompt_StaysUntilTheWordsArePasted() => With(async (app, standIn) =>
    {
        var (dock, panel) = (app.Window.WeChat, app.Window.WeChat.Panel);
        var usual = panel.Hint;
        Assert.IsFalse(panel.ToFrontButton.IsVisible);
        dock.OfferSearch();
        app.Window.UpdateLayout();
        const string Prompt = "已复制关键词。在微信搜索框按 Ctrl+V 和回车。";
        Assert.AreEqual((Prompt, true), (panel.Hint, panel.ToFrontButton.IsVisible));
        panel.ShowHint(() => "另一条消息");
        Assert.IsFalse(panel.ToFrontButton.IsVisible);
        panel.ShowHint(null);
        Assert.AreEqual((Prompt, true), (panel.Hint, panel.ToFrontButton.IsVisible), "only for its time");
        await Task.Delay(300); // until it is drawn
        Shots.Screen(app.Window, "wechat-prompt");
        Ui.Click(panel.ToFrontButton);
        await Aligned(app, standIn);
        Assert.IsFalse(OtherWindow.IsTopmost(standIn.Window));
        Assert.AreEqual(Prompt, panel.Hint, "still there while the user pastes");
        await standIn.DoAsync("minimize");
        await Ui.Until(() => OtherWindow.IsMinimized(standIn.Window), "minimised", 5);
        Ui.Click(panel.ToFrontButton);
        await Aligned(app, standIn);
        panel.EndSearch();
        Assert.AreEqual((usual, false), (panel.Hint, panel.ToFrontButton.IsVisible));
    });

    [TestMethod]
    public Task WeChat_DoesNotRespond_OmniDeckGoesOn() => With(async (app, standIn) =>
    {
        var (dock, window) = (app.Window.WeChat, app.Window);
        await standIn.DoAsync("hang 11000");
        await Task.Delay(300);
        var longest = TimeSpan.Zero;
        var states = new HashSet<DockedState>();
        for (var end = DateTime.UtcNow.AddSeconds(9); DateTime.UtcNow < end;)
        {
            var watch = Stopwatch.StartNew();
            window.Left += 5;
            window.Width = window.Width > 1350 ? 1300 : 1400;
            dock.DragTo(dock.Panel.Width > 600 ? 560 : 640);
            window.UpdateLayout();
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            if (watch.Elapsed > longest) longest = watch.Elapsed;
            states.Add(dock.Docked!.State);
            await Task.Delay(100);
        }
        Assert.IsLessThan(1.5, longest.TotalSeconds, "OmniDeck was held up");
        Assert.Contains(DockedState.Hung, states);
        Assert.IsTrue(await app.Js(app.Deck.Views[0], "1+1") == "2");
        await Aligned(app, standIn, 15);
        Assert.AreEqual(DockedState.Shown, dock.Docked!.State);
    });

    [TestMethod]
    public Task Collapse_MinimizesWeChat_AndEitherOneBringsBothBack() => With(async (app, standIn) =>
    {
        var dock = app.Window.WeChat;
        Ui.Click(dock.TitleBarButton);
        await Ui.Until(() => OtherWindow.IsMinimized(standIn.Window), "minimised", 5);
        Assert.IsFalse(dock.IsOpen);
        Ui.Click(dock.TitleBarButton);
        await Aligned(app, standIn);

        dock.Collapse();
        await Task.Delay(1500);
        await standIn.DoAsync("restore"); // like a click on WeChat in the taskbar
        await Ui.Until(() => dock.IsOpen, "opened with WeChat", 5);
        await Aligned(app, standIn);

        app.Window.WindowState = WindowState.Minimized;
        await Task.Delay(1500);
        await standIn.DoAsync("restore");
        await Ui.Until(() => app.Window.WindowState == WindowState.Normal, "OmniDeck comes along", 5);
        await Aligned(app, standIn);
    });

    [TestMethod]
    public Task Several_TheUserChooses() => With(async (app, standIn) =>
    {
        using var other = await StandIn.StartAsync(400, 300, 800, 600);
        StandIn.Offer(standIn, other);
        var dock = app.Window.WeChat;
        dock.Open();
        await Ui.Until(() => dock.Panel.Choices.Items.Count == 2, "choice", 5);
        Assert.AreEqual("找到 2 个微信窗口", dock.Panel.Message);
        app.Window.UpdateLayout();
        Shots.Save(app.Window, "wechat-several");
        Assert.AreEqual((Before, new PixelRect(400, 300, 800, 600)), (standIn.Frame, other.Frame), "nothing is moved before the choice");
        Ui.Click(Ui.Find<Button>(dock.Panel.Choices).Where(b => b.Content as string == "停靠这个").Last());
        await Aligned(app, other);
        Assert.AreEqual(Before, standIn.Frame);
        await dock.UndockAsync();
        Assert.AreEqual(new PixelRect(400, 300, 800, 600), other.Frame);
    }, open: false);

    [TestMethod]
    public Task NotRunning_ExplainsAndDocksAsSoonAsItAppears() => With(async (app, standIn) =>
    {
        StandIn.Offer();
        var dock = app.Window.WeChat;
        dock.Open();
        Assert.AreEqual("没有找到微信窗口", dock.Panel.Message);
        Shots.Save(app.Window, "wechat-waiting");
        StandIn.Offer(standIn);
        await Aligned(app, standIn);
    }, open: false);

    /// <summary>The next start opens the place again, with the width of the last time. Closing gives WeChat back.</summary>
    [TestMethod]
    public Task Restart_KeepsTheWidth() => Ui.Run(async () =>
    {
        using var standIn = await StandIn.StartAsync(Before.X, Before.Y, Before.Width, Before.Height);
        StandIn.Offer(standIn);
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, ("a.omnideck.test", "甲", TestApp.A));
        var app = await TestApp.StartAsync(folder);
        app.Window.WeChat.Open();
        await Aligned(app, standIn);
        await standIn.DoAsync("pull 0 666");
        await Aligned(app, standIn);
        await app.CloseAsync();
        Assert.AreEqual(Before, standIn.Frame);

        app = await TestApp.StartAsync(folder);
        await Aligned(app, standIn);
        Assert.AreEqual(666, standIn.Frame.Width, 2);
        app.Window.WeChat.Collapse();
        await app.CloseAsync();
        Assert.AreEqual((Before, false), (standIn.Frame, OtherWindow.IsMinimized(standIn.Window)), "also when it was put away");

        app = await TestApp.StartAsync(folder);
        await Task.Delay(1500);
        Assert.AreEqual((Before, false), (standIn.Frame, app.Window.WeChat.IsOpen));
        await app.CloseAsync();
    });

    /// <summary>OmniDeck is ended by force while WeChat is docked, with the window on screen or minimised.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task Killed_TheNextStartPutsWeChatBack(bool minimized) => Ui.Run(async () =>
    {
        using var standIn = await StandIn.StartAsync(Before.X, Before.Y, Before.Width, Before.Height);
        StandIn.Offer(standIn);
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, ("a.omnideck.test", "甲", TestApp.A));
        await DockHost.RunAndKillAsync(folder, standIn, minimized);
        Assert.AreNotEqual(Before, standIn.Frame);

        var app = await TestApp.StartAsync(folder);
        try
        {
            await Ui.Until(() => standIn.Frame == Before, "its old place", 5);
            Assert.IsFalse(OtherWindow.IsTopmost(standIn.Window) || OtherWindow.IsMinimized(standIn.Window));
            await Ui.Until(() => app.Window.WeChat.IsOpen, "explanation", 5);
            Assert.AreEqual("微信已恢复原来的位置", app.Window.WeChat.Panel.Message);
            Shots.Save(app.Window, "wechat-recovered");
            await Task.Delay(1500);
            Assert.AreEqual(Before, standIn.Frame, "only the user docks it again");
            Ui.Click(app.Window.WeChat.Panel.DockButton);
            await Aligned(app, standIn);
        }
        finally
        {
            await app.CloseAsync();
        }
        Assert.AreEqual(Before, standIn.Frame);
    });

    [TestMethod]
    public Task TwoWindows_OnlyOneHasWeChat() => With(async (app, standIn) =>
    {
        var manager = WorkspaceManager.Of(app.Services);
        app.Window.ShowActivated = false;
        var other = await manager.OpenInNewWindowAsync(manager.Store.Create("第二个"), app.Window);
        other.Close();
        await Task.Delay(300);
        await Aligned(app, standIn); // a window that never had it does not take it along
        var second = await manager.OpenInNewWindowAsync(manager.Store.Create("第三个"), app.Window);
        second.WeChat.Open();
        await Ui.Until(() => second.WeChat.IsDocked && !app.Window.WeChat.IsOpen, "handed over", 5);
        await Task.Delay(500);
        second.Close();
        await Ui.Until(() => standIn.Frame == Before, "its old place", 5);
    });

    /// <summary>A web page is a system window and would lie over the grip and the buttons.</summary>
    [TestMethod]
    public Task Pages_EndBeforeThePlaceOfWeChat() => With(async (app, standIn) =>
    {
        app.Deck.SetWidth(app.Deck.Views[0], 500);
        app.Deck.SetWidth(app.Deck.Views[1], 500);
        await Aligned(app, standIn);
        var page = app.Deck.Views[1].Web!;
        var end = app.Window.DeckHost.PointToScreen(new Point(app.Window.DeckHost.ActualWidth, 0)).X;
        Assert.IsGreaterThan(end, page.PointToScreen(new Point(page.ActualWidth, 0)).X, "the last column goes farther");
        Assert.AreEqual(end - page.PointToScreen(new Point()).X, Native.VisibleWidth(page.Handle), 1);
        Shots.Screen(app.Window, "wechat-cut");
        app.Window.WeChat.Collapse();
        app.Window.UpdateLayout();
        await Ui.Until(() => Native.VisibleWidth(page.Handle) == -1, "whole page", 3);
    });

    /// <summary>Another program is in front. Docking puts itself right behind it and never comes forward.</summary>
    [TestMethod]
    public Task Order_StaysTogetherBehindOtherPrograms() => With(async (app, standIn) =>
    {
        var own = new WindowInteropHelper(app.Window).Handle;
        if (OtherWindow.Foreground() == own || OtherWindow.Foreground() == standIn.Window) Assert.Inconclusive("The test window has come to the front.");
        for (var i = 0; i < 5; i++)
        {
            OtherWindow.PutOwnBehind(own, IntPtr.Zero);
            Native.SendToBack(standIn.Window);
            await Ui.Until(() => Native.IsRightBehind(own, standIn.Window), "WeChat in front of OmniDeck", 1.0);
        }
        Assert.IsFalse(OtherWindow.IsTopmost(standIn.Window));
    });

    [TestMethod]
    public void Reasons_AllHaveTexts() => Ui.Run(() =>
    {
        foreach (var reason in typeof(WeChatDock).GetNestedType("Reason", System.Reflection.BindingFlags.NonPublic)!.GetEnumNames())
            Assert.IsTrue(Texts.Get($"WeChat.{reason}").Length > 0 && Texts.Get($"WeChat.{reason}.Text").Length > 0);
        return Task.CompletedTask;
    }).GetAwaiter().GetResult();
}

/// <summary>Runs the app in a process of its own with the stand-in docked, and ends it by force.</summary>
internal static class DockHost
{
    public const string Command = "dock";
    private const string ReadyFile = "docked.txt";

    public static async Task RunAsync(TestApp app, string folder, string[] args)
    {
        using var process = Process.GetProcessById(int.Parse(args[0]));
        var found = (process.Id, process.StartTime);
        WeChatFinder.Processes = () => [found];
        app.Window.WeChat.Open();
        await Ui.Until(() => app.Window.WeChat.IsDocked, "docked");
        await Task.Delay(700);
        if (args[1] == "minimized")
        {
            app.Window.WindowState = WindowState.Minimized;
            await Task.Delay(700);
        }
        File.WriteAllText(Path.Combine(folder, ReadyFile), "");
        await Task.Delay(Timeout.Infinite);
    }

    public static async Task RunAndKillAsync(string folder, StandIn standIn, bool minimized)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "OmniDeck.Tests.exe"),
            ["--host", folder, Command, standIn.ProcessId.ToString(), minimized ? "minimized" : "shown"]) { UseShellExecute = false })!;
        try
        {
            await Ui.Until(() => process.HasExited || File.Exists(Path.Combine(folder, ReadyFile)), "docking in the other process", 60);
            Assert.IsFalse(process.HasExited, "the other process stopped by itself");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true); // only the process started above and its browser
            await process.WaitForExitAsync();
        }
    }
}
