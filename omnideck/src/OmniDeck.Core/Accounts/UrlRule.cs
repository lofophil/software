using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace OmniDeck.Core.Accounts;

public enum UrlProblem { None, Empty, NotHttps, HasUserName, Invalid }

/// <summary>Decides which typed addresses may become a column: https only, no embedded user name.</summary>
public static partial class UrlRule
{
    public static bool TryParse(string? text, [NotNullWhen(true)] out Uri? uri) => Check(text, out uri) == UrlProblem.None;

    public static UrlProblem Check(string? text, out Uri? uri)
    {
        uri = null;
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return UrlProblem.Empty;

        var hasScheme = SchemePattern().IsMatch(text);
        if (hasScheme && !text.StartsWith("https:", StringComparison.OrdinalIgnoreCase)) return UrlProblem.NotHttps;
        if (text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\')) return UrlProblem.Invalid;
        if (hasScheme && !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return UrlProblem.Invalid;

        if (!Uri.TryCreate(hasScheme ? text : "https://" + text, UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeHttps || parsed.Host.Length == 0)
            return UrlProblem.Invalid;
        if (parsed.UserInfo.Length > 0) return UrlProblem.HasUserName;
        // A bare word such as "news" is far more likely a typo than a host name.
        if (!hasScheme && !parsed.Host.Contains('.') && !parsed.IsLoopback) return UrlProblem.Invalid;

        uri = parsed;
        return UrlProblem.None;
    }

    // "name:" is a scheme unless a port number follows, as in "example.com:8443".
    [GeneratedRegex(@"^[a-z][a-z0-9+.\-]*:(?!\d{1,5}(?:[/?#]|$))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SchemePattern();
}
