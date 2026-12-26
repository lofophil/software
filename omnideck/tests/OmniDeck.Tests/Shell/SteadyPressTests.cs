using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Workspaces;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Shell;

/// <summary>
/// A pressed button stays pressed when a key or a page would take the keyboard away, see Shell/SteadyPress.cs. WPF accepts a press of
/// the mouse only when the real mouse is over the window, so here Space presses the buttons and the test says that the mouse holds them.
/// HoldInputTests does the same with the real mouse.
/// </summary>
[TestClass]
public sealed class SteadyPressTests
{
    private static Task With(Func<TestApp, Task> test) => Ui.Run(async () =>
    {
        var app = await TestApp.StartAsync(Surfaces.Seed());
        try
        {
            await test(app);
        }
        finally
        {
            SteadyPress.IsHeld = SteadyPress.HeldByTheMouse;
            Application.Current.Windows.OfType<SettingsWindow>().SingleOrDefault()?.Close();
            await app.CloseAsync();
        }
    });

    [TestMethod]
    [DataRow(Key.Left)]
    [DataRow(Key.Right)]
    [DataRow(Key.Up)]
    [DataRow(Key.Down)]
    [DataRow(Key.Tab)]
    public Task Press_SurvivesAKeyThatMovesTheFocus(Key key) => With(app => EachKindOfButton(app, button =>
    {
        for (var i = 0; i < 3; i++) Send(button, key, down: true);
        Assert.IsTrue(button.IsKeyboardFocused, "the button keeps the keyboard");
    }));

    /// <summary>For example a page that takes the keyboard back some moments after its menu has closed.</summary>
    [TestMethod]
    public Task Press_SurvivesTheFocusGoingElsewhere() => With(app => EachKindOfButton(app, button =>
    {
        Keyboard.ClearFocus();
        Assert.IsFalse(button.IsKeyboardFocused);
    }));

    [TestMethod]
    public Task Keys_StillWorkWhenNothingIsHeld() => With(app =>
    {
        var view = app.Deck.Views[0];
        var (sound, refresh) = ((Button)view.FindName("SoundButton"), (Button)view.FindName("RefreshButton"));
        var clicks = 0;
        sound.Click += (_, _) => clicks++;
        sound.Focus();
        Send(sound, Key.Space, down: true);
        Send(sound, Key.Space, down: false);
        Assert.AreEqual(1, clicks, "Space presses the button");
        Send(sound, Key.Left, down: true);
        Assert.IsTrue(refresh.IsKeyboardFocused, "an arrow key goes to the next button");
        return Task.CompletedTask;
    });

    /// <summary>In the control bar, the rail and the title bar, then in a window above the main window.</summary>
    private static async Task EachKindOfButton(TestApp app, Action<ButtonBase> whilePressed)
    {
        var view = app.Deck.Views[1];
        var settings = new SettingsWindow(app.Services) { Owner = app.Window, ShowActivated = false };
        settings.Show();
        await Ui.Until(() => settings.TraySwitch.IsVisible, "settings");
        ButtonBase[] buttons =
        [
            (Button)view.FindName("RefreshButton"),
            (Button)view.FindName("SoundButton"),
            Ui.Find<Button>(Ui.Find<WorkspaceRail>(app.Window).Single()).First(b => b.DataContext is RailItem),
            Ui.Find<RadioButton>(app.Window).First(b => b.Name == "MainButton"),
            settings.TraySwitch,
            settings.DarkButton,
        ];
        foreach (var button in buttons)
        {
            var name = $"{button.GetType().Name} {button.Name}";
            button.Focus();
            Send(button, Key.Space, down: true);
            Assert.IsTrue(button.IsPressed, name + " is pressed");
            SteadyPress.IsHeld = b => b == button;
            whilePressed(button);
            Assert.IsTrue(button.IsPressed, name + " is still pressed");
            SteadyPress.IsHeld = SteadyPress.HeldByTheMouse;
            button.ReleaseMouseCapture();
        }
    }

    private static void Send(Visual target, Key key, bool down) => InputManager.Current.ProcessInput(
        new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target), 0, key)
        {
            RoutedEvent = down ? Keyboard.PreviewKeyDownEvent : Keyboard.PreviewKeyUpEvent,
        });
}
