using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OmniDeck.Core.Accounts;

/// <summary>What the column for articles of WeChat accounts shows.</summary>
public enum ArticlePage
{
    /// <summary>A list of articles. Only this is a success.</summary>
    Results,

    /// <summary>The search engine says that it has found nothing.</summary>
    None,

    /// <summary>The search engine wants to know whether a person is asking. Only the user can answer that.</summary>
    Captcha,

    /// <summary>The page has arrived, but there is neither a list nor a message on it.</summary>
    Blank,

    /// <summary>Something else, for example the start page or the search for ordinary web pages.</summary>
    Other,
}

/// <summary>One article of a list. What the page does not say is empty.</summary>
/// <param name="Account">The WeChat account that has published it.</param>
/// <param name="Date">As it is written on the page, for example "3 hours ago".</param>
public sealed record FoundArticle(string Title, string Account, string Date, string Abstract);

/// <summary>
/// The search for public articles of WeChat accounts with Sogou. When its address is opened directly, Sogou often asks for a check or
/// shows nothing. Then the user searches by hand; nothing here tries to get around that.
/// </summary>
public static partial class ArticleSearch
{
    public const string StartPage = "https://www.sogou.com/";

    /// <summary>What Sogou calls the part with the articles. It has no other languages.</summary>
    public const string TabName = "微信";

    /// <summary>More than one page of a list has.</summary>
    private const int MostArticles = 40;

    /// <summary>Names of accounts are shorter.</summary>
    private const int LongestAccount = 40;

    /// <summary>A page that asks for a check has less text than this.</summary>
    private const int LongestCheck = 2000;

    private static readonly string[] CaptchaWords =
    [
        "此验证码用于确认", "请输入验证码", "需要您协助验证", // Sogou, seen in December 2026
        "完成验证后即可继续访问", // the articles themselves
    ];

    private static readonly string[] NothingWords =
    [
        "没有找到", "未找到", "没找到", "找不到", "无相关", "没有相关", "暂无相关", "暂无结果", "暂无搜索结果", "无搜索结果", "没有搜索结果",
    ];

    private static bool IsSogou(Uri uri) => uri.Scheme is "https" or "http" && Platform.IsWithin(uri.IdnHost.ToLowerInvariant(), "sogou.com");

    /// <summary>The address of an article, or of the page of Sogou that leads to it.</summary>
    public static bool IsArticle(Uri uri) => uri.Scheme is "https" or "http"
        && ((uri.IdnHost.Equals("mp.weixin.qq.com", StringComparison.OrdinalIgnoreCase) && StartsWith(uri, "/s")) || (IsSogou(uri) && StartsWith(uri, "/link")));

