using OmniDeck.Core.Accounts;

namespace OmniDeck.App.Columns;

public enum NewWindowAction
{
    Popup,
    External,
    Ignore,

    /// <summary>In a new column beside the one that asks.</summary>
    Column,

    /// <summary>In the column that asks, in place of its page.</summary>
    Here,
}

/// <summary>What happens when a page asks for a new window.</summary>
public static class NewWindowRule
{
    /// <summary>Stops a page from flooding the screen.</summary>
    public const int MaxPopupsPerColumn = 4;

    /// <param name="userInitiated">False when the page acts on its own, without a click. Then nothing opens at all.</param>
    /// <param name="hasSizeOrPosition">Most login windows ask for a size; ordinary links do not.</param>
    /// <param name="site">Of the column that asks. An article found there can be read, translated and saved only in a column.</param>
    public static NewWindowAction Decide(string uri, bool hasSizeOrPosition, bool userInitiated, int openPopups, string site = "")
    {
        if (!userInitiated) return NewWindowAction.Ignore;
        var isWeb = Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
                    && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp);
        if (isWeb && site == Platform.WeChatArticles)
        {
            if (ArticleSearch.IsArticle(parsed!)) return NewWindowAction.Column;
            if (ArticleSearch.IsSearchEngine(parsed!)) return NewWindowAction.Here; // for example its part for WeChat
        }
        if (hasSizeOrPosition || (isWeb && SignInPages.Contains(parsed!)))
        {
            // Login scripts often open an empty window first and send it to the sign-in page afterwards.
            var allowed = isWeb || uri is "" or "about:blank";
            return allowed && openPopups < MaxPopupsPerColumn ? NewWindowAction.Popup : NewWindowAction.Ignore;
        }
        return isWeb ? NewWindowAction.External : NewWindowAction.Ignore;
    }

    /// <summary>Columns open only encrypted addresses. Sogou and WeChat have them, also where a link still says http.</summary>
    internal static Uri Secure(string url) => new Uri(url) is { Scheme: "http", IsDefaultPort: true } plain
        ? new UriBuilder(plain) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri
        : new Uri(url);
}
