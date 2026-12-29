using System.Runtime.CompilerServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Assistant;
using OmniDeck.App.Columns;
using OmniDeck.App.Shell;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Library;

namespace OmniDeck.App.Assistant
{
    /// <param name="Url">Null for a text from WeChat, which has no address.</param>
    /// <param name="Name">The column, as the user sees it.</param>
    internal sealed record TextOrigin(Uri? Url, string Title, long? AccountId, string Name)
    {
        /// <summary>Null when the page has no address that may be saved.</summary>
        public static TextOrigin? Of(ColumnView column) => Favorite.TryParseUrl(column.CurrentUrl, out var url)
            ? new TextOrigin(url, column.PageTitle, column.Account.Id, column.DisplayTitle)
            : null;
    }

    /// <summary>Puts the assistant into a main window.</summary>
    public sealed class AssistantDock : SideDock<AssistantPanel>
    {
        public AssistantDock(MainWindow window, AppServices services)
            : base(window, new AssistantPanel(window, services), width: 480, "Icon.Assistant", "Assistant.Short")
        {
            Panel.CloseRequested += Toggle;
            AssistantMenu.Of(services).Attach(window.Deck);
        }

        /// <summary>Opens the panel with a text of a page and translates it at once.</summary>
        internal Task TranslateAsync(string text, TextOrigin? origin)
        {
            Show();
            return Panel.TranslateAsync(text, origin);
        }

        /// <summary>Opens the panel and summarises a text that was not read from a column.</summary>
        internal Task SummarizeAsync(string text, string source, string site)
        {
            Show();
            return Panel.SummarizeAsync(text, source, site);
        }
    }

    /// <summary>The entry "translate and explain" in the right-click menu of every page. There is one per <see cref="AppServices"/>.</summary>
    internal sealed class AssistantMenu
    {
        private static readonly ConditionalWeakTable<AppServices, AssistantMenu> All = [];
        private readonly ConditionalWeakTable<DeckView, AssistantMenu> _decks = [];

        private AssistantMenu(AppServices services) => WorkspaceManager.Of(services).DeckCreated += Attach;

        public static AssistantMenu Of(AppServices services) => All.GetValue(services, s => new AssistantMenu(s));

        /// <summary>Calling it again does nothing.</summary>
        public void Attach(DeckView deck)
        {
            if (_decks.TryAdd(deck, this)) deck.PageMenuOpening += AddToPageMenu;
        }

        private static void AddToPageMenu(ColumnView column, CoreWebView2ContextMenuRequestedEventArgs e)
        {
            var core = column.Web!.CoreWebView2;
            if (IsSignInPage(core.Source)) return;
            var target = e.ContextMenuTarget;
            if (target.HasSelection && !string.IsNullOrWhiteSpace(target.SelectionText))
            {
                var text = target.SelectionText;
                Insert("Translate.Selection", () => TranslateAsync(column, text));
            }
            // The words under the mouse are read when the entry is chosen, not before.
            else if (target.Kind == CoreWebView2ContextMenuTargetKind.Page)
            {
                var at = e.Location;
                Insert("Translate.Part", async () => await TranslateAsync(column, await PageText.ReadPartAsync(core, at.X, at.Y)));
            }

            void Insert(string key, Func<Task> act)
            {
                var item = core.Environment.CreateContextMenuItem(Texts.Get(key), null, CoreWebView2ContextMenuItemKind.Command);
                item.CustomItemSelected += (_, _) => column.Dispatcher.BeginInvoke(async () => await act());
                // Below the other entries of this program, above those of the browser.
                string[] own = [Texts.Get("Favorite.SaveLink"), Texts.Get("Page.OpenInNewColumn"), Texts.Get("Favorite.SaveText")];
                var place = e.MenuItems.TakeWhile(i => own.Contains(i.Label)).Count();
                e.MenuItems.Insert(place, item);
                if (place == 0) e.MenuItems.Insert(1, core.Environment.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
            }
        }

        private static Task TranslateAsync(ColumnView column, string text) =>
            Window.GetWindow(column) is MainWindow window ? window.Assistant.TranslateAsync(text, TextOrigin.Of(column)) : Task.CompletedTask;

        /// <summary>Such a page can show an address or a code that is nobody else's business.</summary>
        internal static bool IsSignInPage(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && SignInPages.Contains(uri);
    }
}

namespace OmniDeck.App.Shell
{
    public partial class MainWindow
    {
        internal AssistantDock Assistant { get; private set; } = null!;
    }
}
