using OmniDeck.App.Shell;
using OmniDeck.App.WeChat;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.App.Columns;

/// <summary>What a column is called, in its own title and wherever else it is listed.</summary>
internal static class ColumnNames
{
    public static string Of(Account account, string homeUrl) => $"{PageOf(account.Site, homeUrl)} · {account.Name}";

    /// <summary>Some platforms have pages that are something else than the platform itself.</summary>
    private static string PageOf(string site, string homeUrl) =>
        WeChatPages.IsFileHelper(homeUrl) ? Texts.Get("WeChat.FileHelper")
        : site == Platform.WeChatArticles && !ArticleSearch.IsSearchColumn(site, homeUrl) ? Texts.Get("Site.wechat_articles.One")
        : Texts.SiteName(site);
}
