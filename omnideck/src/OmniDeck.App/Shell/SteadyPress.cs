using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace OmniDeck.App.Shell;

/// <summary>
/// A button pressed with the mouse stays pressed until the mouse button is released. WPF gives up the press as soon as the button
/// loses the keyboard. That happens when an arrow key is held down, also by a remote desktop on which the key got stuck, and
/// when a page takes the keyboard back. The click was then lost without a sign. Applies to every button of the app.
/// </summary>
internal static class SteadyPress
{
    /// <summary>Replaced by a test, because WPF accepts a press only when the real mouse is there.</summary>
    internal static Func<ButtonBase, bool> IsHeld { get; set; } = HeldByTheMouse;

    internal static bool HeldByTheMouse(ButtonBase button) => button.IsMouseCaptured && Mouse.LeftButton == MouseButtonState.Pressed;

    public static void TurnOn()
    {
        EventManager.RegisterClassHandler(typeof(ButtonBase), Keyboard.PreviewKeyDownEvent, new KeyEventHandler(OnKey));
        EventManager.RegisterClassHandler(typeof(ButtonBase), Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnFocusLost));
    }

    /// <summary>These keys would move the focus or scroll the button away. The shortcuts of the window come first and still work.</summary>
    private static void OnKey(object sender, KeyEventArgs e)
    {
        var moves = e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Tab or Key.Home or Key.End or Key.PageUp or Key.PageDown;
        if (moves && IsHeld((ButtonBase)sender)) e.Handled = true;
    }

    /// <summary>Runs before the handler of WPF that gives up the press, and which leaves handled events alone.</summary>
    private static void OnFocusLost(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (IsHeld((ButtonBase)sender)) e.Handled = true;
    }
}
