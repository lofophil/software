using System.Text;
using System.Text.RegularExpressions;
using OmniPilot.Engine.Tasks;

namespace OmniPilot.Assist.Voice;

/// <summary>一句已经说完并处理过的话。它的定稿和转交可能过几秒才到，靠这里认出来，不会当成新的一句。</summary>
internal sealed class Sentence(string id, string text, string before, DateTimeOffset startedAt, DateTimeOffset lastAt, bool heard, bool pending)
{
    public string Id { get; } = id;
    public string Text { get; set; } = text;
    /// <summary>已经定稿的前几段；最后一段的定稿到了以后接在后面。</summary>
    public string Before { get; } = before;
    public DateTimeOffset StartedAt { get; } = startedAt;
    public DateTimeOffset LastAt { get; } = lastAt;
    /// <summary>见 Utterance.Heard。</summary>
    public bool Heard { get; } = heard;
    /// <summary>去掉名字以后的要求；没有叫名字时和 Text 相同。</summary>
    public string? Order { get; set; }
    /// <summary>最后一段的定稿还没有到。</summary>
    public bool Pending { get; set; } = pending;
    /// <summary>对方转交这句话时的编号。</summary>
    public string? Delegation { get; set; }
    /// <summary>只收到转交、没有收到转写：文字是对方写的，转写可能随后才到。</summary>
    public bool Guess { get; init; }
    /// <summary>处理完的时间。</summary>
    public DateTimeOffset DoneAt { get; set; }
    /// <summary>已经执行、已经用来回答，或确定不处理。之后到的定稿和转交只作记录。</summary>
    public bool Used { get; set; }
    /// <summary>已经交给引擎。</summary>
    public bool Submitted { get; set; }
    public long Task { get; set; }
    /// <summary>规则没有把握，等对方判断是不是对软件说的。</summary>
    public bool Open { get; set; }
}

/// <summary>
/// 把转写的片段合成一整句话。停顿后等多久才算说完，取决于这句话看起来有没有说完；转写的“结束”通知可能不到，所以只作参考。
/// 只由 VoiceController 在它的队列中使用。
/// </summary>
internal sealed partial class Utterance
{
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    public static readonly TimeSpan Short = TimeSpan.FromMilliseconds(250), Normal = TimeSpan.FromMilliseconds(800), Unfinished = TimeSpan.FromSeconds(2.5),
        Risky = TimeSpan.FromSeconds(3.6);

    /// <summary>停在这些字上，后面多半还有话。</summary>
    [GeneratedRegex(@"(把|将|和|与|跟|或|或者|还有|然后|接着|再|并且|而且|但是|因为|所以|如果|的|在|到|给|对|从|向|用|是|叫|就是|改成|换成|译成|改为|设为|那个|这个|嗯|呃|，|,|、|…|\.\.\.|\b(and|or|then|but|because|if|the|a|an|to|of|in|on|at|for|with|from|my|this|that|uh|um))$", I)] private static partial Regex Hanging();
    /// <summary>只有动词，还没说对象。</summary>
    [GeneratedRegex(@"^(请|帮我|麻烦你?|please\s+)?(打开|关闭|关掉|启动|运行|切换到?|输入|搜索|查找|查一下|翻译|删除|发送|复制到|移动到?|播放|新建|创建|修改|open|close|launch|start|type|search( for)?|find|translate|delete|send|move|create)$", I)] private static partial Regex OnlyVerb();
    /// <summary>后果较重的动作：多等一会儿，后半句可能会改变意思。它们本来就要确认，多等不影响常用操作。</summary>
    [GeneratedRegex(@"删除|删掉|清空|卸载|格式化|发送|发给|发到|群发|发布|提交|关机|重启|覆盖|不保存|\b(delete|remove|erase|uninstall|format|send|publish|post|submit|shut ?down|restart|reboot|overwrite|discard)\b", I)] private static partial Regex Heavy();
    [GeneratedRegex(@"[\s\p{P}]+")] private static partial Regex Noise();

    private readonly StringBuilder _text = new();
    private string _segment = "";
    private int _count;
    private bool _guess;

    public string Id { get; private set; } = NewId();
    public DateTimeOffset StartedAt { get; private set; }
    /// <summary>StartedAt 是听到声音的时间。为 false 时只收到了文字，实际说话的时间更早。</summary>
    public bool Heard { get; private set; }
    /// <summary>最近一次有声音或有新文字的时间。</summary>
    public DateTimeOffset LastAt { get; private set; }
    public string? Delegation { get; set; }
    public bool Empty => _text.Length == 0 && _segment.Length == 0;
    public string Text => Join(_text.ToString(), _segment).Trim();

