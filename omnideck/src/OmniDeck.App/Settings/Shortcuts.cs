using System.Windows.Input;
using OmniDeck.App.Shell;
using OmniDeck.App.Workspaces;

namespace OmniDeck.App.Settings;

public enum ShortcutKind { Workspace, MaximizeColumn, SavePage }

/// <param name="Number">1 to 9 for <see cref="ShortcutKind.Workspace"/>, otherwise 0.</param>
public readonly record struct Shortcut(ShortcutKind Kind, int Number = 0);

/// <summary>The three kinds of shortcuts. The main window sees them even while a web page has the keyboard.</summary>
public static class Shortcuts
{
    public static Shortcut? Find(Key key, ModifierKeys modifiers) => (modifiers, key) switch
    {
        (ModifierKeys.Control, >= Key.D1 and <= Key.D9) => new(ShortcutKind.Workspace, key - Key.D0),
        (ModifierKeys.Control, >= Key.NumPad1 and <= Key.NumPad9) => new(ShortcutKind.Workspace, key - Key.NumPad0),
        (ModifierKeys.Control, Key.D) => new(ShortcutKind.SavePage),
        (ModifierKeys.Control | ModifierKeys.Shift, Key.M) => new(ShortcutKind.MaximizeColumn),
        _ => null,
    };

    /// <summary>Returns false when the key is not a shortcut and belongs to whatever has the keyboard.</summary>
    public static bool Run(AppServices services, MainWindow window, KeyEventArgs e)
    {
        // A Chinese input method can hide the real key.
        var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        if (Find(key, Keyboard.Modifiers) is not { } shortcut) return false;
        if (!e.IsRepeat) Run(services, window, shortcut); // holding the keys down counts once
        return true;
    }

    internal static void Run(AppServices services, MainWindow window, Shortcut shortcut)
    {
        switch (shortcut.Kind)
        {
            case ShortcutKind.Workspace:
                _ = WorkspaceManager.Of(services).ShowNumberAsync(shortcut.Number, window);
                break;
            case ShortcutKind.MaximizeColumn when window.Deck.Current is { } column:
                window.Deck.ToggleMaximize(column);
                break;
            case ShortcutKind.SavePage:
                window.Favorites.SaveCurrentPage();
                break;
        }
    }
}
