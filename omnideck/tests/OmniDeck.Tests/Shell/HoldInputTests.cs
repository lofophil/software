using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OmniDeck.App.Library;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Data;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Shell;

/// <summary>
/// Presses buttons with the real mouse for 5, 100 and 700 milliseconds, ten times each. In every second press an arrow key is held down too:
/// that key moved the focus and so undid the press, before Shell/SteadyPress.cs. Needs the foreground like the other input tests.
/// </summary>
[TestClass]
[TestCategory("Input")]
public sealed class HoldInputTests
{
    private const int Times = 10;
    private static readonly int[] Milliseconds = [5, 100, 700];

    private static Task With(Func<TestApp, Task> test) => Ui.Run(async () =>
    {
        var app = await TestApp.StartAsync(Surfaces.Seed(), activate: true);
        app.Window.Topmost = true;
        try
        {
            await Press(app.Window.PointToScreen(new Point(300, 20)), 0, false); // empty part of the title bar
            NeedForeground();
            await test(app);
        }
        finally
        {
            foreach (var window in Application.Current.Windows.OfType<Window>().Where(w => w.Owner == app.Window).ToList()) window.Close();
            Preferences.Of(app.Services).SetCloseToTray(false); // otherwise the window would only hide
            await app.CloseAsync();
        }
    }, TimeSpan.FromSeconds(170));

