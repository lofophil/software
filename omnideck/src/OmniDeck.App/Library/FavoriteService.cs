using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Columns;
using OmniDeck.App.Shell;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;
using OmniDeck.Core.Library;
using OmniDeck.Core.WeChat;

namespace OmniDeck.App.Library;

/// <summary>
/// Saving, opening and exporting favourites for all windows. There is one service per <see cref="AppServices"/>.
/// A page is only read when the user clicks: its address and title, or the link or text under the right click.
/// </summary>
public sealed class FavoriteService
{
    private static readonly ConditionalWeakTable<AppServices, FavoriteService> All = [];
    private readonly AppServices _services;
    private readonly ConditionalWeakTable<DeckView, FavoriteService> _decks = [];
    private FavoritePopup? _popup;
    private string _language = Texts.Language;

    private FavoriteService(AppServices services)
    {
        _services = services;
        Store = new FavoriteStore(services.Db);
        Search = new FavoriteSearch(services.Db);
        WorkspaceManager.Of(services).DeckCreated += Attach;
        services.AccountsChanged += () =>
        {
            // Also raised when only accounts change. Then the lists stay as they are, with their focus and place.
            if (_language == Texts.Language) return;
            _language = Texts.Language;
            Changed?.Invoke();
        };
    }

    public static FavoriteService Of(AppServices services) => All.GetValue(services, s => new FavoriteService(s));

    public FavoriteStore Store { get; }
    public FavoriteSearch Search { get; }

    /// <summary>Raised after anything was saved, changed, deleted or restored, or the platforms got the names of another language.</summary>
    public event Action? Changed;

    internal FavoritePopup Popup => _popup ??= new FavoritePopup(this);

    /// <summary>Adds the entries to the right-click menu of the workspace's pages. Calling it again does nothing.</summary>
    internal void Attach(DeckView deck)
    {
        if (_decks.TryAdd(deck, this)) deck.PageMenuOpening += AddToPageMenu;
    }

    // ---- Saving ----

    /// <summary>Saves the page on screen, then offers tags and a note. A page saved before is opened for editing.</summary>
    public void SavePage(ColumnView column)
    {
        if (Favorite.TryParseUrl(column.CurrentUrl, out var url))
            Save(column, url, column.PageTitle, column.Account.Id);
    }

    public void SaveLink(ColumnView column, Uri link, string text) =>
        Save(column, link, text, Platform.SiteOf(link) == column.Account.Site ? column.Account.Id : null);

    public void SaveText(ColumnView column, string text)
    {
        if (Favorite.TryParseUrl(column.CurrentUrl, out var url))
            Save(column, url, column.PageTitle, column.Account.Id, text);
    }

    /// <summary>Saves a text of a page together with a note, without asking for tags. A note written before is kept above it.</summary>
    public void SaveWithNote(Uri url, string title, long? account, string text, string note) =>
        AddNote(Store.Save(url, title, account, text), note);

    /// <summary>The same for a text that comes from no web page.</summary>
    public void SaveWithNote(string site, string title, string text, string note) => AddNote(Store.SaveText(site, title, text), note);

    private void AddNote(Favorite favorite, string note)
    {
        if (!favorite.Note.Contains(note, StringComparison.Ordinal))
            Store.Edit(favorite.Id, favorite.Title, favorite.Tags, favorite.Note.Length == 0 ? note : favorite.Note + "\n\n" + note);
        Changed?.Invoke();
    }

    /// <summary>Saves what the user has copied in another program: a link with its address, anything else as a text. Then offers tags and a note.</summary>
    internal void SaveCopied(CopiedText copied, string site, FrameworkElement anchor) => Save(anchor, () => copied.IsOnlyLink
        ? Store.Save(copied.Links[0], "", null, site: site)
        : Store.SaveText(site, copied.Title, copied.Text));

    private void Save(ColumnView column, Uri url, string title, long? account, string text = "") =>
        Save(column.FavoriteAnchor, () => Store.Save(url, title, account, text));

    private void Save(FrameworkElement anchor, Func<Favorite> save)
    {
        Popup.IsOpen = false; // first store what was typed for the previous one
        var favorite = save();
        Changed?.Invoke();
        Popup.Show(anchor, favorite);
    }