    public static bool IsArticle(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsArticle(uri);

    /// <summary>Any page of the search engine that is not on its way to an article.</summary>
    public static bool IsSearchEngine(Uri uri) => IsSogou(uri) && !IsArticle(uri);

    /// <summary>
    /// Whether a column is there to search. An article opened from it belongs to the same account, because it needs the same cookies,
    /// but a search must not take its page away.
    /// </summary>
    public static bool IsSearchColumn(string site, string homeUrl) =>
        site == Platform.WeChatArticles && Uri.TryCreate(homeUrl, UriKind.Absolute, out var uri) && IsSearchEngine(uri);

    /// <summary>The part of Sogou that finds articles of WeChat. All other parts find ordinary web pages.</summary>
    public static bool IsArticleSearch(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsSogou(uri)
        && (uri.IdnHost.StartsWith("weixin.", StringComparison.OrdinalIgnoreCase) || StartsWith(uri, "/iweixin") || StartsWith(uri, "/weixin")
            || uri.Query.Contains("tab=weixin", StringComparison.OrdinalIgnoreCase));

    /// <param name="text">All text of the page. It is only looked at here.</param>
    public static bool IsCaptcha(string url, string text) =>
        (Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsSogou(uri) && (StartsWith(uri, "/captcha") || StartsWith(uri, "/antispider")))
        || (text.Length < LongestCheck && CaptchaWords.Any(w => text.Contains(w, StringComparison.Ordinal)));

    /// <param name="articles">How many articles were found on the page.</param>
    public static ArticlePage Judge(string url, string text, int articles)
    {
        if (IsCaptcha(url, articles > 0 ? "" : text)) return ArticlePage.Captcha;
        if (articles > 0) return ArticlePage.Results;
        if (string.IsNullOrWhiteSpace(text)) return ArticlePage.Blank;
        if (!IsArticleSearch(url)) return ArticlePage.Other;
        return NothingWords.Any(w => text.Contains(w, StringComparison.Ordinal)) ? ArticlePage.None : ArticlePage.Blank;
    }

    /// <summary>
    /// Reads what the script in the page has collected: for each article its title, the name of the account where the page marks it, and
    /// all lines that stand beside the title.
    /// </summary>
    public static IReadOnlyList<FoundArticle> Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            var found = new List<FoundArticle>();
            foreach (var entry in document.RootElement.EnumerateArray().Take(MostArticles))
            {
                var (title, account) = (Text(entry, "title"), Text(entry, "account"));
                if (title.Length == 0) continue;
                var lines = entry.TryGetProperty("lines", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Select(l => l.ValueKind == JsonValueKind.String ? l.GetString()!.Trim() : "")
                    : [];
                var article = Read(title, account, [.. lines.Where(l => l.Length > 0 && l != title)]);
                if (!found.Contains(article)) found.Add(article);
            }
            return found;
        }
        catch (JsonException)
        {
            return []; // the page counts as one without articles then
        }

        static string Text(JsonElement entry, string name) =>
            entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
    }

    /// <summary>Account and date stand close together. Whatever is left belongs to the abstract, so that nothing gets lost.</summary>
    private static FoundArticle Read(string title, string account, List<string> lines)
    {
        var date = "";
        // From the end, because an abstract can begin with a date too.
        for (var i = lines.Count - 1; i >= 0 && date.Length == 0; i--)
        {
            if (lines[i].Length > LongestAccount + 20 || DateWords().Match(lines[i]) is not { Success: true } match) continue;
            date = match.Value.Trim();
            var beside = (lines[i][..match.Index] + " " + lines[i][(match.Index + match.Length)..]).Trim(' ', '·', '|', '-', '\u3000');
            lines.RemoveAt(i);
            if (account.Length > 0)
            {
                if (beside.Length > 0 && beside != account) lines.Insert(i, beside);
            }
            else if (beside.Length is > 0 and <= LongestAccount) account = beside;
            else if (beside.Length > 0) lines.Insert(i, beside);
            else
            {
                // On the line before, or else on the one after. An abstract is longer or ends like a sentence.
                var place = i > 0 && IsName(lines[i - 1]) ? i - 1 : i < lines.Count && IsName(lines[i]) ? i : -1;
                if (place < 0) continue;
                account = lines[place];
                lines.RemoveAt(place);
            }
        }
        if (account.Length > 0) lines.RemoveAll(l => l == account);
        return new FoundArticle(title, account, date, string.Join(' ', lines));

        static bool IsName(string line) => line.Length <= LongestAccount && !SentenceEnd().IsMatch(line);
    }

    /// <summary>What the AI service gets: only the articles, without the menus and advertisements around them.</summary>
    public static string Write(IReadOnlyList<FoundArticle> articles)
    {
        var text = new StringBuilder();
        for (var i = 0; i < articles.Count; i++)
        {
            if (i > 0) text.Append("\n\n");
            text.Append(i + 1).Append(". 标题：").Append(articles[i].Title);
            Add("公众号", articles[i].Account);
            Add("日期", articles[i].Date);
            Add("摘要", articles[i].Abstract);
        }
        return text.ToString();

        void Add(string name, string value)
        {
            if (value.Length > 0) text.Append('\n').Append(name).Append('：').Append(value);
        }
    }

    /// <summary>Whole parts of the path only.</summary>
    private static bool StartsWith(Uri uri, string start) =>
        uri.AbsolutePath.StartsWith(start, StringComparison.OrdinalIgnoreCase) && (uri.AbsolutePath.Length == start.Length || uri.AbsolutePath[start.Length] == '/');

    [GeneratedRegex(@"(?:19|20)\d{2}\s*[-/.年]\s*\d{1,2}\s*[-/.月]\s*\d{1,2}\s*日?(?:\s+\d{1,2}:\d{2})?|\d{1,2}\s*月\s*\d{1,2}\s*日|\d+\s*(?:秒|分钟|小时|天|周|星期|个月|月|年)前|(?:刚刚|今天|昨天|前天)(?:\s*\d{1,2}:\d{2})?|(?<![\d-])\d{1,2}-\d{1,2}(?![\d-])")]
    private static partial Regex DateWords();

    [GeneratedRegex(@"[。！？…；]$|\.\.\.$")]
    private static partial Regex SentenceEnd();
}
