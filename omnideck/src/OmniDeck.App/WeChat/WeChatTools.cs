using System.Windows.Controls;
using OmniDeck.App.Assistant;
using OmniDeck.App.Library;
using OmniDeck.App.Shell;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Assistant;
using OmniDeck.Core.Library;
using OmniDeck.Core.WeChat;

namespace OmniDeck.App.WeChat;

/// <summary>
/// The buttons above WeChat. The user copies something in WeChat and presses one of them. Only then the clipboard is read, once.
/// Before a text goes to a company, the user sees the text and the company and has to agree. Texts never get into the log.
/// </summary>
internal sealed class WeChatTools
{
    public const string Site = "wechat";

    private readonly MainWindow _window;
    private readonly AppServices _services;
    private readonly WeChatPanel _panel;
    private bool _isBusy;

    public WeChatTools(MainWindow window, AppServices services, WeChatPanel panel)
    {
        (_window, _services, _panel) = (window, services, panel);
        On(panel.TranslateButton, TranslateAsync);
        On(panel.SummarizeButton, SummarizeAsync);
        On(panel.SaveButton, Save);
        On(panel.TrendsButton, AddToTrendsAsync);
        On(panel.OpenButton, OpenAsync);
    }

    /// <summary>Asks the user. Tests replace it, because a dialog waits for an answer.</summary>
    internal Func<SendWindow, bool> Ask { get; set; } = dialog => dialog.ShowDialog() == true;

    private void On(Button button, Func<CopiedText, Task> act) => button.Click += async (_, _) => await RunAsync(act);

    internal async Task RunAsync(Func<CopiedText, Task> act)
    {
        if (_isBusy) return;
        _isBusy = true;
        CopiedText? copied;
        try
        {
            copied = CopiedText.Of(await _services.System.ReadTextAsync());
        }
        finally
        {
            _isBusy = false;
        }
        if (copied is null) _panel.ShowHint(() => Texts.Get("WeChat.NothingCopied"), isProblem: true);
        else
        {
            _panel.ShowHint(null);
            await act(copied);
        }
    }

    /// <returns>What the user wants to send, or null when nothing may be sent.</returns>
    private SendWindow? Agree(string purpose, CopiedText copied, int longest, IReadOnlyList<string>? others = null)
    {
        var dialog = new SendWindow(_window, purpose, copied.Text, longest, others ?? []);
        return Ask(dialog) && dialog is { Connection: not null, FinalText.Length: > 0 } ? dialog : null;
    }

    private static string SourceName => Texts.Format("WeChat.Source", $"{DateTime.Now:HH:mm}");

    internal Task TranslateAsync(CopiedText copied)
    {
        if (Agree("WeChat.Send.Translate", copied, PageText.LongestPart) is not { } agreed) return Task.CompletedTask;
        var title = CopiedText.Of(agreed.FinalText)!.Title;
        return _window.Assistant.TranslateAsync(agreed.FinalText, new TextOrigin(null, title, null, SourceName));
    }

    internal Task SummarizeAsync(CopiedText copied) => Agree("WeChat.Send.Summarize", copied, PageText.LongestPage) is { } agreed
        ? _window.Assistant.SummarizeAsync(agreed.FinalText, SourceName, Site)
        : Task.CompletedTask;

    /// <summary>The text becomes one more source of the diagrams on screen, or the first one.</summary>
    internal Task AddToTrendsAsync(CopiedText copied)
    {
        var trends = _window.Trends;
        if (Agree("WeChat.Send.Trends", copied, PageText.LongestPage, trends.Panel.SourceNames) is not { } agreed) return Task.CompletedTask;
        trends.Show();
        return trends.Panel.AddAsync(agreed.Connection!.Provider, Texts.Get("WeChat.TrendsOf"), new Finding(Site, SourceName, "", agreed.FinalText));
    }

    internal Task Save(CopiedText copied)
    {
        if (copied.IsOnlyLink && !Favorite.TryParseUrl(copied.Links[0].AbsoluteUri, out _))
            _panel.ShowHint(() => Texts.Get("WeChat.CannotSaveLink"), isProblem: true);
        else FavoriteService.Of(_services).SaveCopied(copied, Site, _panel.SaveButton);
        return Task.CompletedTask;
    }

    /// <summary>In an ordinary column, where the page can be summarised, translated and saved like any other.</summary>
    internal async Task OpenAsync(CopiedText copied)
    {
        if (copied.Links.Count == 0)
        {
            _panel.ShowHint(() => Texts.Get("WeChat.NoLink"), isProblem: true);
            return;
        }
        var url = copied.Links[0];
        if (!_services.Web.IsRuntimeInstalled())
        {
            _services.System.OpenExternal(url.AbsoluteUri);
            return;
        }
        var count = copied.Links.Count;
        _panel.ShowHint(count == 1 ? () => Texts.Get("WeChat.LinkOpened") : () => Texts.Format("WeChat.FirstLinkOpened", count));
        var site = Platform.SiteOf(url);
        var account = _services.Accounts.ForSite(site).FirstOrDefault() ?? _services.Accounts.Create(site, Texts.Get("Default.Account"));
        var deck = _window.Deck;
        await deck.AddAsync(account, url, deck.Current is { } current ? deck.Views.ToList().IndexOf(current) + 1 : null);
    }
}
