using System.Text.Json;
using System.Text.RegularExpressions;
using OmniDeck.Core.Accounts;

namespace OmniDeck.Core.Assistant;

/// <summary>What is typed into the search boxes of the platforms.</summary>
/// <param name="Chinese">For platforms where most people write Chinese.</param>
/// <param name="International">For all others. The same when the user has typed the words.</param>
public sealed partial record SearchWords(string Chinese, string International)
{
    private const int LongestAnswer = 80;

    /// <summary>A Chinese text without any space. Names of laws and offices are shorter.</summary>
    private const int LongestTerm = 14;

    /// <summary>From this length on, a Chinese text without any space that holds a word such as 的 or 了 is a sentence. Titles are shorter.</summary>
    private const int ShortestSentence = 10;

    private const int MostEnglishWords = 6;

    public SearchWords(string everywhere) : this(everywhere, everywhere) { }

    public string For(string site) => SearchPages.IsChinese(site) ? Chinese : International;

    /// <summary>
    /// Whether a text is a question or a sentence. Search boxes find little with one, because they look for posts that hold all of its
    /// words. In doubt it is taken for search words, which are used as they are and sent to nobody. The user is told so and can still have
    /// them turned into keywords.
    /// </summary>
    public static bool IsSentence(string text)
    {
        text = text.Trim();
        if (Asking().IsMatch(text)) return true;
        foreach (var part in text.Split([' ', '\t', '\r', '\n', '\u3000', ',', '，', '、', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var length = Chinesish().Count(part);
            if (length > LongestTerm || (length >= ShortestSentence && Joining().IsMatch(part))) return true;
        }
        var english = EnglishWord().Count(text);
        return english > MostEnglishWords || (english >= 3 && EnglishAsking().IsMatch(text));
    }

    /// <returns>Null when the answer of the service is not in the agreed form.</returns>
    internal static SearchWords? Parse(string answer)
    {
        var (start, end) = (answer.IndexOf('{'), answer.LastIndexOf('}'));
        if (start < 0 || end < start) return null;
        try
        {
            using var json = JsonDocument.Parse(EventMap.WithoutHalfCharacters(answer[start..(end + 1)]));
            string Words(string name) => json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? Clean(value.GetString()!) : "";
            var (chinese, international) = (Words("chinese"), Words("international"));
            if (chinese.Length + international.Length == 0) return null;
            return new SearchWords(chinese.Length > 0 ? chinese : international, international.Length > 0 ? international : chinese);
        }
        catch (JsonException)
        {
            return null; // the caller searches with the question itself
        }
    }

    /// <summary>Quotes, # and other signs mean something special to some search boxes.</summary>
    private static string Clean(string words)
    {
        words = string.Join(' ', Signs().Replace(words, " ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (words.Length <= LongestAnswer) return words;
        var cut = words.LastIndexOf(' ', LongestAnswer);
        return cut > 0 ? words[..cut] : AssistantRequests.Beginning(words, LongestAnswer);
    }

    // Many of these also occur inside names and other words, which must not count: 哪吒, 几内亚, 任何人, 多伦多大学, 申请, 周一下雨.
    [GeneratedRegex("""
        [?？。；]
        | 什么 | 怎 | 咋(?!舌) | 啥 | 谁 | 如何 | 为何 | 有何 | 多少 | (?<!天)哪(?![吒怕])
        | (?<!任)何(?:时|地|处|人|种|故) | (?<![十百千万好])几(?:点|个|号|天|年|月|岁|次|位|家|人|时|名|种|条|届|国|倍|场) | (?:周|星期|礼拜)几
        | (?<![许众更最很诸太过繁不伦瓦])多(?:高(?![校层中原温])|大(?![学型量数洲众家厦雪选])|久|长(?![沙江])|远|快(?!好)|贵) | 有多(?:冷|热|难|强|深|重|宽|低|严重|危险|厉害)
        | 是否 | 能否 | 可否 | 会否 | 有没有 | 可不可以 | ([是会能要好对该想])不\1 | [吗呢](?:$|[\s，,！!])
        | (?<![申邀聘宴敬提恳])请(?:问|帮|你|您|给|把|总结|介绍|分析|解释|说明|整理|概括|归纳|对比|比较|列出|推荐|翻译|告诉|查|搜|找|说|讲|看)
        | 帮我 | 帮忙 | 替我 | 告诉我 | 我想 | 我要 | 我需要 | 想知道 | 想了解
        | (?:查|搜|找|看|说|讲|聊|问|列|查询|查找|搜索|总结|介绍|分析|解释|说明|了解|比较|对比|整理|概括|归纳|汇总|梳理)一下 | 查一查 | 找一找 | 看一看 | 说一说 | 讲一讲
        | ^(?:查查|找找|讲讲|说说|聊聊|看看(?!新闻)|给我)
        | ^(?:总结|介绍|分析(?!师)|解释|说明|比较|对比|整理|概括|归纳|汇总|梳理|列出|找出|查询|查找|搜索(?!引擎)).*(?:的|关于|最近|最新|今天|昨天)
        | (?:大家|人们|网友们?|民众)(?:对|都|怎|认为|觉得) | 对.{2,}的(?:看法|态度|反应|评价|意见|评论|影响) | 关于.{2,}的
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Asking();

    // Words that join the parts of a sentence, but not inside 目的, 了解, 对外, 反对, 在线, 现在 and the like.
    [GeneratedRegex("(?<!目)的|了(?!解)|(?<![反相绝针应核校派])对(?![外华话象手比称抗冲])|(?<![现存内实潜])在(?![线职校])|是(?!非)|关于|已经|因为|所以|如果|但是")]
    private static partial Regex Joining();

    [GeneratedRegex(@"[\u3400-\u9FFF]")]
    private static partial Regex Chinesish();

    [GeneratedRegex(@"[A-Za-z][A-Za-z'’\-]*")]
    private static partial Regex EnglishWord();

    // WHO and IS are also organizations, and Will Smith and Do Kwon are people.
    [GeneratedRegex("""
        ^\W*(?!(?-i:(?:WHO|IS)\s.*[a-z]))(?!(?:will\s+smith|do\s+kwon)\b)
        (?:what|how|why|who|whose|when|where|which|is|are|was|were|do|does|did|can|could|will|would|should|has|have
        |tell|find|show|give\s+me|please|explain|summari[sz]e|search\s+for|look\s+(?:up|for)|help\s+me|i\s+(?:want|need|would)|i['’]d\s+like|let\s+me)\b
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex EnglishAsking();

    [GeneratedRegex("[\"“”‘’「」『』《》#＃,，、;；:：()（）\\[\\]{}|*]")]
    private static partial Regex Signs();
}
