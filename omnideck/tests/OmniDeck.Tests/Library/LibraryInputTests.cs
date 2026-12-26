using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using OmniDeck.App.Library;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Library;

/// <summary>
/// Favourites with the real mouse and keyboard. Like the other input tests these need the foreground,
/// and report "inconclusive" when the desktop is locked or another program holds it.
/// </summary>
[TestClass]
[TestCategory("Input")]
public sealed class LibraryInputTests
{
    private static Task With(Func<TestApp, FavoriteService, Task> test) => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, ("a.omnideck.test", "甲", TestApp.A), ("b.omnideck.test", "甲", TestApp.B));
        var app = await TestApp.StartAsync(folder, activate: true);
        app.Window.Topmost = true;
        try
        {
            await Click(app, app.Window.PointToScreen(new Point(300, 20))); // empty part of the title bar
            await test(app, FavoriteService.Of(app.Services));
        }
        finally
        {
            await app.CloseAsync();
        }
    });

    private static async Task Click(TestApp app, Point at, bool right = false)
    {
        SetCursorPos((int)at.X, (int)at.Y);
        await Task.Delay(80);
        mouse_event(right ? 0x0008u : 0x0002u, 0, 0, 0, 0);
        mouse_event(right ? 0x0010u : 0x0004u, 0, 0, 0, 0);
        await Task.Delay(300);
        var front = GetForegroundWindow();
        GetWindowThreadProcessId(front, out var owner);
        if (owner != (uint)Environment.ProcessId)
            Assert.Inconclusive("The window is not in the foreground; a locked or disconnected desktop accepts no input.");
    }

    private static async Task Press(params byte[] keys)
    {
        foreach (var key in keys)
        {
            keybd_event(key, 0, 0, 0);
            keybd_event(key, 0, 2, 0);
        }
        await Task.Delay(150);
    }

    private const byte Tab = 0x09, Enter = 0x0D, Escape = 0x1B;

    private static Point Center(FrameworkElement element) => element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));

    [TestMethod]
    public Task Popup_TakesTheKeyboardFromThePageAndClosesOnAClickOutside() => With(async (app, favorites) =>
    {
        var view = app.Deck.Views[0];
        var page = view.PointToScreen(new Point(200, 600));
        await Click(app, page); // now the web page has the keyboard
        Assert.AreEqual("true", await app.Js(view, "document.hasFocus()"));

        var star = Ui.Find<FavoriteButton>(view).Single();
        await Click(app, Center(star));
        Assert.IsTrue(favorites.Popup.IsOpen);
        Shots.Screen(app.Window, "favorite-popup-screen");
        await Press(0x31, 0x32);
        Assert.AreEqual("12", favorites.Popup.TagsBox.Text);
        await Press(Tab, 0x33);
        Assert.AreEqual("3", favorites.Popup.NoteBox.Text);
        Assert.AreEqual("\"\"", await app.Js(view, "text.value"), "nothing was typed into the page");

        await Click(app, page);
        Assert.IsFalse(favorites.Popup.IsOpen, "a click on the page closes it");
        var saved = favorites.Store.All().Single();
        Assert.AreEqual(("12", "3"), (saved.Tags, saved.Note));
    });

    [TestMethod]
    public Task Popup_EnterSavesAndEscapeDoesNot() => With(async (app, favorites) =>
    {
        var star = Ui.Find<FavoriteButton>(app.Deck.Views[0]).Single();
        await Click(app, Center(star));
        await Press(0x31, Enter);
        Assert.IsFalse(favorites.Popup.IsOpen);
        Assert.AreEqual("1", favorites.Store.All().Single().Tags);
        await Click(app, Center(star));
        await Press(0x32, Escape);
        Assert.IsFalse(favorites.Popup.IsOpen);
        Assert.AreEqual("1", favorites.Store.All().Single().Tags);
    });

    [TestMethod]
    public Task PageMenu_RealRightClickSavesTheLink() => With(async (app, favorites) =>
    {
        var view = app.Deck.Views[0];
        var box = System.Text.Json.JsonSerializer.Deserialize<double[]>(await app.Js(view, "(r => [r.left + 10, r.top + 8])(blank.getBoundingClientRect())"))!;
        await Click(app, view.Web!.PointToScreen(new Point(box[0], box[1])), right: true);
        Shots.Screen(app.Window, "page-menu-screen");
        Assert.AreEqual(0, favorites.Store.Count());
        await Press(0x28 /* down */, Enter);
        await Ui.Until(() => favorites.Store.Count() == 1, "saved link", 3);
        Assert.AreEqual("新窗口链接", favorites.Store.All().Single().Title);
        await Task.Delay(500);
        Assert.IsTrue(favorites.Popup.IsOpen, "the window for tags stays although the page got the keyboard back");
        await Press(0x31, Enter);
        Assert.AreEqual("1", favorites.Store.All().Single().Tags);
    });

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nint extra);
}
