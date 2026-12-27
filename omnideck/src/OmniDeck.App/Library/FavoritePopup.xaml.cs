using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using OmniDeck.Core.Library;

namespace OmniDeck.App.Library;

/// <summary>
/// Tags and note for something just saved. It is saved already; closing this in any way except Esc also saves what was typed.
/// </summary>
public partial class FavoritePopup : Popup
{
    private readonly FavoriteService _favorites;
    // The browser takes the keyboard back some moments after its menu has closed. Without this, a tag typed
    // after "save this link" would go into the page, where single keys can be shortcuts.
    private const int SettleTicks = 12;
    private readonly DispatcherTimer _settle = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(50) };
    private int _settling;
    private Favorite? _favorite;
    private Window? _window;

    public FavoritePopup(FavoriteService favorites)
    {
        InitializeComponent();
        _favorites = favorites;
        _settle.Tick += (_, _) => Settle();
        // The Closed event comes too late: by then the next favourite may be shown, or the database closed.
        DependencyPropertyDescriptor.FromProperty(IsOpenProperty, typeof(Popup)).AddValueChanged(this, (_, _) =>
        {
            if (!IsOpen) Finish();
        });
    }

    public void Show(FrameworkElement anchor, Favorite favorite)
    {
        IsOpen = false;
        _favorite = favorite;
        TitleText.Text = favorite.Text.Length > 0 ? favorite.Text.ReplaceLineEndings(" ") : favorite.Title;
        TagsBox.Text = favorite.Tags;
        NoteBox.Text = favorite.Note;
        _window = Window.GetWindow(anchor);
        // Ctrl+D also saves a column that is scrolled away or cut off. Below its star this would open outside the window.
        var inSight = _window?.Content is not FrameworkElement content || IsInSight(anchor, content);
        PlacementTarget = inSight ? anchor : (FrameworkElement)_window!.Content;
        Placement = inSight ? PlacementMode.Bottom : PlacementMode.Center;
        if (_window is not null) _window.Closing += OnWindowClosing;
        IsOpen = true;
        _settling = SettleTicks;
        _settle.Start();
        Dispatcher.InvokeAsync(TakeKeyboard, DispatcherPriority.Input);
    }

    private static bool IsInSight(FrameworkElement anchor, FrameworkElement content) => anchor.IsVisible
        && new Rect(content.RenderSize).Contains(anchor.TransformToAncestor(content).TransformBounds(new Rect(anchor.RenderSize)));

    /// <summary>The user went back to a page, so this closes. Right after opening it is only the page menu giving the focus back.</summary>
    internal void PageGotFocus()
    {
        if (_settling == 0) IsOpen = false;
    }

    private void Settle()
    {
        TakeKeyboard();
        if (--_settling <= 0) _settle.Stop();
    }

    private void TakeKeyboard()
    {
        if (!IsOpen || PresentationSource.FromVisual(Child) is not HwndSource here) return;
        // WPF does not notice that a page, a window of another process, has the keyboard. Windows knows.
        var focus = GetFocus();
        if (focus == IntPtr.Zero || HwndSource.FromHwnd(focus) is null) SetFocus(here.Handle);
        if (Child.IsKeyboardFocusWithin) return;
        Keyboard.Focus(TagsBox);
        TagsBox.CaretIndex = TagsBox.Text.Length;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);

    private void Finish()
    {
        _settle.Stop();
        _settling = 0;
        if (_window is not null) _window.Closing -= OnWindowClosing;
        _window = null;
        var favorite = _favorite;
        _favorite = null;
        if (favorite is null || (TagsBox.Text == favorite.Tags && NoteBox.Text == favorite.Note)) return;
        _favorites.Edit(favorite, favorite.Title, TagsBox.Text, NoteBox.Text);
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e) => IsOpen = false;

    private void OnDone(object sender, RoutedEventArgs e) => IsOpen = false;

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (_favorite is { } favorite) _favorites.MoveToTrash(favorite);
        IsOpen = false;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        // Enter that confirms Chinese input arrives as ImeProcessed and does not get here.
        if (e.Key is not (Key.Escape or Key.Enter) || (e.Key == Key.Enter && e.OriginalSource is ButtonBase)) return;
        e.Handled = true;
        if (e.Key == Key.Escape) _favorite = null;
        IsOpen = false;
    }
}
