using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Data;

namespace OmniDeck.Tests.Columns;

/// <summary>The place the main window gives to a further side panel, also to a wide one that shows a diagram.</summary>
[TestClass]
public sealed class SidePanelTests
{
    private const double Wide = 900;
    private const string SiteA = "a.omnideck.test";

    private sealed class WideDock(MainWindow window, FrameworkElement panel) : SideDock(window, panel, Wide, "Icon.Zoom", "Add.Title");

    private static Task With(int columns, Func<TestApp, WideDock, Border, Task> test) => With(columns, app =>
    {
        var panel = new Border();
        var dock = new WideDock(app.Window, panel);
        app.Window.UpdateLayout();
        return test(app, dock, panel);
    });

    private static Task With(int columns, Func<TestApp, Task> test) => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, [.. Enumerable.Repeat((SiteA, "甲", TestApp.A), columns)]);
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

    private static Rect PlaceOf(FrameworkElement element, Visual inside) =>
        element.TransformToAncestor(inside).TransformBounds(new Rect(element.RenderSize));

    [TestMethod]
    public Task WidePanel_LeavesRoomForAColumnAndReloadsNothing() => With(5, async (app, dock, panel) =>
    {
        var (window, deck) = (app.Window, app.Deck);
        window.Width = 1400;
        window.UpdateLayout();
        foreach (var view in deck.Views) await app.Js(view, "text.value='草稿'");
        deck.ScrollTo(1);
        deck.SetCurrent(deck.Views[2]);
        window.UpdateLayout();
        Rect[] Places() => [.. deck.Views.Select(v => v.IsVisible ? PlaceOf(v, window) : Rect.Empty)];
        double[] SavedWidths() => [.. app.Services.Columns.Columns(deck.WorkspaceId).Select(c => c.Width)];
        var (places, widths, scroll) = (Places(), SavedWidths(), deck.ScrollIndex);

        for (var i = 0; i < 3; i++)
        {
            dock.Show();
            window.UpdateLayout();
            Assert.AreEqual(Wide, panel.ActualWidth, 1);
            var shown = deck.Views.Where(v => v.IsVisible).ToList();
            Assert.IsNotEmpty(shown);
            foreach (var view in shown)
                Assert.IsGreaterThanOrEqualTo(PlaceOf(panel, window).Right, PlaceOf(view, window).Left, "a page would cover the panel");
            Assert.IsGreaterThanOrEqualTo(DeckColumn.MinWidth, PlaceOf(shown[0], window).Width);

            dock.Show(false);
            window.UpdateLayout();
            CollectionAssert.AreEqual(places, Places());
        }

        CollectionAssert.AreEqual(widths, SavedWidths());
        Assert.AreEqual((scroll, deck.Views[2]), (deck.ScrollIndex, deck.Current));
        foreach (var view in deck.Views)
        {
            Assert.AreEqual(1, await app.Loads(view));
            Assert.AreEqual("\"草稿\"", await app.Js(view, "text.value"));
        }
    });

    [TestMethod]
    public Task Panels_OnlyOneIsOpenAtATime() => With(1, (app, dock, panel) =>
    {
        SideDock[] all = [app.Window.Favorites, app.Window.Assistant, app.Window.Trends, dock];
        CollectionAssert.AreEquivalent(all, app.Window.Docks);
        foreach (var open in all.Concat(all.Reverse()))
        {
            open.Show();
            app.Window.UpdateLayout();
            foreach (var other in all) Assert.AreEqual(other == open, other.IsOpen);
            Assert.AreEqual(open == dock, panel.IsVisible);
        }
        app.Window.Favorites.Toggle();
        Assert.IsFalse(all.Any(d => d.IsOpen));
        return Task.CompletedTask;
    });

    // ---- Width ----

    /// <summary>What the grip does while the mouse pulls it.</summary>
    internal static void Pull(SideDock dock, double by, bool cancel = false)
    {
        dock.Grip.RaiseEvent(new DragStartedEventArgs(0, 0));
        dock.Grip.RaiseEvent(new DragDeltaEventArgs(by / 2, 0));
        dock.Grip.RaiseEvent(new DragDeltaEventArgs(by / 2, 0));
        dock.Grip.RaiseEvent(new DragCompletedEventArgs(by, 0, cancel));
    }

    [TestMethod]
    public Task Grip_ChangesTheWidthAndTheNextStartHasIt() => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, (SiteA, "甲", TestApp.A), (SiteA, "甲", TestApp.A));
        var app = await TestApp.StartAsync(folder);
        try
        {
            var (window, dock, panel) = (app.Window, app.Window.Assistant, app.Window.Assistant.Panel);
            window.Width = 1400;
            window.UpdateLayout();
            Assert.IsFalse(dock.Grip.IsVisible);
            dock.Show();
            window.UpdateLayout();
            Assert.IsTrue(dock.Grip.IsVisible);
            var usual = panel.ActualWidth;
            Assert.AreEqual(480, usual);

            Pull(dock, 200);
            Assert.AreEqual(usual + 200, panel.ActualWidth, 0.1);
            Assert.AreEqual(PlaceOf(panel, window).Right, PlaceOf(dock.Grip, window).Left, 0.1);
            foreach (var view in app.Deck.Views.Where(v => v.IsVisible))
                Assert.IsGreaterThanOrEqualTo(PlaceOf(dock.Grip, window).Right, PlaceOf(view, window).Left, "a page would cover the grip");

            Pull(dock, 100, cancel: true);
            Assert.AreEqual(usual + 200, panel.ActualWidth, 0.1, "a cancelled pull changes nothing");
            Pull(dock, 5000);
            Assert.IsGreaterThanOrEqualTo(DeckColumn.MinWidth, app.Deck.ActualWidth, "one column always fits beside it");
            Pull(dock, -5000);
            Assert.AreEqual(300, panel.ActualWidth, 0.1);
            Pull(dock, 260);

            dock.Grip.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dock.Grip)!, 0, Key.Right) { RoutedEvent = UIElement.KeyDownEvent });
            Assert.AreEqual(580, panel.ActualWidth, 0.1);

            window.Width = 800; // less room for a while; the chosen width is not forgotten
            window.UpdateLayout();
            Assert.IsLessThan(580, panel.ActualWidth);
            window.Width = 1400;
            window.UpdateLayout();
            Assert.AreEqual(580, panel.ActualWidth, 0.1);

            window.Trends.Show();
            window.UpdateLayout();
            Assert.AreEqual(760, window.Trends.Panel.ActualWidth, 0.1, "every panel has its own width");
            foreach (var view in app.Deck.Views) Assert.AreEqual(1, await app.Loads(view));
        }
        finally
        {
            await app.CloseAsync();
        }

        app = await TestApp.StartAsync(folder);
        try
        {
            app.Window.Width = 1400;
            app.Window.Assistant.Show();
            app.Window.UpdateLayout();
            Assert.AreEqual(580, app.Window.Assistant.Panel.ActualWidth, 0.1);
        }
        finally
        {
            await app.CloseAsync();
        }
    });

    [TestMethod]
    [DataRow("")]
    [DataRow("NaN")]
    [DataRow("-20")]
    [DataRow("x")]
    public Task Width_UnusableValueIsIgnored(string saved) => With(1, app =>
    {
        app.Services.Db.SetSetting("panel_width.Add.Title", saved);
        var dock = new WideDock(app.Window, new Border());
        app.Window.Width = 1400;
        dock.Show();
        app.Window.UpdateLayout();
        Assert.AreEqual(Wide, dock.Grip.TranslatePoint(new Point(), (UIElement)app.Window.DeckHost.Parent).X, 1);
        return Task.CompletedTask;
    });

    // ---- A window of its own ----

    [TestMethod]
    public Task OwnWindow_TakesThePanelOutAndPutsItBackUnchanged() => With(2, async (app, dock, panel) =>
    {
        var (window, deck) = (app.Window, app.Deck);
        window.Width = 1400;
        var box = new TextBox { Text = "写到一半" };
        panel.Child = box;
        window.UpdateLayout();
        var alone = deck.ActualWidth;
        dock.Show();
        window.UpdateLayout();
        Assert.AreEqual(Texts.Get("Panel.TakeOut"), AutomationProperties.GetName(dock.OutButton));

        Ui.Click(dock.OutButton);
        var own = dock.OwnWindow!;
        own.UpdateLayout();
        window.UpdateLayout();
        Assert.IsTrue(dock.IsOpen && dock.IsDetached && own.IsVisible && panel.IsVisible);
        Assert.AreEqual((own, own), (Window.GetWindow(panel), Window.GetWindow(dock.OutButton)));
        Assert.AreEqual(alone, deck.ActualWidth, 0.1, "the columns have the whole window again");
        Assert.IsNull(own.Owner, "it may go behind the main window");
        Assert.IsTrue(own.ShowInTaskbar && own.ResizeMode == ResizeMode.CanResize);
        Assert.AreEqual(Texts.Get("Add.Title"), own.Title);
        Assert.AreEqual(Texts.Get("Panel.PutBack"), AutomationProperties.GetName(dock.OutButton));
        (own.Width, own.Height) = (1000, 640);
        own.UpdateLayout();
        Assert.IsGreaterThan(900, panel.ActualWidth, "it grows with its window");

        window.Favorites.Show(); // another panel can stand in the main window meanwhile
        Assert.IsTrue(window.Favorites.IsOpen && dock.IsOpen);
        window.Favorites.Show(false);

        Ui.Click(dock.OutButton);
        window.UpdateLayout();
        Assert.IsTrue(dock.IsOpen && !dock.IsDetached && !own.IsVisible);
        Assert.AreEqual(window, Window.GetWindow(panel));
        Assert.AreEqual(Wide, panel.ActualWidth, 1);
        Assert.AreEqual(("写到一半", box), (box.Text, panel.Child));
        foreach (var view in deck.Views)
        {
            Assert.IsGreaterThanOrEqualTo(PlaceOf(panel, window).Right, view.IsVisible ? PlaceOf(view, window).Left : double.MaxValue);
            Assert.AreEqual(1, await app.Loads(view));
        }
    });

    [TestMethod]
    public Task OwnWindow_ClosesReopensAndComesForward() => With(1, async (app, dock, panel) =>
    {
        var rail = app.Window.RailBottom.Children.OfType<Button>().ToList()[^2]; // the last one before the settings
        dock.Show();
        dock.Move(toOwnWindow: true);
        var first = dock.OwnWindow!;
        (first.Width, first.Height) = (720, 500);
        first.WindowState = WindowState.Minimized;
        Ui.Click(rail);
        Assert.AreEqual(first, dock.OwnWindow);
        await Ui.Until(() => first.WindowState == WindowState.Normal, "the button brings it forward"); // Windows restores it a moment later

        first.Close(); // like the user, with the cross
        Assert.IsTrue(!dock.IsOpen && !dock.IsDetached && !panel.IsVisible);
        Ui.Click(rail);
        var second = dock.OwnWindow!;
        Assert.AreNotEqual(first, second);
        Assert.AreEqual((720d, 500d), (second.Width, second.Height), "opened where and as large as it was closed");
        dock.Toggle(); // the close button of the panel
        Assert.IsFalse(dock.IsOpen || second.IsVisible);

        dock.Show();
        dock.Move(toOwnWindow: false);
        dock.Show(false);
        Ui.Click(rail);
        Assert.IsTrue(dock.IsOpen && !dock.IsDetached, "put back, it stays in the main window");
    });

    /// <summary>Otherwise the program would go on running without a main window.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task OwnWindow_FollowsTheMainWindow(bool tray) => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, (SiteA, "甲", TestApp.A));
        var app = await TestApp.StartAsync(folder);
        foreach (var dock in app.Window.Docks)
        {
            dock.Show();
            dock.Move(toOwnWindow: true);
        }
        var own = app.Window.Docks.ConvertAll(d => d.OwnWindow!);
        Assert.IsTrue(own.TrueForAll(w => w.IsVisible));
        if (tray)
        {
            Preferences.Of(app.Services).SetCloseToTray(true);
            app.Window.Close();
            await Ui.Until(() => !app.Window.IsVisible, "hidden window");
            Assert.IsFalse(own.Exists(w => w.IsVisible));
            await Tray.Of(app.Services).OpenAsync();
            Assert.IsTrue(own.TrueForAll(w => w.IsVisible));
            Preferences.Of(app.Services).SetCloseToTray(false);
        }
        await app.CloseAsync();
        Assert.IsFalse(Application.Current.Windows.OfType<PanelWindow>().Any());
    });

    /// <summary>The button must not lie on the title or the close button of a panel.</summary>
    [TestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public Task OutButton_HasRoomInTheHeaderOfEveryPanel(string language) => With(1, app =>
    {
        try
        {
            Texts.Apply(language);
            foreach (var (dock, panel) in new (SideDock, FrameworkElement)[]
                     {
                         (app.Window.Favorites, app.Window.Favorites.Panel), (app.Window.Assistant, app.Window.Assistant.Panel),
                         (app.Window.Trends, app.Window.Trends.Panel),
                     })
            {
                dock.Show();
                Pull(dock, -5000); // the narrowest panel
                app.Window.UpdateLayout();
                Shots.Save(app.Window, $"panel-{panel.GetType().Name}-{language}");
                var button = PlaceOf(dock.OutButton, app.Window);
                var close = PlaceOf((Button)panel.FindName("CloseButton"), app.Window);
                Assert.AreEqual(close.Top, button.Top, 1);
                Assert.IsTrue(button.Right <= close.Left && close.Left - button.Right < 12, $"{button} beside {close}");
                foreach (var text in Ui.Find<TextBlock>(panel).Where(t => t.IsVisible && t.ActualWidth > 0))
                {
                    var alone = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontFamily = text.FontFamily, FontWeight = text.FontWeight };
                    alone.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); // a title fills the rest of its row
                    var needed = PlaceOf(text, app.Window) with { Width = Math.Min(text.ActualWidth, alone.DesiredSize.Width) };
                    Assert.IsFalse(needed.IntersectsWith(button), $"{text.Text}: {needed} under {button}");
                }
            }
        }
        finally
        {
            Texts.Apply("zh-CN");
        }
        return Task.CompletedTask;
    });

    /// <summary>The settings must stay reachable in the smallest window, however many workspaces there are.</summary>
    [TestMethod]
    public Task SmallestWindow_ShowsEveryPanelButtonBelowTheWorkspaces() => With(1, async app =>
    {
        var (window, dock, panel) = (app.Window, app.Window.Trends, app.Window.Trends.Panel);
        for (var i = 0; i < 6; i++) app.Services.Columns.AddWorkspace($"空间 {i}");
        await WorkspaceManager.Of(app.Services).CreateAsync("最后", window);
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        await Ui.Until(() => Math.Abs(window.ActualHeight - window.MinHeight) < 2, "small window");
        window.UpdateLayout();

        var buttons = window.RailBottom.Children.OfType<Button>().ToList();
        Assert.HasCount(4, buttons);
        Assert.AreEqual(window.SettingsButton, buttons[^1], "the settings stay last");
        var rail = PlaceOf(window.RailTop, window.Root);
        foreach (var button in buttons)
        {
            var place = PlaceOf(button, window.Root);
            Assert.AreEqual(54, place.Height, 0.1);
            Assert.IsGreaterThanOrEqualTo(rail.Bottom, place.Top, "covered by the workspaces");
            Assert.IsLessThanOrEqualTo(window.Root.ActualHeight, place.Bottom, "cut off by the window");
        }

        Ui.Click(buttons[^2]);
        window.UpdateLayout();
        Assert.IsTrue(dock.IsOpen);
        Assert.IsGreaterThanOrEqualTo(300, panel.ActualWidth);
        Assert.IsLessThan(window.Root.ActualWidth, PlaceOf(panel, window.Root).Right);
    });
}
