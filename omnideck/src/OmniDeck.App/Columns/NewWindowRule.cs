using OmniDeck.Core.Accounts;

namespace OmniDeck.App.Columns;

public enum NewWindowAction { Popup, External, Ignore }

/// <summary>What happens when a page asks for a new window.</summary>
public static class NewWindowRule
{
    /// <summary>Stops a page from flooding the screen.</summary>
    public const int MaxPopupsPerColumn = 4;

    /// <param name="userInitiated">False when the page acts on its own, without a click. Then nothing opens at all.</param>
    /// <param name="hasSizeOrPosition">Most login windows ask for a size; ordinary links do not.</param>
    public static NewWindowAction Decide(string uri, bool hasSizeOrPosition, bool userInitiated, int openPopups)
    {
        if (!userInitiated) return NewWindowAction.Ignore;
        var isWeb = Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
                    && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp);
        if (hasSizeOrPosition || (isWeb && SignInPages.Contains(parsed!)))
        {
            // Login scripts often open an empty window first and send it to the sign-in page afterwards.
            var allowed = isWeb || uri is "" or "about:blank";
            return allowed && openPopups < MaxPopupsPerColumn ? NewWindowAction.Popup : NewWindowAction.Ignore;
        }
        return isWeb ? NewWindowAction.External : NewWindowAction.Ignore;
    }
}