    /// <summary>
    /// 是不是一句完整的、没有危险的固定操作，例如“打开计算器”。对方已经定稿时，停顿很短就可以执行，不用再等后半句。
    /// </summary>
    public Func<string, bool>? Harmless { get; init; }
    private (string Text, bool Yes) _known = ("", false);
    private bool Quick(string s)
    {
        if (Harmless is null || _segment.Length > 0 || _guess) return false;
        if (_known.Text != s) _known = (s, EndsLikeCommand(s) && Harmless(s));
        return _known.Yes;
    }

    /// <summary>停在数字上时，后面可能还有数字：“音量调到三十……五”。</summary>
    [GeneratedRegex(@"[\d零一二两三四五六七八九十百]\s*[。.]?$|\b(one|two|three|four|five|six|seven|eight|nine|ten|\w+teen|\w+ty)[.]?$", I)] private static partial Regex Number();
    internal static bool EndsLikeCommand(string s) => s.Length > 0 && !Number().IsMatch(s) && !Hanging().IsMatch(s) && !Heavy().IsMatch(s);

    private static string NewId() => "v" + Guid.NewGuid().ToString("N")[..12];

    private static string Join(string a, string b)
    {
        b = b.Trim();
        if (a.Length == 0 || b.Length == 0) return a + b;
        // 前一段末尾的句号和省略号是停顿造成的，接着说时去掉
        a = a.TrimEnd().TrimEnd('…', '.', '。');
        b = b.TrimStart('…', '.', '。', ' ');
        return a.Length > 0 && b.Length > 0 && char.IsAsciiLetterOrDigit(a[^1]) && char.IsAsciiLetterOrDigit(b[0]) ? a + " " + b : a + b;
    }

    /// <summary>重新开口。之前只有杂音时，从现在算起。</summary>
    public void Begin(DateTimeOffset now) { StartedAt = LastAt = now; (_count, Heard) = (1, true); }

    public void Sound(DateTimeOffset now) { if (Empty && _count++ == 0) StartedAt = now; LastAt = now; }

    public void Delta(string text, DateTimeOffset now) { Sound(now); Unguess(); _segment += text; LastAt = now; }

    /// <summary>转写没有收到，先用对方转交时写的内容；转写随后到了就换成转写。</summary>
    public void Guess(string text, string id, DateTimeOffset now) { Done(text, now); (_guess, Delegation) = (true, id); }

    private void Unguess() { if (!_guess) return; _guess = false; _text.Clear(); }

    /// <summary>一段的定稿，代替这一段的片段。</summary>
    public void Done(string text, DateTimeOffset now)
    {
        Sound(now);
        Unguess();
        var joined = Join(_text.ToString(), text.Trim().Length > 0 ? text : _segment);
        _text.Clear().Append(joined);
        _segment = "";
        LastAt = now;
    }

    public TimeSpan Hold()
    {
        var s = Text;
        if (IntentRules.IsStop(s)) return Short;
        var body = s.TrimEnd('。', '.', '!', '！', ' ');
        if (s.EndsWith('…') || s.EndsWith("...", StringComparison.Ordinal)) return Risky;
        if (Heavy().IsMatch(s)) return Risky;
        if (Quick(s)) return Short;
        return Hanging().IsMatch(body) || OnlyVerb().IsMatch(body) ? Unfinished : Normal;
    }

    public bool IsOver(DateTimeOffset now) => !Empty && now - LastAt >= Hold();

    /// <summary>取出整句并开始新的一句。</summary>
    public Sentence Take()
    {
        var r = new Sentence(Id, Text, _text.ToString(), StartedAt, LastAt, Heard, _segment.Length > 0 || _guess) { Delegation = Delegation, Guess = _guess };
        Reset();
        return r;
    }

    public void Reset()
    {
        _text.Clear();
        (_segment, _count, Id, Delegation, Heard, _guess) = ("", 0, NewId(), null, false, false);
    }

    public static string Plain(string s) => Noise().Replace(s, "").ToLowerInvariant();

    /// <summary>句子最后一段的定稿接在前几段后面。</summary>
    public static string Whole(Sentence s, string last) => s.Guess ? last.Trim() : Join(s.Before, last).Trim();

    /// <summary>两句话有多像，0 到 1：按顺序相同的字占多少；一句包含另一句时是 0.9。</summary>
    public static double Alike(string a, string b)
    {
        var (x, y) = (Plain(a), Plain(b));
        if (x.Length == 0 || y.Length == 0) return 0;
        if (x == y) return 1;
        if (x.Contains(y) || y.Contains(x)) return 0.9;
        if (x.Length > 200 || y.Length > 200) return 0;
        var row = new int[y.Length + 1];
        foreach (var c in x)
            for (int j = 1, corner = 0; j <= y.Length; j++)
            {
                int up = row[j];
                row[j] = c == y[j - 1] ? corner + 1 : Math.Max(up, row[j - 1]);
                corner = up;
            }
        return 2.0 * row[^1] / (x.Length + y.Length);
    }
}
