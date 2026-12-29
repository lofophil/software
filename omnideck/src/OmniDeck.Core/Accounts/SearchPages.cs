namespace OmniDeck.Core.Accounts;

/// <summary>
/// The search page of each platform, as its own search box opens it. The assistant shows these pages in the columns when the user
/// asks for it. WeChat and Qzone are missing on purpose: they have no public search page and show private messages. The public articles
/// of WeChat accounts are a platform of their own, see <see cref="ArticleSearch"/>.
/// </summary>
public static class SearchPages
{
    /// <summary>Longer texts are cut; no platform searches for a whole page of text.</summary>
    public const int LongestWords = 200;

    private static readonly Dictionary<string, string> Addresses = new()
    {
        ["x"] = "https://x.com/search?q=",
        ["facebook"] = "https://www.facebook.com/search/top/?q=",
        ["instagram"] = "https://www.instagram.com/explore/search/keyword/?q=",
        ["truthsocial"] = "https://truthsocial.com/search?q=",
        ["tiktok"] = "https://www.tiktok.com/search?q=",
        ["youtube"] = "https://www.youtube.com/results?search_query=",
        [Platform.WeChatArticles] = "https://www.sogou.com/iweixin?tab=weixin_vertical&query=",
        ["weibo"] = "https://s.weibo.com/weibo?q=",
        ["xiaohongshu"] = "https://www.xiaohongshu.com/search_result?keyword=",
        ["douyin"] = "https://www.douyin.com/search/",
        ["bilibili"] = "https://search.bilibili.com/all?keyword=",
        ["zhihu"] = "https://www.zhihu.com/search?type=content&q=",
        ["threads"] = "https://www.threads.com/search?q=",
        ["reddit"] = "https://www.reddit.com/search/?q=",
        ["linkedin"] = "https://www.linkedin.com/search/results/content/?keywords=",
    };

    private static readonly HashSet<string> Chinese = [Platform.WeChatArticles, "weibo", "xiaohongshu", "douyin", "bilibili", "zhihu"];

    public static bool Has(string site) => Addresses.ContainsKey(site);

    /// <summary>Whether most posts there are in Chinese. Elsewhere Chinese words find little.</summary>
    public static bool IsChinese(string site) => Chinese.Contains(site);

    /// <summary>The words as they go into the address, on one line and not too long.</summary>
    public static string Tidy(string words)
    {
        words = string.Join(' ', words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return words.Length <= LongestWords ? words : words[..(char.IsHighSurrogate(words[LongestWords - 1]) ? LongestWords - 1 : LongestWords)].TrimEnd();
    }

    /// <summary>Null for a site without a known search page, or without words.</summary>
    public static string? For(string site, string words)
    {
        words = Tidy(words);
        return words.Length > 0 && Addresses.TryGetValue(site, out var address) ? address + Uri.EscapeDataString(words) : null;
    }
}
