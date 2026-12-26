using System.Windows;
using Microsoft.Web.WebView2.Wpf;
using OmniDeck.App.Library;

namespace OmniDeck.App.Columns;

/// <summary>The star in the control bar.</summary>
public partial class ColumnView
{
    private FavoriteButton? _star;

    /// <summary>Where the window for tags and note appears.</summary>
    internal FrameworkElement FavoriteAnchor => _star ?? (FrameworkElement)this;

    /// <summary>Title of the page on screen, or nothing while no page is open.</summary>
    internal string PageTitle => Web?.CoreWebView2 is { } core && core.Source == CurrentUrl ? core.DocumentTitle : "";

    /// <summary>Called once, when the column is made.</summary>
    private void AddFavoriteButton() => HeaderExtras.Children.Add(_star = new FavoriteButton(FavoriteService.Of(_services), this));

    /// <summary>Called for each page this column opens.</summary>
    private void WatchFavorites(WebView2 web)
    {
        web.CoreWebView2.SourceChanged += (_, _) => _star?.Refresh();
        // A page is a window of another process, so a popup does not notice clicks on it by itself.
        web.GotFocus += (_, _) => FavoriteService.Of(_services).Popup.PageGotFocus();
        _star?.Refresh();
    }
}
