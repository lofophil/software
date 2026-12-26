using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OmniDeck.App.Library;
using OmniDeck.App.Shell;

namespace OmniDeck.App.Library
{
    /// <summary>Puts favourites into a main window: a button in the side rail and a panel between the rail and the columns.</summary>
    public sealed class FavoritesDock
    {
        private const double PanelWidth = 420;
        private const double NarrowestPanel = 300;
        private const double RoomForColumns = 336;

        private readonly MainWindow _window;
        private readonly FavoriteService _favorites;
        private readonly Button _button;
        private readonly DockPanel _place;

        public FavoritesDock(MainWindow window, AppServices services)
        {
            _window = window;
            _favorites = FavoriteService.Of(services);
            // The first workspace of the first window can be older than the service.
            _favorites.Attach(window.Deck);

            _place = (DockPanel)window.DeckHost.Parent;
            Panel = new FavoritesPanel(window, _favorites) { Visibility = Visibility.Collapsed };
            Panel.CloseRequested += Toggle;
            DockPanel.SetDock(Panel, Dock.Left);
            _place.Children.Insert(0, Panel);
            _place.SizeChanged += (_, _) => FitPanel();

            _button = RailButton();
            _button.Click += (_, _) => Toggle();
            window.RailBottom.Children.Insert(0, _button);
        }

        public FavoritesPanel Panel { get; }
        public bool IsOpen => Panel.Visibility == Visibility.Visible;

        public void Toggle()
        {
            Panel.Visibility = IsOpen ? Visibility.Collapsed : Visibility.Visible;
            FitPanel();
            if (IsOpen)
            {
                _button.SetResourceReference(Control.BackgroundProperty, "SubtleFillColorSecondaryBrush");
                _button.SetResourceReference(Control.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            }
            else
            {
                _button.Background = Brushes.Transparent;
                _button.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
            }
        }

        /// <summary>Saves the page of the current column. For the shortcut Ctrl+D.</summary>
        public void SaveCurrentPage()
        {
            if (_window.Deck.Current is { } column) _favorites.SavePage(column);
        }

        /// <summary>A small window keeps room for one column.</summary>
        private void FitPanel() => Panel.Width = Math.Clamp(_place.ActualWidth - RoomForColumns, NarrowestPanel, PanelWidth);

        private static Button RailButton()
        {
            var icon = new ContentPresenter { HorizontalAlignment = HorizontalAlignment.Center };
            icon.SetResourceReference(ContentPresenter.ContentProperty, "Icon.Star");
            var text = new TextBlock { FontSize = 12, Margin = new Thickness(0, 5, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            text.SetResourceReference(TextBlock.TextProperty, "Library.Title");
            var button = new Button { Width = 60, Height = 54, Content = new StackPanel { Children = { icon, text } } };
            button.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
            button.SetResourceReference(AutomationProperties.NameProperty, "Library.Title");
            return button;
        }
    }
}

namespace OmniDeck.App.Shell
{
    public partial class MainWindow
    {
        internal FavoritesDock Favorites { get; private set; } = null!;
    }
}
