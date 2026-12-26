using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Workspaces;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Workspaces;

/// <summary>Real mouse on the layouts and the rail. "Inconclusive" when another program holds the foreground.</summary>
[TestClass]
[TestCategory("Input")]
public sealed class LayoutInputTests
{
    private static Task With(OmniDeck.Core.Workspaces.LayoutKind layout, Func<TestApp, Task> test) => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, [.. Enumerable.Range(1, 5).Select(i => ("a.omnideck.test", "账号 " + i, TestApp.A))]);
        var app = await TestApp.StartAsync(folder, activate: true);
        app.Window.Topmost = true;
        app.Deck.SetLayout(layout);
        try
        {
            await Mouse(app, app.Window.PointToScreen(new Point(300, 20))); // empty part of the title bar
            await test(app);
        }
        finally
        {
            await app.CloseAsync();
        }
    });

    /// <summary>Presses at one point and releases at another, or clicks when there is only one.</summary>
    private static async Task Mouse(TestApp app, Point from, Point? to = null, string? shot = null)
    {
        SetCursorPos((int)from.X, (int)from.Y);
        await Task.Delay(60);
        mouse_event(0x0002, 0, 0, 0, 0);
        for (var i = 1; to is { } end && i <= 10; i++)
        {
            await Task.Delay(20);
            SetCursorPos((int)(from.X + (end.X - from.X) * i / 10), (int)(from.Y + (end.Y - from.Y) * i / 10));
        }
        // A click is released at once: while the button is down on the title bar, Windows keeps the thread of the window, and this method could not go on.
        if (to is not null) await Task.Delay(80);
        if (shot is not null) Shots.Screen(app.Window, shot);
        mouse_event(0x0004, 0, 0, 0, 0);
        await Task.Delay(200);
        if (GetForegroundWindow() != new WindowInteropHelper(app.Window).Handle)
            Assert.Inconclusive("The window is not in the foreground; a locked or disconnected desktop accepts no input.");
    }

    [TestMethod]
    public Task Main_DragTheGapChangesAndSavesTheRatio() => With(OmniDeck.Core.Workspaces.LayoutKind.Main, async app =>
    {
        var main = app.Deck.Views[0];
        var width = main.Width;
        var scale = VisualTreeHelper.GetDpi(app.Window).DpiScaleX;
        var gap = main.PointToScreen(new Point(main.ActualWidth + 4, 300));
        Shots.Screen(app.Window, "layout-main");
        await Mouse(app, gap, new Point(gap.X - 150 * scale, gap.Y));
        Assert.AreEqual(width - 150, main.Width, 3);
        Assert.AreEqual(app.Deck.MainRatio, new WorkspaceStore(app.Services.Db).All()[0].MainRatio, 0.0001);
        Assert.AreEqual(400, main.Column.Width, "the width for the column layout stays");
    });

    [TestMethod]
    public Task Grid_DragTitleReordersWithoutReloading() => With(OmniDeck.Core.Workspaces.LayoutKind.Grid, async app =>
    {
        var before = app.Deck.Views.ToArray();
        Shots.Screen(app.Window, "layout-grid");
        // From the first cell to the lower half of the third, which is at the top right.
        await Mouse(app, before[0].PointToScreen(new Point(60, 20)), before[2].PointToScreen(new Point(200, before[2].ActualHeight - 30)), "drag-grid");
        CollectionAssert.AreEqual(new[] { before[1], before[2], before[0], before[3], before[4] }, app.Deck.Views.ToArray());
        foreach (var view in before) Assert.AreEqual(1, await app.Loads(view));
    });

    [TestMethod]
    public Task Rail_ClickSwitchesTheWorkspace() => With(OmniDeck.Core.Workspaces.LayoutKind.Columns, async app =>
    {
        var manager = WorkspaceManager.Of(app.Services);
        var first = app.Deck.WorkspaceId;
        var second = await manager.CreateAsync("影像", app.Window);
        await Task.Delay(200);
        Shots.Screen(app.Window, "workspace-empty");
        var rail = Ui.Find<WorkspaceRail>(app.Window).Single();
        Button Item(long id) => Ui.Find<Button>(rail).Single(b => b.DataContext is RailItem item && item.Id == id);
        await Mouse(app, Item(first).PointToScreen(new Point(30, 30)));
        Assert.AreEqual(first, app.Deck.WorkspaceId);
        await Task.Delay(300);
        Shots.Screen(app.Window, "workspace-first");
        await Mouse(app, Item(second).PointToScreen(new Point(30, 30)));
        Assert.AreEqual(second, app.Deck.WorkspaceId);
    });

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
}
