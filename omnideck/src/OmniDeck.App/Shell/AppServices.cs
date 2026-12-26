using OmniDeck.App.Columns;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.App.Shell;

/// <summary>The objects shared by every window. Created once per run, used on the UI thread.</summary>
public sealed class AppServices : IDisposable
{
    public AppServices(DataPaths paths)
    {
        Paths = paths;
        Log = new AppLog(paths.Logs);
        Db = Database.Open(paths.Database, Log);
        Accounts = new AccountStore(Db);
        Columns = new ColumnStore(Db);
        AccountCleaner = new AccountService(Db, Accounts, paths.WebView2, Log);
        Web = new WebViewHost(paths.WebView2, Log);
    }

    public DataPaths Paths { get; }
    public AppLog Log { get; }
    public Database Db { get; }
    public AccountStore Accounts { get; }
    public ColumnStore Columns { get; }
    public AccountService AccountCleaner { get; }
    public WebViewHost Web { get; }
    public SystemActions System { get; set; } = new();

    /// <summary>Every deck on screen, in any window. Decks add and remove themselves.</summary>
    public List<DeckView> Decks { get; } = [];
    public List<PopupWindow> Popups { get; } = [];

    /// <summary>Raised after an account was created or cleared, its number of columns changed, or the language was switched.</summary>
    public event Action? AccountsChanged;

    public void RaiseAccountsChanged()
    {
        foreach (var deck in Decks) deck.ShowAccounts();
        AccountsChanged?.Invoke();
    }

    private readonly Dictionary<long, Task<ClearResult>> _clearing = [];

    /// <summary>While true, no page of this account may be opened or reloaded: it would use the login data being erased.</summary>
    public bool IsClearing(long accountId) => _clearing.ContainsKey(accountId);

    /// <summary>
    /// Closes every page of the account, erases its login data, then reopens the pages signed out.
    /// A second request for the same account joins the first.
    /// </summary>
    public Task<ClearResult> ClearAccountAsync(long accountId)
    {
        if (!_clearing.TryGetValue(accountId, out var running))
            _clearing.Add(accountId, running = CloseEraseReopenAsync(accountId));
        return running;
    }

    private async Task<ClearResult> CloseEraseReopenAsync(long accountId)
    {
        await Task.Yield(); // the account must be marked before its first page is closed
        try
        {
            foreach (var popup in Popups.Where(p => p.AccountId == accountId).ToList()) await popup.ReleaseAsync();
            foreach (var deck in Decks.ToList()) await deck.ReleaseAccountAsync(accountId);
            return await AccountCleaner.ClearAsync(accountId, Web);
        }
        finally
        {
            _clearing.Remove(accountId);
            foreach (var deck in Decks.ToList()) deck.ReopenAccount(accountId); // also in decks opened meanwhile
            RaiseAccountsChanged();
        }
    }

    public void Dispose() => Db.Dispose();
}
