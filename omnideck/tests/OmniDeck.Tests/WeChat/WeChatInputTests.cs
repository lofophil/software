using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using OmniDeck.App.Settings;
using OmniDeck.App.WeChat;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Workspaces;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.WeChat;

/// <summary>
/// Docking with the real mouse. Before every click it is checked that a window of these tests lies at that place, so nothing else is
/// ever clicked. "Another program" is a second stand-in that lies over a part of OmniDeck and of the docked one.
/// </summary>
[TestClass]
[TestCategory("Input")]
public sealed class WeChatInputTests
{
    private const string Title = "停靠测试窗口 7391";

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static void NobodyIsWorking(TestContext context)
        => InputTests.NobodyIsWorking(context);

    private sealed record Desk(TestApp App, StandIn Docked, StandIn Other)
    {
        public IntPtr Own { get; } = new WindowInteropHelper(App.Window).Handle;
        public Point TitleBar => App.Window.PointToScreen(new Point(300, 20));
        public Point OtherTitle => new(Other.Frame.X + 300, Other.Frame.Y + 14);
        public Point LowInDocked => new(Docked.Frame.X + 120, Docked.Frame.Bottom - 40);
    }

    private static Task With(Func<Desk, Task> test) => WeChatDockTests.With(async (app, docked) =>
    {
        var work = WindowPlacer.Screens().First(s => s.Primary).Work;
        Workspaces.Native.Move(app.Window, new PixelRect(work.X + 40, work.Y + 140, 1400, 760));
        app.Window.Title = Title;
        // Its title bar stands out at the top, and the lowest part of the docked window stays free.
        using var other = await StandIn.StartAsync(work.X + 540, work.Y + 20, 1200, 700);
        StandIn.Offer(docked);
        await WeChatDockTests.Aligned(app, docked);
        var desk = new Desk(app, docked, other);
        await Click(desk.TitleBar, desk.Own);
        await SeenTogether(desk, "at first");
        await test(desk);
    }, activate: true);

    /// <summary>After a search one click leads to WeChat, so that the user can paste there. Nothing is typed.</summary>
    [TestMethod]
    public Task Prompt_BringsWeChatToTheFront() => With(async desk =>
    {
        var (window, panel) = (desk.App.Window, desk.App.Window.WeChat.Panel);
        window.WeChat.OfferSearch();
        window.UpdateLayout();
        await Click(panel.ToFrontButton.PointToScreen(new Point(panel.ToFrontButton.ActualWidth / 2, panel.ToFrontButton.ActualHeight / 2)), desk.Own);
        await Becomes(desk, () => OtherWindow.Foreground() == desk.Docked.Window, "WeChat has the keyboard");
        await SeenTogether(desk, "after the button");
    });

    // ---- The mouse ----

    private static async Task Expect(Point at, IntPtr window)
    {
        for (var i = 0; i < 20 && Native.WindowAt((int)at.X, (int)at.Y) != window; i++) await Task.Delay(30);
        if (Native.WindowAt((int)at.X, (int)at.Y) != window) Assert.Inconclusive($"Another window lies at {at}, that of {Native.ProgramOf(Native.WindowAt((int)at.X, (int)at.Y))}, so there is no click.");
    }

    private static async Task Click(Point at, IntPtr window)
    {
        await Expect(at, window);
        await Press(at);
    }

    private static async Task Press(Point at)
    {
        SetCursorPos((int)at.X, (int)at.Y);
        await Task.Delay(40);
        mouse_event(0x0002, 0, 0, 0, 0);
        await Task.Delay(30);
        mouse_event(0x0004, 0, 0, 0, 0);
    }

    private static async Task Drag(Point from, int dx, int dy, IntPtr window, Action? during = null)
    {
        await Expect(from, window);
        SetCursorPos((int)from.X, (int)from.Y);
        await Task.Delay(60);
        mouse_event(0x0002, 0, 0, 0, 0);
        try
        {
            for (var i = 1; i <= 12; i++)
            {
                await Task.Delay(20);
                SetCursorPos((int)from.X + dx * i / 12, (int)from.Y + dy * i / 12);
            }
            await Task.Delay(80);
            during?.Invoke();
        }
        finally
        {
            mouse_event(0x0004, 0, 0, 0, 0);
        }
    }

    // ---- What is seen ----

    /// <summary>The color of the stand-in itself, at places all over it.</summary>
    private static bool IsSeen(StandIn standIn) => Places(standIn).All(p => Native.ColorAt(p.X, p.Y) == 0x2E8B57);

