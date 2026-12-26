using OmniDeck.App.Library;
using OmniDeck.App.Shell;

namespace OmniDeck.App.Library
{
    /// <summary>Puts favourites into a main window.</summary>
    public sealed class FavoritesDock : SideDock<FavoritesPanel>
    {
        private readonly MainWindow _window;
        private readonly FavoriteService _favorites;

        public FavoritesDock(MainWindow window, AppServices services)
            : base(window, new FavoritesPanel(window, FavoriteService.Of(services)), width: 420, "Icon.Star", "Library.Title")
        {
            (_window, _favorites) = (window, FavoriteService.Of(services));
            Panel.CloseRequested += Toggle;
            // The first workspace of the first window can be older than the service.
            _favorites.Attach(window.Deck);
        }

        /// <summary>Saves the page of the current column. For the shortcut Ctrl+D.</summary>
        public void SaveCurrentPage()
        {
            if (_window.Deck.Current is { } column) _favorites.SavePage(column);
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
