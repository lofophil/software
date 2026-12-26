using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OmniDeck.App.Columns;
using OmniDeck.Core.Library;

namespace OmniDeck.App.Library;

/// <summary>The star of a column. It is filled while the page on screen is a favourite, and off on sign-in pages.</summary>
public sealed class FavoriteButton : Button
{
    private readonly FavoriteService _favorites;
    private readonly ColumnView _column;
    private readonly Path _star = new() { Width = 16, Height = 16, StrokeThickness = 1.3, StrokeLineJoin = PenLineJoin.Round };
    private bool _allowed = true;

    public FavoriteButton(FavoriteService favorites, ColumnView column)
    {
        _favorites = favorites;
        _column = column;
        SetResourceReference(StyleProperty, "IconButton");
        _star.SetResourceReference(Path.DataProperty, "Icon.Star");
        Content = _star;
        ToolTipService.SetShowOnDisabled(this, true); // says why a page cannot be saved
        ShowState();

        Click += (_, _) => _favorites.SavePage(_column);
        // The service lives longer than a column. A column that moves to another window is loaded again.
        Loaded += (_, _) =>
        {
            _favorites.Changed -= Refresh;
            _favorites.Changed += Refresh;
            Refresh();
        };
        Unloaded += (_, _) => _favorites.Changed -= Refresh;
    }

    public bool IsSaved { get; private set; }

    /// <summary>Call after the page or the favourites have changed.</summary>
    public void Refresh()
    {
        var allowed = Favorite.TryParseUrl(_column.CurrentUrl, out _);
        var saved = allowed && _favorites.Store.FindPage(_column.CurrentUrl) is not null;
        if (saved == IsSaved && allowed == _allowed) return;
        IsSaved = saved;
        IsEnabled = _allowed = allowed;
        ShowState();
    }

    private void ShowState()
    {
        if (IsSaved)
        {
            _star.SetResourceReference(Shape.StrokeProperty, "AccentFillColorDefaultBrush");
            _star.SetResourceReference(Shape.FillProperty, "AccentFillColorDefaultBrush");
        }
        else
        {
            _star.SetResourceReference(Shape.StrokeProperty, "TextFillColorPrimaryBrush");
            _star.Fill = Brushes.Transparent;
        }
        var text = !_allowed ? "Favorite.CannotSave" : IsSaved ? "Favorite.IsSaved" : "Favorite.SavePage";
        SetResourceReference(ToolTipProperty, text);
        SetResourceReference(AutomationProperties.NameProperty, text);
    }
}