    /// <summary>The color of one place is read in each round, because Windows takes long for it. What lies there is quick to find for all of them.</summary>
    private static bool IsStillSeen(StandIn standIn, int round)
    {
        var places = Places(standIn).ToList();
        var (x, y) = places[round % places.Count];
        return places.All(p => Native.WindowAt(p.X, p.Y) == standIn.Window) && Native.ColorAt(x, y) == 0x2E8B57;
    }

    private static IEnumerable<(int X, int Y)> Places(StandIn standIn)
    {
        var f = standIn.Frame;
        return new[] { (0.1, 0.3), (0.9, 0.3), (0.5, 0.6), (0.1, 0.95), (0.9, 0.95) }.Select(p => (f.X + (int)(f.Width * p.Item1), f.Y + (int)(f.Height * p.Item2)));
    }

    /// <summary>For messages: which programs lie at those places, and whether the stand-in is drawn there.</summary>
    private static string Seen(StandIn standIn) => $"front {Native.ProgramOf(OtherWindow.Foreground())}; "
        + string.Join(", ", Places(standIn).Select(p => $"{Native.ProgramOf(Native.WindowAt(p.X, p.Y))}{(Native.WindowAt(p.X, p.Y) == standIn.Window ? " itself" : "")} {Native.ColorAt(p.X, p.Y):X6}"));

