namespace OmniDeck.Core.Accounts;

/// <summary>A built-in site. Its tile is a coloured letter, not the platform's trademark.</summary>
public sealed record Platform(string Site, string DisplayName, string HomeUrl, string Letter, string Color, params string[] Domains)
{
    public const string CustomColor = "#6B5B2E";

    public static readonly IReadOnlyList<Platform> All =
    [
        new("x", "X", "https://x.com/", "X", "#111111", "x.com", "twitter.com"),
        new("facebook", "Facebook", "https://www.facebook.com/", "f", "#1A66D6", "facebook.com", "fb.com"),
        new("instagram", "Instagram", "https://www.instagram.com/", "Ig", "#B8327A", "instagram.com"),
        new("truthsocial", "Truth Social", "https://truthsocial.com/", "T", "#4A3FB5", "truthsocial.com"),
        new("tiktok", "TikTok", "https://www.tiktok.com/", "Tk", "#0B6B6F", "tiktok.com"),
    ];

    public static Platform? BySite(string site) => All.FirstOrDefault(p => p.Site == site);

    /// <summary>The key that groups accounts: a platform name, or the domain of a custom address.</summary>
    public static string SiteOf(Uri uri)
    {
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        var platform = All.FirstOrDefault(p => p.Domains.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal)));
        return platform?.Site ?? (host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host);
    }

    public static string DisplayNameOf(string site) => BySite(site)?.DisplayName ?? site;
}
