using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Columns;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.App.Layouts;

/// <summary>The three layout buttons in the title bar. They act on the deck shown in the window.</summary>
public partial class LayoutBar : UserControl
{
    private DeckView? _deck;

    public LayoutBar() => InitializeComponent();

    public DeckView? Deck
    {
        get => _deck;
        set
        {
            if (_deck is not null) _deck.LayoutChanged -= Show;
            _deck = value;
            if (_deck is not null) _deck.LayoutChanged += Show;
            Show();
        }
    }

    private void Show()
    {
        ColumnsButton.IsChecked = _deck?.Layout == LayoutKind.Columns;
        MainButton.IsChecked = _deck?.Layout == LayoutKind.Main;
        GridButton.IsChecked = _deck?.Layout == LayoutKind.Grid;
    }

    // Checked instead of Click: a screen reader selects a button without clicking it.
    // Show() raises it too, but then the deck already has that layout and nothing happens.
    private void OnColumns(object sender, RoutedEventArgs e) => _deck?.SetLayout(LayoutKind.Columns);
    private void OnMain(object sender, RoutedEventArgs e) => _deck?.SetLayout(LayoutKind.Main);
    private void OnGrid(object sender, RoutedEventArgs e) => _deck?.SetLayout(LayoutKind.Grid);
}