    /// <summary>Waits until the docked window is seen whole and right in front of OmniDeck, and makes sure that it stays so.</summary>
    /// <returns>How long it took, in milliseconds.</returns>
    private static async Task<long> SeenTogether(Desk desk, string step)
    {
        var watch = Stopwatch.StartNew();
        while (!(IsSeen(desk.Docked) && Native.IsRightBehind(desk.Own, desk.Docked.Window)))
        {
            if (watch.ElapsedMilliseconds > 1000) Assert.Fail($"{step}: covered for more than a second ({Seen(desk.Docked)})");
            await Task.Delay(10);
        }
        var took = watch.ElapsedMilliseconds;
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(25);
            Assert.IsTrue(IsStillSeen(desk.Docked, i), $"{step}: covered again ({Seen(desk.Docked)})");
        }
        Assert.IsFalse(OtherWindow.IsTopmost(desk.Docked.Window), "never left in front of everything");
        return took;
    }

    /// <summary>Waits for something. The message of a failure tells all that has happened to the order of the windows meanwhile.</summary>
    private static async Task Becomes(Desk desk, Func<bool> done, string what)
    {
        var watch = Stopwatch.StartNew();
        var story = new List<string>();
        while (!done())
        {
            var now = $"{string.Join(' ', OtherWindow.All().Where(w => OtherWindow.CanBeSeen(w) && !OtherWindow.IsTopmost(w)).Take(6).Select(NameOf))} | "
                + $"front {NameOf(OtherWindow.Foreground())} {desk.App.Window.WindowState} {desk.App.Window.WeChat.Docked?.State}{(OtherWindow.IsTopmost(desk.Docked.Window) ? " topmost" : "")}";
            if (story.Count == 0 || !story[^1].EndsWith(now, StringComparison.Ordinal)) story.Add($"{watch.ElapsedMilliseconds} ms: {now}");
            if (watch.ElapsedMilliseconds > 2500) Assert.Fail($"{what}\n{string.Join('\n', story)}");
            await Task.Delay(5);
        }

        string NameOf(IntPtr window) => window == desk.Docked.Window ? "DOCKED" : window == desk.Own ? "OWN" : window == desk.Other.Window ? "OTHER"
            : OtherWindow.ProcessOf(window) == Environment.ProcessId ? "DIALOG" : "-";
    }

    private static async Task OtherInFront(Desk desk)
    {
        await Click(desk.OtherTitle, desk.Other.Window);
        await Ui.Until(() => OtherWindow.Foreground() == desk.Other.Window && IsSeen(desk.Other), "the other program", 2);
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(30);
            Assert.IsTrue(OtherWindow.Foreground() == desk.Other.Window && IsStillSeen(desk.Other, i), $"docking must not come in front of another program ({Seen(desk.Other)})");
        }
    }

    // ---- Problem A ----

    [TestMethod]
    public Task Switching_ByTitleBarAndByTheDockedWindow() => With(async desk =>
    {
        long longest = 0;
        for (var i = 1; i <= 24; i++)
        {
            await OtherInFront(desk);
            // Three times by OmniDeck, then once by the docked window, which brings OmniDeck along.
            if (i % 4 != 0) await Click(desk.TitleBar, desk.Own);
            else await Click(desk.LowInDocked, desk.Docked.Window);
            longest = Math.Max(longest, await SeenTogether(desk, $"switch {i}"));
        }
        TestContext.WriteLine($"24 switches, longest {longest} ms");
        Shots.Screen(desk.App.Window, "wechat-after-switching");
    });

    [TestMethod]
    public Task Switching_ByTheTaskbar() => With(async desk =>
    {
        var button = await FindTaskbarButton(desk);
        long longest = 0;
        for (var i = 1; i <= 20; i++)
        {
            await OtherInFront(desk);
            await PressTaskbarButton(button);
            longest = Math.Max(longest, await SeenTogether(desk, $"switch {i}"));
        }
        TestContext.WriteLine($"20 switches, longest {longest} ms");
        for (var i = 1; i <= 3; i++)
        {
            await Click(desk.App.Window.PointToScreen(new Point(desk.App.Window.ActualWidth - 115, 20)), desk.Own); // the button for minimising
            await Becomes(desk, () => desk.App.Window.WindowState == WindowState.Minimized && OtherWindow.IsMinimized(desk.Docked.Window), "both minimised");
            await Task.Delay(700);
            await PressTaskbarButton(button);
            await WeChatDockTests.Aligned(desk.App, desk.Docked);
            await SeenTogether(desk, $"restored {i}");
        }
        // A press on the button of the window in front minimises it, unless this taskbar does not do that. So this is compared with OmniDeck alone.
        var docked = await MinimizesByTaskbar();
        if (desk.App.Window.WindowState == WindowState.Minimized) await PressTaskbarButton(button);
        await Task.Delay(1500);
        await desk.App.Window.WeChat.UndockAsync();
        await desk.Docked.DoAsync("hide"); // its old place is over the title bar
        await Click(desk.TitleBar, desk.Own);
        await Task.Delay(1500);
        var alone = await MinimizesByTaskbar();
        TestContext.WriteLine($"minimised by the taskbar: docked {docked}, alone {alone}");
        Assert.AreEqual(alone, docked, "docking must not change what the taskbar does");

        async Task<bool> MinimizesByTaskbar()
        {
            await PressTaskbarButton(button);
            for (var i = 0; i < 40 && desk.App.Window.WindowState != WindowState.Minimized; i++) await Task.Delay(50);
            return desk.App.Window.WindowState == WindowState.Minimized;
        }
    });

    /// <summary>
    /// A taskbar that combines buttons gives them names of its own. So the test window leaves the taskbar and comes back, and only the
    /// one button that is new then is ever pressed.
    /// </summary>
    private static async Task<string> FindTaskbarButton(Desk desk)
    {
        desk.App.Window.ShowInTaskbar = false;
        await Task.Delay(1000);
        var before = (await TaskbarButtons()).ConvertAll(b => b.Name);
        desk.App.Window.ShowInTaskbar = true;
        await Task.Delay(1000);
        var added = (await TaskbarButtons()).FindAll(b => !before.Contains(b.Name));
        if (added.Count != 1) Assert.Inconclusive($"The taskbar has {added.Count} new buttons for the test window, so none is pressed.");
        await Click(desk.TitleBar, desk.Own);
        await SeenTogether(desk, "back in the taskbar");
        return added[0].Name;
    }

    private static async Task PressTaskbarButton(string name)
    {
        var found = (await TaskbarButtons()).FindAll(b => b.Name == name);
        if (found.Count != 1) Assert.Inconclusive($"The taskbar has {found.Count} buttons with the name of the test window, so none is pressed.");
        await Press(new Point(found[0].Place.X + found[0].Place.Width / 2, found[0].Place.Y + found[0].Place.Height / 2));
    }

    /// <summary>Those of the main taskbar. Not on the thread of the windows, which has to answer meanwhile.</summary>
    private static Task<List<(string Name, Rect Place)>> TaskbarButtons() => Task.Run(() =>
    {
        var bar = AutomationElement.RootElement.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_TrayWnd"));
        var buttons = bar?.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>() ?? [];
        return buttons.Select(b => (b.Current.Name, b.Current.BoundingRectangle)).Where(b => !b.BoundingRectangle.IsEmpty).ToList();
    });

    [TestMethod]
    public Task Moving_ByTheTitleBar() => With(async desk =>
    {
        foreach (var (dx, dy) in new[] { (160, -60), (-120, 40), (60, 30), (-90, -20) })
        {
            await Drag(desk.TitleBar, dx, dy, desk.Own);
            await WeChatDockTests.Aligned(desk.App, desk.Docked);
            await SeenTogether(desk, "moved");
        }
    });

    // ---- Problem C ----

    [TestMethod]
    public Task Grip_MakesItNarrowerAndWider() => With(async desk =>
    {
        var grip = desk.App.Window.WeChat.Grip;
        foreach (var by in Enumerable.Repeat(60, 5).Concat(Enumerable.Repeat(-60, 5)))
        {
            var width = desk.Docked.Frame.Width;
            // At the very edge beside the docked window, where its invisible border used to be in the way.
            var from = grip.PointToScreen(new Point(grip.ActualWidth - 1.5, grip.ActualHeight / 2));
            await Drag(from, -by, 0, desk.Own);
            await WeChatDockTests.Aligned(desk.App, desk.Docked);
            Assert.AreEqual(width + by, desk.Docked.Frame.Width, 3);
        }
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task OwnBorder_MakesItNarrowerAndWider(bool right) => With(async desk =>
    {
        foreach (var by in Enumerable.Repeat(60, 5).Concat(Enumerable.Repeat(-60, 5)))
        {
            var (frame, bounds) = (desk.Docked.Frame, OtherWindow.Bounds(desk.Docked.Window));
            var from = new Point(right ? (frame.Right + bounds.Right) / 2 : (frame.X + bounds.X) / 2, frame.Y + 300);
            var held = 0;
            await Drag(from, right ? by : -by, 0, desk.Docked.Window, () => held = desk.Docked.Frame.Width);
            // Over remote desktop Windows may only show an outline until the button goes up.
            Assert.IsTrue(SystemParametersInfoW(0x0026, 0, out var showsContents, 0));
            Assert.AreEqual(showsContents != 0 ? frame.Width + by : frame.Width, held, 4, "nothing pulls against the user");
            await WeChatDockTests.Aligned(desk.App, desk.Docked);
            Assert.AreEqual(frame.Width + by, desk.Docked.Frame.Width, 4);
            Assert.AreEqual(desk.Docked.Frame.Width, double.Parse(desk.App.Services.Db.GetSetting("wechat.width")!, System.Globalization.CultureInfo.InvariantCulture), 2);
        }
    });

    [TestMethod]
    public Task OwnTitleBar_MovingGoesBackToThePlace() => With(async desk =>
    {
        var frame = desk.Docked.Frame;
        for (var i = 0; i < 3; i++)
        {
            await Drag(new Point(frame.X + 200, frame.Y + 14), -150, 70, desk.Docked.Window);
            await WeChatDockTests.Aligned(desk.App, desk.Docked);
            Assert.AreEqual(frame, desk.Docked.Frame);
        }
    });

    // ---- Working with it ----

    [TestMethod]
    public Task DockedWindow_KeepsTheKeyboard() => With(async desk =>
    {
        await Click(new Point(desk.Docked.Frame.X + desk.Docked.Frame.Width / 2, desk.Docked.Frame.Y + 165), desk.Docked.Window); // its text box
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(100);
            Assert.AreEqual(desk.Docked.Window, OtherWindow.Foreground());
        }
        await SeenTogether(desk, "typing");
    });

    [TestMethod]
    public Task Dialogs_ComeInFront() => With(async desk =>
    {
        await Click(desk.TitleBar, desk.Own);
        var opening = desk.App.Window.Dispatcher.InvokeAsync(() => desk.App.Window.OpenSettings(showAi: false));
        await Ui.Until(() => Application.Current.Windows.OfType<SettingsWindow>().Any(w => w.IsLoaded), "settings");
        var dialog = Application.Current.Windows.OfType<SettingsWindow>().Single();
        var handle = new WindowInteropHelper(dialog).Handle;
        // Over the upper part of the docked window. The lower part stays free for a click.
        (dialog.Left, dialog.Top, dialog.Height) = (desk.Docked.Frame.X - 200, desk.Docked.Frame.Y - 60, 420);
        await Ui.Until(() => Native.IsRightBehind(desk.Docked.Window, handle), "settings in front", 2);
        Shots.Screen(desk.App.Window, "wechat-dialog");
        await Click(desk.LowInDocked with { X = desk.Docked.Frame.Right - 60 }, desk.Docked.Window);
        await Becomes(desk, () => Native.IsRightBehind(desk.Docked.Window, handle), "dialog in front after a click on the docked window");
        dialog.Close();
        await opening.Task;
        await Click(desk.TitleBar, desk.Own);
        await SeenTogether(desk, "after the dialog");
    });

    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint action, uint number, out int value, uint flags);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
}
