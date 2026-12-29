using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using OmniDeck.App.Library;
using OmniDeck.App.Settings;
using OmniDeck.App.Workspaces;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Settings;

/// <summary>
/// Shortcuts and settings with the real mouse and keyboard. Like the other input tests these need the foreground,
/// and report "inconclusive" when the desktop is locked or another program holds it.
/// </summary>
[TestClass]
[TestCategory("Input")]
public sealed class SettingsInputTests
{
    private const byte Control = 0x11, Escape = 0x1B, Tab = 0x09, Space = 0x20, Shift = 0x10;

    private static Task With(Func<TestApp, Task> test) => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, ("a.omnideck.test", "甲", TestApp.A), ("b.omnideck.test", "甲", TestApp.B));
        var app = await TestApp.StartAsync(folder, services => services.Columns.AddWorkspace("第二"), activate: true);
        app.Window.Topmost = true;
        try
        {
            await Click(app.Window.PointToScreen(new Point(300, 20))); // empty part of the title bar
            await test(app);
        }
        finally
        {
            await app.CloseAsync();
        }
    });

    private static async Task Click(Point at)
    {
        SetCursorPos((int)at.X, (int)at.Y);
        await Task.Delay(80);
        mouse_event(0x0002, 0, 0, 0, 0);
        mouse_event(0x0004, 0, 0, 0, 0);
        await Task.Delay(300);
        GetWindowThreadProcessId(GetForegroundWindow(), out var owner);
        if (owner != (uint)Environment.ProcessId)
            Assert.Inconclusive("The window is not in the foreground; a locked or disconnected desktop accepts no input.");
    }

    private static async Task Press(params byte[] keys)
    {
        foreach (var key in keys) keybd_event(key, 0, 0, 0);
        foreach (var key in keys.Reverse()) keybd_event(key, 0, 2, 0);
        await Task.Delay(200);
    }

    [TestMethod]
    public Task Shortcuts_WorkWhileThePageHasTheKeyboard() => With(async app =>
    {
        var view = app.Deck.Views[1];
        await Click(view.PointToScreen(new Point(200, 500)));
        Assert.AreEqual("true", await app.Js(view, "document.hasFocus()"));

        await Press(Control, 0x44 /* D */);
        var favorites = FavoriteService.Of(app.Services);
        Assert.AreEqual(view.CurrentUrl, favorites.Store.All().Single().Url);
        await Press(Escape);

        var second = WorkspaceManager.Of(app.Services).Store.All()[1].Id;
        await Click(view.PointToScreen(new Point(200, 500)));
        await Press(Control, 0x32 /* 2 */);
        await Ui.Until(() => app.Deck.WorkspaceId == second, "second workspace", 3);
        await Press(Control, 0x31 /* 1 */);
        await Ui.Until(() => app.Deck.Views.Contains(view), "first workspace", 3);
        Assert.AreEqual(1, await app.Loads(view));
    });

    /// <summary>An input method sees the keys typed into a text box of a page first, and uses Ctrl+Shift+M itself.</summary>
    [TestMethod]
    public Task Shortcuts_WorkWhileAChineseInputMethodIsOn() => With(async app =>
    {
        var view = app.Deck.Views[0];
        var box = System.Text.Json.JsonSerializer.Deserialize<double[]>(await app.Js(view, "(r => [r.left + 20, r.top + 10])(text.getBoundingClientRect())"))!;
        await Click(view.Web!.PointToScreen(new Point(box[0], box[1])));
        Assert.AreEqual("\"text\"", await app.Js(view, "document.activeElement.id"));
        PostMessage(FocusedWindow(), 0x0050 /* WM_INPUTLANGCHANGEREQUEST */, 0, LoadKeyboardLayout("00000804", 0));
        await Task.Delay(1000);
        await Press(0x4E /* N */);
        await Press(0x49 /* I */);
        // The letters stay in the window of the input method; some do not tell the page about them.
        if (await app.Js(view, "text.value") == "\"ni\"") Assert.Inconclusive("There is no Chinese input method in Chinese mode on this computer.");
        Shots.Screen(app.Window, "input-method");
        await Press(Escape);

        await Press(Control, Shift, 0x4D /* M */);
        Shots.Screen(app.Window, "input-method-maximised");
        await Ui.Until(() => app.Deck.Maximized == view, "maximised", 3);
        await Press(Control, Shift, 0x4D);
        await Ui.Until(() => app.Deck.Maximized is null, "restored", 3);
        await Press(Control, 0x44 /* D */);
        await Ui.Until(() => FavoriteService.Of(app.Services).Store.Count() == 1, "saved", 3);
        await Press(Escape);
        await Click(view.Web!.PointToScreen(new Point(box[0], box[1])));
        var second = WorkspaceManager.Of(app.Services).Store.All()[1].Id;
        await Press(Control, 0x32 /* 2 */);
        await Ui.Until(() => app.Deck.WorkspaceId == second, "second workspace", 3);
    });

    [TestMethod]
    public Task SettingsWindow_WorksWithTheKeyboard() => With(async app =>
    {
        _ = Application.Current.Dispatcher.InvokeAsync(() =>
            new SettingsWindow(app.Services) { Owner = app.Window, Topmost = true }.ShowDialog());
        await Ui.Until(() => Application.Current.Windows.OfType<SettingsWindow>().Any(w => w.IsLoaded), "settings");
        var settings = Application.Current.Windows.OfType<SettingsWindow>().Single();
        await Click(settings.PointToScreen(new Point(400, 20)));
        settings.LightButton.Focus();
        await Press(Tab);
        Assert.IsTrue(settings.CopySwitch.IsKeyboardFocused);
        await Press(Space);
        Assert.IsFalse(Preferences.Of(app.Services).CopiesWords);
        await Press(Space);
        Assert.IsTrue(Preferences.Of(app.Services).CopiesWords);
        await Press(Tab);
        Assert.IsTrue(settings.TraySwitch.IsKeyboardFocused);
        await Press(Space);
        Shots.Screen(settings, "settings-keyboard");
        Assert.IsTrue(Preferences.Of(app.Services).CloseToTray);
        await Press(Space);
        Assert.IsFalse(Preferences.Of(app.Services).CloseToTray);
        await Press(Escape);
        Assert.IsFalse(settings.IsVisible);
    });

    /// <summary>The window with the keyboard, also when it belongs to the browser.</summary>
    private static IntPtr FocusedWindow()
    {
        var info = new ThreadInfo { Size = Marshal.SizeOf<ThreadInfo>() };
        Assert.IsTrue(GetGUIThreadInfo(0, ref info));
        return info.Focus;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadInfo { public int Size, Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, nint w, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadKeyboardLayout(string name, uint flags);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nint extra);
}
