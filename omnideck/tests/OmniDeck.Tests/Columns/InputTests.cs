using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using OmniDeck.App.Columns;

namespace OmniDeck.Tests.Columns;

/// <summary>
/// Drives the window with the real mouse and keyboard. Run these on their own: they need the
/// foreground, and report "inconclusive" when another program holds it.
/// </summary>
[TestClass]
[TestCategory("Input")]
public sealed class InputTests
{
    /// <summary>With OMNIDECK_IDLE_SECONDS set, nothing here takes the mouse away from somebody who has used it within that time.</summary>
    [ClassInitialize]
    public static void NobodyIsWorking(TestContext _)
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("OMNIDECK_IDLE_SECONDS"), out var wanted)) return;
        var last = new LastInput { Size = Marshal.SizeOf<LastInput>() };
        Assert.IsTrue(GetLastInputInfo(ref last));
        var idle = unchecked((uint)Environment.TickCount - last.Time) / 1000;
        if (idle < wanted) Assert.Inconclusive($"Somebody used the computer {idle} s ago.");
    }

    private static Task With(Func<TestApp, Task> test) => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, ("a.omnideck.test", "甲", TestApp.A), ("a.omnideck.test", "乙", TestApp.A), ("b.omnideck.test", "甲", TestApp.B));
        var app = await TestApp.StartAsync(folder, activate: true);
        app.Window.Topmost = true;
        try
        {
            await Click(app, app.Window.PointToScreen(new Point(300, 20))); // empty part of the title bar
            await test(app);
        }
        finally
        {
            await app.CloseAsync();
        }
    });

    private static void NeedForeground(TestApp app)
    {
        var front = GetForegroundWindow();
        if (front == new WindowInteropHelper(app.Window).Handle) return;
        GetWindowThreadProcessId(front, out var owner);
        var placed = GetCursorPos(out var cursor);
        Assert.Inconclusive($"The window is not in the foreground (front={front}, process={owner}, "
                            + $"cursor readable={placed} at {cursor.X},{cursor.Y}); a locked or disconnected desktop accepts no input.");
    }

    private static async Task Click(TestApp app, Point at)
    {
        SetCursorPos((int)at.X, (int)at.Y);
        await Task.Delay(60);
        mouse_event(0x0002, 0, 0, 0, 0);
        mouse_event(0x0004, 0, 0, 0, 0);
        await Task.Delay(200);
        NeedForeground(app);
    }

    private static async Task Drag(TestApp app, Point from, Point to)
    {
        NeedForeground(app);
        SetCursorPos((int)from.X, (int)from.Y);
        await Task.Delay(60);
        mouse_event(0x0002, 0, 0, 0, 0);
        for (var i = 1; i <= 10; i++)
        {
            await Task.Delay(20);
            SetCursorPos((int)(from.X + (to.X - from.X) * i / 10), (int)(from.Y + (to.Y - from.Y) * i / 10));
        }
        await Task.Delay(60);
        Shots.Screen(app.Window, Math.Abs(to.X - from.X) > 300 ? "drag-title" : "drag-gap");
        mouse_event(0x0004, 0, 0, 0, 0);
        await Task.Delay(150);
    }

    private static Point Header(ColumnView view) => view.PointToScreen(new Point(60, 20));
    private static Point Page(ColumnView view) => view.PointToScreen(new Point(200, 500));

    [TestMethod]
    public Task DragTitle_ReordersColumns() => With(async app =>
    {
        var (a, b, c) = (app.Deck.Views[0], app.Deck.Views[1], app.Deck.Views[2]);
        await Drag(app, Header(a), c.PointToScreen(new Point(350, 20)));
        CollectionAssert.AreEqual(new[] { b, c, a }, app.Deck.Views.ToArray());
        await Drag(app, Header(a), b.PointToScreen(new Point(20, 20)));
        CollectionAssert.AreEqual(new[] { a, b, c }, app.Deck.Views.ToArray());
        foreach (var view in app.Deck.Views) Assert.AreEqual(1, await app.Loads(view));
    });

    [TestMethod]
    public Task DragGap_ChangesWidthAndSavesIt() => With(async app =>
    {
        var a = app.Deck.Views[0];
        var edge = a.PointToScreen(new Point(a.ActualWidth + 4, 300));
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(app.Window).DpiScaleX;
        await Drag(app, edge, new Point(edge.X + 120 * scale, edge.Y));
        Assert.AreEqual(520, a.Width, 2);
        Assert.AreEqual(a.Width, app.Services.Columns.Column(a.Column.Id)!.Width, 0.01);
    });

    /// <summary>In "main" and "grid" the line between upper and lower pages moves up and down, in "grid" the middle one also left and right.</summary>
    [TestMethod]
    [DataRow(OmniDeck.Core.Workspaces.LayoutKind.Main)]
    [DataRow(OmniDeck.Core.Workspaces.LayoutKind.Grid)]
    public Task DragLine_ChangesHeightsAndSavesThem(OmniDeck.Core.Workspaces.LayoutKind layout) => With(async app =>
    {
        var deck = app.Deck;
        deck.SetLayout(layout);
        app.Window.UpdateLayout();
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(app.Window).DpiScaleX;
        var isGrid = layout == OmniDeck.Core.Workspaces.LayoutKind.Grid;
        var (upper, lower) = isGrid ? (deck.Views[0], deck.Views[1]) : (deck.Views[1], deck.Views[2]);
        foreach (var by in new[] { 150, -220 })
        {
            var (high, low) = (upper.Height, lower.Height);
            var line = upper.PointToScreen(new Point(200, upper.ActualHeight + 4));
            await Drag(app, line, new Point(line.X, line.Y + by * scale));
            Assert.AreEqual((high + by, low - by), (Math.Round(upper.Height), Math.Round(lower.Height)));
        }
        if (isGrid)
        {
            var width = upper.Width;
            var line = upper.PointToScreen(new Point(upper.ActualWidth + 4, 60));
            await Drag(app, line, new Point(line.X + 100 * scale, line.Y));
            Assert.AreEqual(width + 100, upper.Width, 2);
        }
        var saved = app.Services.Columns.Workspace(deck.WorkspaceId)!;
        Assert.AreEqual((deck.Split.Rows, deck.Split.Columns), (saved.RowRatio, saved.GridRatio));
        Assert.AreNotEqual(0.5, saved.RowRatio);
        foreach (var view in deck.Views) Assert.AreEqual(1, await app.Loads(view));
    });

    [TestMethod]
    public Task DragPanelEdge_FollowsTheMouse() => With(async app =>
    {
        var (dock, panel) = (app.Window.Assistant, app.Window.Assistant.Panel);
        app.Window.Width = 1400;
        dock.Show();
        app.Window.UpdateLayout();
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(app.Window).DpiScaleX;
        foreach (var by in new[] { 240, -160 })
        {
            var width = panel.ActualWidth;
            var edge = dock.Grip.PointToScreen(new Point(4, 300));
            await Drag(app, edge, new Point(edge.X + by * scale, edge.Y));
            Assert.AreEqual(width + by, panel.ActualWidth, 2);
        }
        Assert.AreEqual(panel.ActualWidth.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture), app.Services.Db.GetSetting("panel_width.Assistant.Short"));
    });

    [TestMethod]
    public Task ClickInPage_MakesTheColumnCurrent() => With(async app =>
    {
        var b = app.Deck.Views[1];
        Assert.AreNotEqual(b, app.Deck.Current);
        await Click(app, Page(b));
        await Ui.Until(() => app.Deck.Current == b, "column under the click", 3);
        Assert.IsFalse(b.Web!.CoreWebView2.IsMuted);
        Shots.Screen(app.Window, "main");
    });

    /// <summary>Design task 4: does the window see shortcuts while a web page has the keyboard?</summary>
    [TestMethod]
    public Task Shortcut_WorksWhileThePageHasTheKeyboard() => With(async app =>
    {
        var b = app.Deck.Views[1];
        await Click(app, Page(b));
        await Ui.Until(() => app.Deck.Current == b, "column under the click", 3);
        Assert.AreEqual("true", await app.Js(b, "document.hasFocus()"));
        NeedForeground(app);
        const byte control = 0x11, shift = 0x10, m = 0x4D;
        foreach (var key in new[] { control, shift, m }) keybd_event(key, 0, 0, 0);
        foreach (var key in new[] { m, shift, control }) keybd_event(key, 0, 2, 0);
        await Ui.Until(() => app.Deck.Maximized == b, "Ctrl+Shift+M", 3);
        await Task.Delay(300);
        Shots.Screen(app.Window, "maximized");
        Assert.AreEqual(1, await app.Loads(b));
    });

    [TestMethod]
    public Task MoreMenu_StaysAboveThePageAndZooms() => With(async app =>
    {
        var a = app.Deck.Views[0];
        var more = (FrameworkElement)a.FindName("MoreButton");
        await Click(app, more.PointToScreen(new Point(14, 14)));
        var zoomOut = PresentationSource.CurrentSources.OfType<HwndSource>().Where(s => s.RootVisual is not null)
            .SelectMany(s => Ui.Find<System.Windows.Controls.Button>(s.RootVisual)).Single(b => b.Content as string == "−");
        Shots.Screen(app.Window, "menu");
        for (var expected = 0.9; expected > 0.75; expected -= 0.1)
        {
            await Click(app, zoomOut.PointToScreen(new Point(10, 10)));
            Assert.AreEqual(expected, a.Column.Zoom, 0.001);
            Assert.IsTrue(zoomOut.IsVisible, "the menu stays open while zooming");
        }
    });

    [TestMethod]
    public Task CtrlWheel_ZoomIsSaved() => With(async app =>
    {
        var a = app.Deck.Views[0];
        await Click(app, Page(a));
        NeedForeground(app);
        keybd_event(0x11, 0, 0, 0);
        mouse_event(0x0800, 0, 0, -120, 0);
        await Task.Delay(300);
        keybd_event(0x11, 0, 2, 0);
        await Ui.Until(() => a.Column.Zoom < 1, "zoom", 3);
        var zoom = a.Column.Zoom;
        a.Web!.CoreWebView2.Navigate("https://b.omnideck.test/next.html");
        await Ui.Until(() => a.CurrentUrl.StartsWith("https://b."), "other site");
        await Task.Delay(500);
        Assert.AreEqual(zoom, a.Web.ZoomFactor, 0.001);
        Assert.AreEqual(zoom, app.Services.Columns.Column(a.Column.Id)!.Zoom);
        Assert.AreEqual(1.0, app.Deck.Views[1].Web!.ZoomFactor, 0.001);
    });

    [TestMethod]
    public Task MaximizedWindow_StaysInsideItsScreen() => With(async app =>
    {
        app.Window.WindowState = WindowState.Maximized;
        await Task.Delay(500);
        var handle = new WindowInteropHelper(app.Window).Handle;
        var screen = new ScreenInfo { Size = Marshal.SizeOf<ScreenInfo>() };
        Assert.IsTrue(GetMonitorInfoW(MonitorFromWindow(handle, 2), ref screen));
        Shots.Screen(app.Window, "window-maximized");
        var content = (FrameworkElement)app.Window.FindName("Root");
        var topLeft = content.PointToScreen(new Point(0, 0));
        var bottomRight = content.PointToScreen(new Point(content.ActualWidth, content.ActualHeight));
        Assert.AreEqual(screen.Work, new Edges((int)topLeft.X, (int)topLeft.Y, (int)bottomRight.X, (int)bottomRight.Y));

        app.Window.WindowState = WindowState.Normal;
        await Task.Delay(200);
        Assert.AreEqual(new Thickness(), content.Margin);
    });

    private record struct Edges(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenInfo { public int Size; public Edges Whole, Work; public int Flags; }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor, ref ScreenInfo info);
    [StructLayout(LayoutKind.Sequential)]
    private struct Int2 { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public int Size; public uint Time; }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Int2 at);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nint extra);
}