    private void AddToPageMenu(ColumnView column, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var target = e.ContextMenuTarget;
        var environment = column.Web!.CoreWebView2.Environment;
        // "Open in new column" and its separator are there already when the link can become a column.
        var opens = target.HasLinkUri && UrlRule.TryParse(target.LinkUri, out _);
        var next = 0;

        if (target.HasLinkUri && Favorite.TryParseUrl(target.LinkUri, out var link))
        {
            var title = target.HasLinkText ? target.LinkText : "";
            Insert("Favorite.SaveLink", () => SaveLink(column, link, title));
        }
        if (opens) next++;
        if (target.HasSelection && !string.IsNullOrWhiteSpace(target.SelectionText) && Favorite.TryParseUrl(column.CurrentUrl, out _))
        {
            var text = target.SelectionText;
            Insert("Favorite.SaveText", () => SaveText(column, text));
        }
        if (next > 0 && !opens)
            e.MenuItems.Insert(next, environment.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));

        void Insert(string key, Action save)
        {
            var item = environment.CreateContextMenuItem(Texts.Get(key), null, CoreWebView2ContextMenuItemKind.Command);
            // After the browser's event, and so that an error reaches the handler for unexpected errors.
            item.CustomItemSelected += (_, _) => column.Dispatcher.BeginInvoke(save);
            e.MenuItems.Insert(next++, item);
        }
    }

    // ---- Changing ----

    public void Edit(Favorite favorite, string title, string tags, string note) => Change(() => Store.Edit(favorite.Id, title, tags, note));
    public void MoveToTrash(Favorite favorite) => Change(() => Store.MoveToTrash(favorite.Id));
    public void Restore(Favorite favorite) => Change(() => Store.Restore(favorite.Id));
    public void DeleteForever(Favorite favorite) => Change(() => Store.DeleteForever(favorite.Id));
    public void EmptyTrash() => Change(Store.EmptyTrash);

    private void Change(Action change)
    {
        change();
        Changed?.Invoke();
    }

    // ---- Opening and exporting ----

    /// <summary>A column needs an https address; other favourites open in the default browser.</summary>
    public static bool OpensInColumn(Favorite favorite) => UrlRule.TryParse(favorite.Url, out _);

    /// <summary>
    /// Opens a favourite beside the current column with the account it was saved with. When that account is gone,
    /// with the first account of the site, or a new one.
    /// </summary>
    public async Task OpenAsync(Favorite favorite, DeckView deck)
    {
        if (favorite.Url.Length == 0) return; // there is no page
        if (!UrlRule.TryParse(favorite.Url, out var url) || !_services.Web.IsRuntimeInstalled())
        {
            _services.System.OpenExternal(favorite.Url);
            return;
        }
        var site = Platform.SiteOf(url); // a link saved from WeChat names WeChat as its source, wherever it leads
        var account = (favorite.AccountId is { } id ? _services.Accounts.Find(id) : null)
                      ?? _services.Accounts.ForSite(site).FirstOrDefault()
                      ?? _services.Accounts.Create(site, Texts.Get("Default.Account"));
        int? after = deck.Current is { } current ? deck.Views.ToList().IndexOf(current) + 1 : null;
        await deck.AddAsync(account, url, after);
    }

    /// <summary>Exports everything outside the recycle bin.</summary>
    /// <returns>The number of favourites, or null when the file could not be written.</returns>
    public int? Export(string file)
    {
        var favorites = Store.All();
        var accounts = _services.Accounts.All().ToDictionary(a => a.Id, a => a.Name);
        string[] headers =
        [
            Texts.Get("Favorite.Title"), Texts.Get("Csv.Url"), Texts.Get("Csv.Tags"), Texts.Get("Favorite.Note"),
            Texts.Get("Csv.Text"), Texts.Get("Csv.Site"), Texts.Get("Csv.Account"), Texts.Get("Csv.Time"),
        ];
        try
        {
            // The site is a key such as "qzone"; a reader knows the platform by its name.
            FavoriteCsv.Write(file, headers, favorites.ConvertAll(f => f with { Site = Texts.SiteName(f.Site) }), f => f.AccountId is { } id ? accounts.GetValueOrDefault(id, "") : "");
            return favorites.Count;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _services.Log.Write("favorites-export-failed", error: e);
            return null;
        }
    }
}
