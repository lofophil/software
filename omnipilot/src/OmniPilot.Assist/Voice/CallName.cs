using System.Text.RegularExpressions;

namespace OmniPilot.Assist.Voice;

/// <summary>用户给软件起的名字，说在一句话的开头（或最后）时就是在叫它。只看文字，由谁识别不影响结果。</summary>
public static partial class CallName
{
    public const string Default = "小言、Kevin";
    private const int Most = 10;
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"[、,，;；\r\n]+")] private static partial Regex Between();
    [GeneratedRegex(@"^[\s\p{P}]*((嘿|喂|嗨|哈喽|你好|hey|hi|hello|ok|okay)[\s\p{P}]*)?", I)] private static partial Regex Greeting();
    /// <summary>名字后面接这些字，是在说这个人：“小言说他不来”“小言的书”“Kevin's car”。</summary>
    [GeneratedRegex(@"^(\s*(的(?!士)|和|跟|与|说(?!一)|是|没|也|都|他|她|们|昨|前天|刚才|刚刚|来了|去了|走了|到了|回来|老师|同学|先生|小姐|姐|哥)|'s\b|’s\b|\s+(said|says|is|was|and|or|has|had|told|went|came|got|isn'?t|wasn'?t)\b)", I)] private static partial Regex AboutThem();
    [GeneratedRegex(@"^[\s\p{P}]*((呀|啊|哎|在吗|在不在|你好|are you there)[\s\p{P}]*)?", I)] private static partial Regex After();

    [GeneratedRegex(@"^(帮|替我|给我|请|麻烦|把|能不能|可不可以|可以|告诉我|(please|can you|could you|would you|help me|tell me)\b)", I)] private static partial Regex Asking();
    /// <summary>名字后面的话明显是对它提的要求。“帮我”常被听成“当我”。</summary>
    internal static bool IsAsking(string rest) => Asking().IsMatch(rest.StartsWith("当我", StringComparison.Ordinal) ? "帮我" : rest.TrimStart());

    /// <summary>“小言、Kevin”变成一个一个的名字。只有一个字的太容易听错，不要。</summary>
    public static IReadOnlyList<string> Parse(string s) => [.. Between().Split(s).Select(x => x.Trim(' ', '“', '”', '"', '\'')).Where(x => x.Length is >= 2 and <= 20 && x.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '·')).Distinct(StringComparer.OrdinalIgnoreCase).Take(Most)];

    /// <summary>这句话是不是在叫它。rest 是去掉名字以后的话，只叫了名字时为空白。</summary>
    public static bool Called(string text, IReadOnlyList<string> names, out string rest)
    {
        rest = text;
        if (names.Count == 0) return false;
        var s = text[Greeting().Match(text).Length..];
        foreach (var n in names.OrderByDescending(n => n.Length))
        {
            if (Length(s, n) is > 0 and var used)
            {
                var after = s[used..];
                if (char.IsAsciiLetterOrDigit(n[^1]) && after.Length > 0 && char.IsAsciiLetterOrDigit(after[0]) || AboutThem().IsMatch(after)) continue;
                rest = after[After().Match(after).Length..].Trim();
                // “小言，小言，打开记事本”
                if (rest.Length > 0 && Called(rest, names, out var more)) rest = more;
                return true;
            }
            // “打开记事本，小言”：前面要有停顿
            var end = text.TrimEnd('。', '.', '！', '!', '？', '?', '~', ' ');
            if (end.Length > n.Length + 1 && end.EndsWith(n, StringComparison.OrdinalIgnoreCase) && end[^(n.Length + 1)] is '，' or ',') { rest = end[..^(n.Length + 1)].Trim(); return rest.Length > 0; }
        }
        return false;
    }

    /// <summary>中文识别听不出英文发音，这些名字按通常的中文读法听。</summary>
    private static readonly Dictionary<string, string[]> ChineseWay = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Kevin"] = ["凯文", "开文"], ["Jarvis"] = ["贾维斯"], ["Tom"] = ["汤姆"], ["Jack"] = ["杰克"], ["Mike"] = ["迈克"], ["David"] = ["大卫"], ["Peter"] = ["彼得"],
        ["Lucy"] = ["露西"], ["Lily"] = ["莉莉"], ["Anna"] = ["安娜"], ["Emma"] = ["艾玛"], ["Amy"] = ["艾米"], ["Alice"] = ["爱丽丝"], ["Linda"] = ["琳达"], ["Eva"] = ["伊娃"],
    };

    public static bool IsLatin(string name) => name.All(c => c < 0x250);
    /// <summary>英文名字的中文读法，没有时为空。</summary>
    public static IReadOnlyList<string> InChinese(string name) => ChineseWay.GetValueOrDefault(name) ?? [];

    /// <summary>识别结果的开头是同音写法时，换成用户写的名字。sounds：写法 → 名字。</summary>
    internal static string Restore(string text, IReadOnlyDictionary<string, string> sounds)
    {
        foreach (var (sound, name) in sounds) if (Length(text, sound) is > 0 and var used) return name + text[used..];
        return text;
    }

    /// <summary>开头是这个名字时，它在 s 里占几个字符；识别结果的汉字之间可能有空格。</summary>
    private static int Length(string s, string name)
    {
        int i = 0;
        foreach (var c in name.Where(c => c != ' '))
        {
            while (i > 0 && i < s.Length && s[i] == ' ') i++;
            if (i >= s.Length || char.ToLowerInvariant(s[i]) != char.ToLowerInvariant(c)) return 0;
            i++;
        }
        return i;
    }

    /// <summary>
    /// 已经由本机听出名字，这是语音服务对同一段声音的转写，名字可能写成同音的字（“小燕，打开记事本”）。command 判断剩下的话是不是要求。
    /// </summary>
    internal static string Strip(string text, IReadOnlyList<string> names, Func<string, bool> command)
    {
        if (Called(text, names, out var rest)) return rest;
        var s = text[Greeting().Match(text).Length..];
        foreach (var n in names)
        {
            int cut = s.IndexOfAny(['，', ',', '。', '.', ' ', '！', '!']);
            if (cut > 0 && Math.Abs(cut - n.Length) <= 1 && char.ToLowerInvariant(s[0]) == char.ToLowerInvariant(n[0])) return s[(cut + 1)..].Trim();
            if (s.Length > n.Length && !char.IsAscii(n[0]) && s[0] == n[0] && command(s[n.Length..])) return s[n.Length..];
        }
        return text;
    }
}
