using OmniDeck.App.Shell;
using OmniDeck.App.WeChat;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.App.Columns;

/// <param name="Site">Empty for "custom address".</param>
/// <param name="Url">For another page of the platform than its start page.</param>
public sealed record SiteChoice(string Site, string Name, string? Url = null)
{
    /// <summary>A screen reader reads this for the entry in the list.</summary>
    public override string ToString() => Name;
}

/// <summary>State and rules of the "Add column" dialog.</summary>
public sealed class AddColumnModel : ObservableObject
{
    private readonly AccountStore _accounts;
    private readonly Func<string, string> _text;
    private SiteChoice _choice;
    private string _customUrl = "";
    private string _newName = "";
    private string _suggestedName = "";
    private bool _useNew;
    private bool _signInFirst = true;
    private bool _usesDock = true;
    private string? _site;
    private Uri? _url;
    private Account? _selectedAccount;

    /// <param name="text">Looks up an interface text by key.</param>
    /// <param name="siteName">Looks up the name of a platform. Without it the international names are used.</param>
    public AddColumnModel(AccountStore accounts, Func<string, string> text, Func<string, string>? siteName = null)
    {
        _accounts = accounts;
        _text = text;
        Choices =
        [
            .. Platform.All.SelectMany(p => PagesOf(p, (siteName ?? Platform.DisplayNameOf)(p.Site))),
            new SiteChoice("", text("Add.Custom")),
        ];
        _choice = Choices[0];
        Evaluate();
    }

    public IReadOnlyList<SiteChoice> Choices { get; }

    private IEnumerable<SiteChoice> PagesOf(Platform platform, string name)
    {
        yield return new SiteChoice(platform.Site, name);
        if (platform.Site == WeChatTools.Site) yield return new SiteChoice(platform.Site, _text("WeChat.FileHelper"), WeChatPages.FileHelper);
    }

    public SiteChoice Choice
    {
        get => _choice;
        set
        {
            if (value is null || !Set(ref _choice, value)) return;
            Raise(nameof(IsCustom));
            Raise(nameof(CanSignInFirst));
            Raise(nameof(UrlText));
            Raise(nameof(CanDock));
            Raise(nameof(IsFileHelper));
            ShowDocks();
            Evaluate();
        }
    }

    public bool IsCustom => Choice.Site.Length == 0;

    /// <summary>WeChat can also be used with the program that is running on this computer.</summary>
    public bool CanDock => Choice is { Site: WeChatTools.Site, Url: null };

    public bool IsFileHelper => Choice.Url == WeChatPages.FileHelper;

    /// <summary>No column is added; WeChat gets its place at the side of the window.</summary>
    public bool Docks
    {
        get => CanDock && _usesDock;
        set
        {
            if (Set(ref _usesDock, value)) ShowDocks();
        }
    }

    public bool AddsColumn
    {
        get => !Docks;
        set => Docks = !value;
    }

    private void ShowDocks()
    {
        Raise(nameof(Docks));
        Raise(nameof(AddsColumn));
        Raise(nameof(CanAdd));
    }

    public string UrlText
    {
        get => IsCustom ? _customUrl : Choice.Url ?? Platform.BySite(Choice.Site)!.HomeUrl;
        set
        {
            if (IsCustom && Set(ref _customUrl, value)) Evaluate();
        }
    }

    public string UrlError { get; private set; } = "";
    public IReadOnlyList<Account> SiteAccounts { get; private set; } = [];
    public bool HasAccounts => SiteAccounts.Count > 0;

    public Account? SelectedAccount
    {
        get => _selectedAccount;
        set
        {
            if (Set(ref _selectedAccount, value)) Raise(nameof(CanAdd));
        }
    }

    public bool UseNew
    {
        get => _useNew;
        set
        {
            if (!Set(ref _useNew, value)) return;
            Raise(nameof(UseExisting));
            Raise(nameof(CanSignInFirst));
            CheckName();
        }
    }

    public bool UseExisting
    {
        get => !UseNew;
        set => UseNew = !value;
    }

    /// <summary>A new account is not signed in yet, so its sign-in page is offered. For a custom address none is known, and some platforms have none.</summary>
    public bool CanSignInFirst => UseNew && Choice.Url is null && Platform.BySite(Choice.Site) is { HasSignIn: true };

    public bool SignInFirst
    {
        get => _signInFirst;
        set => Set(ref _signInFirst, value);
    }

    public bool OpensSignIn => CanSignInFirst && SignInFirst;

    public string NewName
    {
        get => _newName;
        set
        {
            if (Set(ref _newName, value)) CheckName();
        }
    }

    public string NameError { get; private set; } = "";

    public bool CanAdd => Docks || (_url is not null && (UseNew ? NameError.Length == 0 : SelectedAccount is not null));

    /// <summary>Creates the account when a new one was asked for. Call only while <see cref="CanAdd"/> is true and <see cref="Docks"/> is not.</summary>
    public (Account Account, Uri Url) Commit()
    {
        if (!CanAdd || Docks) throw new InvalidOperationException("The dialog is not complete");
        return (UseNew ? _accounts.Create(_site!, NewName) : SelectedAccount!, _url!);
    }

    private void Evaluate()
    {
        var problem = UrlRule.Check(UrlText, out _url);
        UrlError = problem switch
        {
            UrlProblem.NotHttps => _text("Add.UrlNotHttps"),
            UrlProblem.HasUserName => _text("Add.UrlHasUserName"),
            UrlProblem.Invalid => _text("Add.UrlInvalid"),
            _ => "",
        };
        Raise(nameof(UrlError));

        var site = _url is null ? null : Platform.SiteOf(_url);
        if (site != _site || site is null) ShowSite(site);
        CheckName();
    }

    private void ShowSite(string? site)
    {
        _site = site;
        SiteAccounts = site is null ? [] : _accounts.ForSite(site);
        Raise(nameof(SiteAccounts));
        Raise(nameof(HasAccounts));
        SelectedAccount = SiteAccounts.FirstOrDefault();
        UseNew = !HasAccounts;

        // Follow the site, but never overwrite a name the user typed.
        var suggestion = _accounts.SuggestName(site ?? "", _text("Default.NewAccount"));
        if (NewName.Length == 0 || NewName == _suggestedName) NewName = suggestion;
        _suggestedName = suggestion;
    }

    private void CheckName()
    {
        var name = NewName.Trim();
        NameError = !UseNew ? ""
            : name.Length == 0 ? _text("Add.NameEmpty")
            : _site is not null && _accounts.NameExists(_site, name) ? _text("Add.NameUsed")
            : "";
        Raise(nameof(NameError));
        Raise(nameof(CanAdd));
    }
}
