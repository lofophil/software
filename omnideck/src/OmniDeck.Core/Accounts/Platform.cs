namespace OmniDeck.Core.Accounts;

/// <summary>A built-in site. Its tile is a coloured letter, not the platform's trademark.</summary>
/// <param name="Site">Saved in the database, so it must never change.</param>
/// <param name="DisplayName">The international name. The app shows a Chinese one where there is one, see Texts.SiteName.</param>
/// <param name="SignInUrl">The site's own sign-in page. The same as <paramref name="HomeUrl"/> where the start page itself asks to sign in.</param>
/// <param name="Domains">Addresses that belong to the platform, including all their subdomains.</param>
public sealed record Platform(
    string Site, string DisplayName, string HomeUrl, string SignInUrl, string Letter, string Color, params string[] Domains)
{
    public const string CustomColor = "#6B5B2E";

    /// <summary>Public articles of WeChat accounts, found with the search engine Sogou. Nothing there belongs to a WeChat login.</summary>
    public const string WeChatArticles = "wechat_articles";

    /// <summary>The address behind the button "Sign in" on youtube.com. Google sends the user back to YouTube afterwards.</summary>
    private const string YouTubeSignIn = "https://accounts.google.com/ServiceLogin?service=youtube&passive=true&continue="
        + "https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26app%3Ddesktop%26next%3D%252F";

    /// <summary>The sign-in box of qzone.qq.com by itself. On the start page it lies outside a narrow column.</summary>
    private const string QzoneSignIn = "https://xui.ptlogin2.qq.com/cgi-bin/xlogin?daid=5&appid=549000912&style=22&target=self&s_url="
        + "https%3A%2F%2Fqzs.qzone.qq.com%2Fqzone%2Fv5%2Floginsucc.html%3Fpara%3Dizone";

    private const string WeiboSignIn = "https://passport.weibo.com/sso/signin?entry=miniblog&source=miniblog&url=https%3A%2F%2Fweibo.com%2F";

    /// <summary>In the order of the dialog "Add column".</summary>
    public static readonly IReadOnlyList<Platform> All =
    [
        new("x", "X", "https://x.com/", "https://x.com/i/flow/login", "X", "#111111", "x.com", "twitter.com"),
        new("facebook", "Facebook", "https://www.facebook.com/", "https://www.facebook.com/login/", "f", "#1A66D6", "facebook.com", "fb.com"),
        new("instagram", "Instagram", "https://www.instagram.com/", "https://www.instagram.com/accounts/login/", "Ig", "#B8327A", "instagram.com"),
        new("truthsocial", "Truth Social", "https://truthsocial.com/", "https://truthsocial.com/login", "T", "#4A3FB5", "truthsocial.com"),
        new("tiktok", "TikTok", "https://www.tiktok.com/", "https://www.tiktok.com/login", "Tk", "#0B6B6F", "tiktok.com"),
        new("youtube", "YouTube", "https://www.youtube.com/", YouTubeSignIn, "Y", "#C4201C", "youtube.com", "youtu.be"),
        new("wechat", "WeChat", "https://wx.qq.com/", "https://wx.qq.com/", "Wx", "#0B7A42", "wx.qq.com", "wx2.qq.com", "weixin.qq.com", "wechat.com"),
        new(WeChatArticles, "WeChat Articles", ArticleSearch.StartPage, ArticleSearch.StartPage, "Gz", "#4B5F9E", "sogou.com"),
        new("qzone", "Qzone", "https://qzone.qq.com/", QzoneSignIn, "Q", "#8A5A00", "qzone.qq.com", "i.qq.com", "qzone.com"),
        new("weibo", "Weibo", "https://weibo.com/", WeiboSignIn, "Wb", "#B83A12", "weibo.com", "weibo.cn"),
        new("xiaohongshu", "Xiaohongshu", "https://www.xiaohongshu.com/explore", "https://www.xiaohongshu.com/login", "Xh", "#C41E3A", "xiaohongshu.com", "rednote.com", "xhslink.com"),
        new("douyin", "Douyin", "https://www.douyin.com/", "https://www.douyin.com/", "Dy", "#2B2F36", "douyin.com"),
        new("bilibili", "Bilibili", "https://www.bilibili.com/", "https://passport.bilibili.com/login", "B", "#A8326A", "bilibili.com", "b23.tv"),
        new("zhihu", "Zhihu", "https://www.zhihu.com/", "https://www.zhihu.com/signin", "Zh", "#0B5FC0", "zhihu.com"),
        new("threads", "Threads", "https://www.threads.com/", "https://www.threads.com/login", "Th", "#3A3A3A", "threads.com", "threads.net"),
        new("reddit", "Reddit", "https://www.reddit.com/", "https://www.reddit.com/login/", "R", "#B53A00", "reddit.com", "redd.it"),
        new("linkedin", "LinkedIn", "https://www.linkedin.com/", "https://www.linkedin.com/login", "in", "#0A5DAB", "linkedin.com"),
    ];

    /// <summary>What a new installation opens. More at once would only be slow; the others are one click away in "Add column".</summary>
    public static IEnumerable<Platform> OpenedAtFirst => All.Take(5);

    /// <summary>False where everything can be read without an account.</summary>
    public bool HasSignIn => Site != WeChatArticles;

    public static Platform? BySite(string site) => All.FirstOrDefault(p => p.Site == site);

    /// <summary>The key that groups accounts: a platform name, or the domain of a custom address.</summary>
    public static string SiteOf(Uri uri)
    {
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        var platform = All.FirstOrDefault(p => p.Domains.Any(d => IsWithin(host, d)));
        return platform?.Site ?? (host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host);
    }

    public static string DisplayNameOf(string site) => BySite(site)?.DisplayName ?? site;

    /// <summary>Whether a host is the domain itself or a subdomain of it.</summary>
    internal static bool IsWithin(string host, string domain) =>
        host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
}
