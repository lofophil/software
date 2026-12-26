namespace OmniDeck.Core.Accounts;

/// <summary>
/// Pages that exist only for signing in. When a site opens one in a new window, it must stay in the app:
/// in the default browser the sign-in would never reach the column.
/// </summary>
public static class SignInPages
{
    private static readonly string[] Domains =
    [
        "accounts.google.com", "accounts.youtube.com", "appleid.apple.com",
        "ptlogin2.qq.com", "graph.qq.com", "open.weixin.qq.com",
        "passport.weibo.com", "passport.weibo.cn", "login.sina.com.cn", "passport.bilibili.com",
    ];

    /// <summary>Sign-in pages on hosts that have ordinary pages too: host and beginning of the path.</summary>
    private static readonly (string Host, string Path)[] Paths =
    [
        ("facebook.com", "/login.php"), ("api.weibo.com", "/oauth2"),
        ("x.com", "/i/jf/onboarding"), ("linkedin.com", "/uas/login"), // where the sites send visitors who are not signed in
        .. Platform.All.Select(p => new Uri(p.SignInUrl)).Where(u => u.AbsolutePath != "/")
            .Select(u => (u.IdnHost, u.AbsolutePath.TrimEnd('/'))),
    ];

    public static bool Contains(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps) return false;
        var host = uri.IdnHost.ToLowerInvariant();
        return Domains.Any(d => Platform.IsWithin(host, d))
               || Paths.Any(p => Platform.IsWithin(host, p.Host) && StartsWith(uri.AbsolutePath, p.Path))
               || (Platform.IsWithin(host, "facebook.com") && uri.AbsolutePath.EndsWith("/dialog/oauth", StringComparison.OrdinalIgnoreCase)); // after a version number
    }

    /// <summary>Whole parts of the path only: "/login" does not stand for "/loginsample".</summary>
    private static bool StartsWith(string path, string start) =>
        path.StartsWith(start, StringComparison.OrdinalIgnoreCase) && (path.Length == start.Length || path[start.Length] == '/');
}