    /// <param name="after">Checks the effect and puts everything back for the next press.</param>
    private static async Task Hold(string name, Func<ButtonBase> find, Func<Task>? before = null, Func<Task>? after = null)
    {
        var failed = new List<string>();
        foreach (var ms in Milliseconds)
            for (var i = 0; i < Times; i++)
            {
                if (before is not null) await before();
                var button = find();
                await Ui.Until(() => button.IsVisible && button.IsEnabled, name, 3); // a new theme builds the window again, which takes a moment
                var clicks = 0;
                void Count(object sender, RoutedEventArgs e) => clicks++;
                button.Click += Count;
                await Press(button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2)), ms, arrow: i % 2 == 1);
                for (var wait = 0; clicks == 0 && wait < 10; wait++) await Task.Delay(20);
                button.Click -= Count;
                NeedForeground();
                if (clicks != 1) failed.Add($"{ms} ms, press {i + 1}: {clicks} clicks");
                else if (after is not null) await after();
            }
        Console.WriteLine($"{name}: {Milliseconds.Length * Times - failed.Count} of {Milliseconds.Length * Times}");
        Assert.AreEqual(0, failed.Count, $"{name}: {string.Join("; ", failed)}");
    }

    private static async Task Press(Point at, int ms, bool arrow, Point? releaseAt = null)
    {
        SetCursorPos((int)at.X, (int)at.Y);
        await Task.Delay(60);
        mouse_event(0x0002, 0, 0, 0, 0);
        if (ms > 0)
        {
            var clock = Stopwatch.StartNew();
            do
            {
                if (arrow) keybd_event(Left, 0x4B, 1 /* extended */, 0);
                await Task.Delay(Math.Clamp(ms - (int)clock.ElapsedMilliseconds, 1, 30));
            }
            while (clock.ElapsedMilliseconds < ms);
        }
        if (releaseAt is { } end)
        {
            SetCursorPos((int)end.X, (int)end.Y);
            await Task.Delay(40);
        }
        mouse_event(0x0004, 0, 0, 0, 0);
        if (arrow) keybd_event(Left, 0x4B, 3, 0);
        await Task.Delay(40);
    }

    private static void NeedForeground()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var owner);
        if (owner != (uint)Environment.ProcessId)
            Assert.Inconclusive("The window is not in the foreground; a locked or disconnected desktop accepts no input.");
    }

    private static Button Named(FrameworkElement place, string name) => (Button)place.FindName(name);

    /// <summary>Each press starts with the keyboard in the page, as after reading or typing there.</summary>
    [TestMethod]
    public Task ControlBar_RefreshAndSound() => With(async app =>
    {
        var view = app.Deck.Views[1];
        var page = view.PointToScreen(new Point(200, 500));
        async Task ClickPage()
        {
            await Press(page, 0, false);
            await Ui.Until(async () => await app.Js(view, "document.hasFocus()") == "true", "keyboard in the page", 3);
        }
        await Hold("refresh", () => Named(view, "RefreshButton"), ClickPage, () => app.Ready(view));
        var sound = view.Column.Sound;
        await Hold("sound", () => Named(view, "SoundButton"), ClickPage, () =>
        {
            Assert.AreNotEqual(sound, view.Column.Sound, "every click turns the sound on or off");
            sound = view.Column.Sound;
            return Task.CompletedTask;
        });
    });

    [TestMethod]
    public Task ControlBar_BackAndMaximize() => With(async app =>
    {
        var view = app.Deck.Views[0];
        var total = Times * Milliseconds.Length;
        for (var i = 1; i <= total; i++)
        {
            view.Web!.CoreWebView2.Navigate($"https://a.omnideck.test/next.html?{i}");
            await Ui.Until(() => view.CurrentUrl.EndsWith("?" + i) && view.Web.CanGoBack, "page " + i);
            await Ui.Until(async () => await app.Js(view, "document.readyState") == "\"complete\"", "loaded page " + i);
        }
        var left = total;
        await Hold("back", () => Named(view, "BackButton"), null, async () =>
        {
            left--;
            await Ui.Until(() => view.CurrentUrl.EndsWith(left == 0 ? "index.html" : "?" + left), $"page {left}", 5);
        });
        await Hold("maximise column", () => Named(view, "MaximizeButton"));
    });

    [TestMethod]
    public Task ControlBar_FavouriteAndMore() => With(async app =>
    {
        var view = app.Deck.Views[1];
        var popup = FavoriteService.Of(app.Services).Popup;
        await Hold("favourite", () => Ui.Find<FavoriteButton>(view).Single(), null, async () =>
        {
            Assert.IsTrue(popup.IsOpen);
            popup.IsOpen = false;
            await Task.Delay(200);
        });
        ContextMenu? Menu() => PresentationSource.CurrentSources.OfType<PresentationSource>().Where(s => s.RootVisual is not null)
            .SelectMany(s => Ui.Find<ContextMenu>(s.RootVisual)).FirstOrDefault(m => m.IsOpen);
        await Hold("more", () => Named(view, "MoreButton"), null, async () =>
        {
            await Ui.Until(() => Menu() is not null, "menu", 3);
            Menu()!.IsOpen = false;
            await Ui.Until(() => Menu() is null, "closed menu", 3);
            await Task.Delay(200);
        });
    });

    [TestMethod]
    public Task RailAndTitleBar() => With(async app =>
    {
        var rail = Ui.Find<WorkspaceRail>(app.Window).Single();
        var saved = app.Window.RailBottom.Children.OfType<Button>().First();
        var isOpen = app.Window.Favorites.IsOpen;
        await Hold("favourites in the rail", () => saved, null, () =>
        {
            Assert.AreNotEqual(isOpen, app.Window.Favorites.IsOpen);
            isOpen = !isOpen;
            return Task.CompletedTask;
        });
        var before = app.Deck.WorkspaceId;
        IEnumerable<Button> Others() => Ui.Find<Button>(rail).Where(b => b.DataContext is RailItem { IsCurrent: false });
        var slowest = TimeSpan.Zero;
        await Hold("workspace", () => Others().Single(), async () =>
        {
            // The rail is filled again after a switch, and its new buttons exist only once they are drawn.
            var clock = Stopwatch.StartNew();
            await Ui.Until(() => Others().Any(), "button of the other workspace", 3);
            if (clock.Elapsed > slowest) slowest = clock.Elapsed;
        }, async () =>
        {
            await Ui.Until(() => app.Deck.WorkspaceId != before, "other workspace", 3);
            before = app.Deck.WorkspaceId;
        });
        Console.WriteLine($"rail drawn again after at most {slowest.TotalMilliseconds:F0} ms");
        await Hold("layout", () => Ui.Find<RadioButton>(app.Window).First(b => b.Name is "MainButton" or "GridButton" && b.IsChecked == false));
    });

    [TestMethod]
    public Task SettingsWindow_ThemeAndTray() => With(async app =>
    {
        _ = Application.Current.Dispatcher.InvokeAsync(() => new SettingsWindow(app.Services) { Owner = app.Window, Topmost = true }.ShowDialog());
        await Ui.Until(() => Application.Current.Windows.OfType<SettingsWindow>().Any(w => w.IsLoaded), "settings");
        var settings = Application.Current.Windows.OfType<SettingsWindow>().Single();
        await Task.Delay(300);
        await Hold("theme", () => settings.DarkButton.IsChecked == true ? settings.LightButton : settings.DarkButton);
        var tray = Preferences.Of(app.Services).CloseToTray;
        await Hold("tray switch", () => settings.TraySwitch, null, () =>
        {
            Assert.AreNotEqual(tray, Preferences.Of(app.Services).CloseToTray);
            tray = !tray;
            return Task.CompletedTask;
        });
    });

    [TestMethod]
    public Task ConfirmWindow_Cancel() => With(async app =>
    {
        DeleteWorkspaceWindow? dialog = null;
        bool? answer = null;
        await Hold("cancel", () => Ui.Find<Button>(dialog!).Single(b => b.IsCancel), async () =>
        {
            answer = null;
            dialog = new DeleteWorkspaceWindow("示例") { Owner = app.Window, Topmost = true };
            _ = Application.Current.Dispatcher.InvokeAsync(() => answer = dialog.ShowDialog());
            await Ui.Until(() => dialog.IsLoaded, "dialog", 3);
            await Task.Delay(100);
        }, async () =>
        {
            await Ui.Until(() => !dialog!.IsVisible && answer is not null, "closed dialog", 3);
            Assert.IsFalse(answer);
        });
    });

    [TestMethod]
    public Task Press_ReleasedBesideTheButtonDoesNothing() => With(async app =>
    {
        var sound = Named(app.Deck.Views[1], "SoundButton");
        var clicks = 0;
        sound.Click += (_, _) => clicks++;
        var on = sound.PointToScreen(new Point(14, 14));
        for (var i = 0; i < Times; i++) await Press(on, 100, arrow: i % 2 == 1, releaseAt: sound.PointToScreen(new Point(14, 70)));
        NeedForeground();
        Assert.AreEqual(0, clicks);
        await Press(on, 100, false);
        Assert.AreEqual(1, clicks);
    });

    private const byte Left = 0x25;

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nint extra);
}
