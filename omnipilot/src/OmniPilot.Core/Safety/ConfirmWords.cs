using System.Text.RegularExpressions;

namespace OmniPilot.Core.Safety;

/// <summary>Unclear：带有新的要求，或看不出是同意还是取消。</summary>
public enum ConfirmReply { Unclear, Yes, No, Stop }

/// <summary>
/// 判断一句话是不是在回答确认。先看否定：整句由认识的词组成、里面有否定词的，绝不会是 Yes。
/// 再看同意：整句必须符合明确的肯定说法（ZhWhole、EnWhole），其他的都是 Unclear，确认卡留着，再问一次。
/// </summary>
public static partial class ConfirmWords
{
    private enum K { Filler, Yes, No, Stop, Verb }

    // 语气词，前后带着不改变意思
    private const string ZhFiller = "嗯 恩 唔 啊 呃 额 哦 噢 喔 哎 唉 欸 诶 哈 呀 啦 咯 嘛 呗 吧 了 的 那 那就 就 请 麻烦 麻烦你 你 我 我说 他 它 这 这个 这样 把它 帮我 给我 替我 直接 现在 马上 赶紧 快 都 快点 再 去 还是 暂时 要不 先 谢谢";
    private const string ZhYes = "确认 确定 执行 可以 好 行 是 对 同意 没问题 没有问题 没错 继续 开始 就这样 就这样吧 那就这样 就这么办 就这么做 打开吧 打开它吧 批准 允许 通过 当然 当然可以 来吧 做吧 去吧 去做吧 动手吧 要 需要 必须 成 中 妥 得嘞 走起 搞起 照做 照办 没毛病";
    private const string ZhNo = "不 不了 不要 不用 不用了 不必 不想 不行 不可以 不可 不能 不好 不对 不是 不成 不需要 不同意 不确认 不确定 不执行 别 先别 先不 先不要 甭 勿 取消 算了 算了吧 放弃 拒绝 否 免了 没必要 不许 不准";
    private const string ZhStop = "停止 停 停下 停下来 停止任务 停止操作";
    private const string EnFiller = "um uh er hmm well then so please just now hey it that this i we and that's it's i'm to with the thing one thanks omnipilot let's";
    private const string EnYes = "yes yeah yep yup yea ya aye ok okay okey sure confirm confirmed confirms go ahead proceed continue right correct fine alright good great perfect approve approved agree agreed absolutely definitely certainly affirmative start begin course of accept allow";
    private const string EnNo = "no nope nah not don't dont never cancel canceled cancelled abort decline deny reject dismiss won't cannot can't nevermind";
    private const string EnStop = "stop halt";

    /// <summary>具体的动作。单独说时，要和确认卡上写的是同一件事；不同就是新的要求。</summary>
    private static readonly string[][] Verbs =
    [
        ["删除", "删掉", "删了", "删", "delete", "remove", "erase"], ["发送", "发出去", "发出", "发", "send"], ["安装", "装", "install"], ["卸载", "uninstall"], ["提交", "submit"],
        ["发布", "上传", "publish", "post", "upload"], ["关机", "关电脑", "shut down", "shutdown", "power off"], ["重启", "重新启动", "restart", "reboot"], ["注销", "sign out", "log off", "log out"],
        ["保存", "save"], ["覆盖", "替换", "overwrite", "replace"], ["清空", "empty", "clear"], ["关闭", "关掉", "关了", "close"], ["运行", "run"], ["打开", "open"], ["填写", "填", "fill in", "fill"],
        ["输入", "写", "type", "enter"], ["点击", "点", "click", "press"], ["修改", "改", "change"], ["移动", "move"], ["复制", "copy"], ["粘贴", "paste"],
    ];

    private static readonly Dictionary<string, (K Kind, int Verb)> Zh = Build(true), En = Build(false);
    private static readonly int Longest = Zh.Keys.Max(k => k.Length);

    private static Dictionary<string, (K, int)> Build(bool zh)
    {
        var d = new Dictionary<string, (K, int)>();
        void Add(string words, K kind) { foreach (var w in words.Split(' ')) d[w] = (kind, -1); }
        Add(zh ? ZhFiller : EnFiller, K.Filler);
        for (int i = 0; i < Verbs.Length; i++) foreach (var v in Verbs[i]) if (char.IsAscii(v[0]) != zh) d[v] = (K.Verb, i);
        Add(zh ? ZhYes : EnYes, K.Yes);
        Add(zh ? ZhNo : EnNo, K.No);
        Add(zh ? ZhStop : EnStop, K.Stop);
        if (!zh) d["thank you"] = (K.Filler, -1);
        return d;
    }

    /// <summary>“行不行”“要不要”“对不对”“可不可以”是在问，不是回答。</summary>
    [GeneratedRegex(@"(?<!不)([^不\s])不\1|(可以|好|行|对|是)吗|\bwhy\b|\bwhat\b|\bhow\b")] private static partial Regex Asking();
    /// <summary>双重否定和“不用确认”，猜错的后果大，再问一次。</summary>
    [GeneratedRegex(@"不(是|能|会)不|没有不|(不|别|不要|不用|甭)(取消|停|拒绝|放弃|算了)|(不用|不必|不需要|甭)(再)?(确认|问|同意)|\b(don't|dont|do not|not|never)\s+(cancel|stop|abort|reject|deny|decline)\b")] private static partial Regex Twisted();
    // ---- 同意 ----
    // 整句必须符合下面的说法才算同意，不靠逐句排除：没有列出的说法，就算里面有肯定词，也再问一次。
    // 所以“对了”“行啦”“哦，对”“好好”“yeah, right”“OK, so”“Good, thanks”都不算。

    /// <summary>放在前面、不改变意思的词。“呃，对”和“哦，对”一样是想起了什么，不算。</summary>
    private const string ZhLead = "(嗯+|恩+|(呃|额|唔)(?!对)|那就|那么?|请|麻烦你?)";
    private const string ZhEnd = "(的?(吧|呀|啊){0,2})";
    /// <summary>单独说就是同意的词。“确认的”“批准的”不是回答。</summary>
    private const string ZhFull = "((?<y>可以|好的|是的|对的|行的|同意|没有?问题|没错|没毛病|当然|就这样|就这么[办做]|照[做办]|得嘞|走起|搞起)" + ZhEnd
        + "|(?<y>确认|确定|批准|允许|通过|我说?(同意|确认|确定|批准|允许)|我说(可以|好|行|没问题)|(来|做|去|去做)吧|打开它?吧)(吧|呀|啊)?)";
    /// <summary>做卡片上写的那件事。“删除了”像是在说结果，要有“吧”。</summary>
    private const string ZhAct = "((要|需要)?(你|帮我|给我|替我|直接|现在|马上|赶紧|赶快|快|就|把它|把这个)*((?<y>执行|继续|开始|动手)|(?<v>{0}))(它|这个)?(了(?=吧))?(吧|呀|啊)?)";
    /// <summary>只有一个字的，前后几乎不能有别的词：“那是”“那就是”“那对”多半还有下文。</summary>
    private const string ZhOne = "(?<one>好|行|(?<!那|那就|那么)是|(?<!那)对|成|中|妥|(?<!那|那就|那么)要|需要|必须)";
    private const string ZhWhole = "^" + ZhLead + "*((?<y>" + ZhOne + ")" + ZhEnd + "|((?<y>好|行|成|对|是(?=我|同意))(吧|呀|啊)?)?(" + ZhFull + "|" + ZhAct + ")+)$";

    private const string EnLead = "(um+|uh+|er+|hmm+|mm+|well|then|please)";
    private const string EnSure = "(yes|yeah|yep|yup|yea|ya|aye|sure|ok|okay|okey|affirmative|absolutely|definitely|certainly|of course|by all means|correct|(that's|it's) (right|correct)|i'm sure|agreed|confirmed|confirms|approved"
        + "|(i )?(agree|approve|confirm|accept|allow)( (it|this|that))?|(let's )?(just )?(go ahead|go for it|do (it|that|this|so)|proceed|continue|start|begin)( now)?|go on|please do|make it so|sounds good|no problem|no worries|why not)";
    /// <summary>单独说是同意；和 thanks 一起说常常是“不用了”。</summary>
    private const string EnWeak = "(good|fine|great|perfect|alright|all right)";
    private const string EnAct = "((let's |now )?(just )?(?<v>{0})( (it|this|that|them|this one|that one))?( now)?)";
    /// <summary>right 只有单独说才算；“yeah, right”常是反话，“right, so”是话还没有说完。</summary>
    private const string EnWhole = "^((?<y>right)|(" + EnLead + " )*((?<y>" + EnSure + "|" + EnWeak + ")|" + EnAct + ")( ((?<y>" + EnSure + "|" + EnWeak + ")|" + EnAct + "|please))*( it's)?(?<thanks> (thanks|thank you)( please)?)?)$";

    private static readonly Regex ZhConsent = Consent(ZhWhole, true), EnConsent = Consent(EnWhole, false);
    private static Regex Consent(string whole, bool zh) => new(whole.Replace("{0}", string.Join('|', Verbs.SelectMany(v => v).Where(w => char.IsAscii(w[0]) != zh).OrderByDescending(w => w.Length))), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    [GeneratedRegex("^" + ZhLead + "+$")] private static partial Regex OnlyLeadZh();
    [GeneratedRegex("^" + EnLead + "( " + EnLead + ")*$")] private static partial Regex OnlyLeadEn();
    /// <summary>“OK吧”“ok 的”：英文后面紧跟着的语气词。</summary>
    [GeneratedRegex("^(吧|的|呀|啊){1,2}$")] private static partial Regex Particle();
    /// <summary>重复着说常常是不耐烦或反话，例如“yeah yeah”。</summary>
    [GeneratedRegex(@"\b(?!yes\b)([a-z']+) \1\b")] private static partial Regex Twice();
    [GeneratedRegex(@"\b(good|fine|great|perfect|alright|all right)\b")] private static partial Regex Weak();
    [GeneratedRegex(@"\b(yes|yeah|yep|yup|sure|go ahead|do it|confirm|agree)\b")] private static partial Regex Firm();
    [GeneratedRegex(@"(?<=\p{IsCJKUnifiedIdeographs})\s+(?=\p{IsCJKUnifiedIdeographs})")] private static partial Regex Gaps();

    /// <summary>整句是不是明确的同意。verbs 是说到的具体动作，plain 为 true 表示另外还有“确认”“yes”这样的词。</summary>
    private static bool Consents(string s, out List<int> verbs, out bool plain)
    {
        (verbs, plain) = ([], false);
        // 汉字按标点分段，每段都要符合；英文不看标点，连在一起判断
        var parts = new List<(bool Zh, string Text, bool Glued)>();
        int end = -1;
        foreach (Match run in Runs().Matches(Gaps().Replace(s, "")))
        {
            bool ascii = char.IsAscii(run.Value[0]);
            if (ascii && parts is [.., (false, var before, _)]) parts[^1] = (false, before + " " + run.Value, parts[^1].Glued);
            else parts.Add((!ascii, run.Value, run.Index == end));
            end = run.Index + run.Length;
        }
        var ones = new HashSet<string>();
        bool agreed = false;
        for (int i = 0; i < parts.Count; i++)
        {
            var (zh, text, glued) = parts[i];
            // “嗯”“请”只能放在同意的前面：“好的，那……”是话还没有说完
            if (i < parts.Count - 1 && (zh ? OnlyLeadZh() : OnlyLeadEn()).IsMatch(text))
            {
                // 和后面一段合起来看：“呃，对”“那，是”和没有逗号时一样
                if (zh && parts[i + 1].Zh) parts[i + 1] = parts[i + 1] with { Text = text + parts[i + 1].Text };
                continue;
            }
            if (zh && i > 0 && agreed && glued && !parts[i - 1].Zh && Particle().IsMatch(text)) continue;
            Match m;
            try { m = (zh ? ZhConsent : EnConsent).Match(text); }
            catch (RegexMatchTimeoutException) { return false; }
            if (!m.Success || m.Groups["one"].Success && !ones.Add(m.Groups["one"].Value)) return false;
            if (!zh && (Twice().IsMatch(text) || m.Groups["thanks"].Success && Weak().IsMatch(text) && !Firm().IsMatch(text))) return false;
            verbs.AddRange(m.Groups["v"].Captures.Select(c => (zh ? Zh : En)[c.Value].Verb));
            plain |= m.Groups["y"].Success;
            agreed = true;
        }
        return agreed;
    }

    /// <summary>“I'm good”“I'm fine, thanks”是婉拒。后面还有别的内容时，再问一次。</summary>
    [GeneratedRegex(@"\bi'm\s+((all|just|so|really|quite|still)\s+)?(good|fine|ok|okay|okey|alright|great|perfect|right)\b")] private static partial Regex ImFine();
    [GeneratedRegex(@"^[\s\p{P}]*((no|nah|nope|oh|um|uh|well|hey|thanks|thank you|for now|really|a lot|so much|very much|omnipilot)[\s\p{P}]*)*$")] private static partial Regex OnlyThanks();
    [GeneratedRegex(@"\bi am\b|\bim\b")] private static partial Regex IAm();
    [GeneratedRegex(@"\bdo not\b")] private static partial Regex DoNot();
    /// <summary>含有 no 或 stop 但意思相反或固定的说法。</summary>
    [GeneratedRegex(@"\b(no problem|no worries|sounds good|why not|go for it|go on|go ahead|do (it|that|this|so)|please do|make it so|of course|by all means)\b")] private static partial Regex Agree();
    [GeneratedRegex(@"\b(never mind|forget it|forget about it|no way|leave it|not now|not yet)\b")] private static partial Regex Refuse();
    [GeneratedRegex(@"(\.\.|…|⋯|。。|[,，、:：;；\-—])\s*$")] private static partial Regex Unfinished();
    [GeneratedRegex(@"\b(that|this|it) is\b")] private static partial Regex ThatIs();
    [GeneratedRegex(@"[a-z']+|\p{IsCJKUnifiedIdeographs}+|[^\s\p{P}\p{S}]+")] private static partial Regex Runs();

    /// <summary>不看是哪张确认卡，只看是不是一句明确的回答。</summary>
    public static bool IsAnswer(string text) => Classify(text, null) != ConfirmReply.Unclear;

    /// <param name="card">确认卡上的文字，用来核对“删除吧”这样的回答说的是不是同一件事；null 为不核对。</param>
    public static ConfirmReply Classify(string text, string? card)
    {
        var s = text.Trim().ToLowerInvariant().Replace('’', '\'');
        // 问句不是回答
        if (s.Length == 0 || s.Length > 60 || s.EndsWith('?') || s.EndsWith('？') || Asking().IsMatch(Agree().Replace(s, " yes ")) || Twisted().IsMatch(s)) return ConfirmReply.Unclear;
        s = IAm().Replace(ThatIs().Replace(s, "it's"), "i'm");
        if (ImFine().IsMatch(s)) return OnlyThanks().IsMatch(ImFine().Replace(s, " ")) ? ConfirmReply.No : ConfirmReply.Unclear;
        // 先看否定，再看整句是不是明确的同意
        if (Negative(DoNot().Replace(Refuse().Replace(Agree().Replace(s, " yes "), " no "), " don't ")) is { } no) return no;
        // “好的……”“right...”：以省略号、逗号结尾，话还没有说完
        if (Unfinished().IsMatch(s) || !Consents(s, out var verbs, out bool plain)) return ConfirmReply.Unclear;
        if (card is not null && verbs.Count > 0)
        {
            var asked = Enumerable.Range(0, Verbs.Length).Where(v => Verbs[v].Any(w => w.Length > (char.IsAscii(w[0]) ? 0 : 1) && card.Contains(w, StringComparison.OrdinalIgnoreCase))).ToHashSet();
            // 卡片上看不出是哪种动作时，要另外说了“确认”等才算
            if (asked.Count == 0 ? !plain : verbs.Any(v => !asked.Contains(v))) return ConfirmReply.Unclear;
        }
        return ConfirmReply.Yes;
    }

    /// <summary>取消、停止，或两种意思都有（Unclear）。没有否定的词，或有认不出的内容时为 null。</summary>
    private static ConfirmReply? Negative(string s)
    {
        var found = new List<(K Kind, int Verb)>();
        var english = new List<string>();
        bool Flush()
        {
            for (int i = 0; i < english.Count;)
            {
                // 先认两个词的说法，例如 shut down
                if (i + 1 < english.Count && En.TryGetValue(english[i] + " " + english[i + 1], out var two)) { found.Add(two); i += 2; }
                else if (En.TryGetValue(english[i], out var one)) { found.Add(one); i++; }
                else return false;
            }
            english.Clear();
            return true;
        }
        foreach (Match run in Runs().Matches(s))
        {
            if (char.IsAscii(run.Value[0])) { english.Add(run.Value); continue; }
            if (!Flush() || !Split(run.Value, found)) return null;
        }
        if (!Flush()) return null;

        bool Has(K k) => found.Any(f => f.Kind == k);
        if (Has(K.Stop)) return Has(K.No) || Has(K.Yes) ? ConfirmReply.Unclear : ConfirmReply.Stop;
        return Has(K.No) ? ConfirmReply.No : null;
    }

    /// <summary>把连续的汉字全部拆成认识的词，长的优先，拆不开时换一种拆法。有认不出的字时返回 false。</summary>
    private static bool Split(string s, List<(K, int)> found)
    {
        if (s.Length == 0) return true;
        for (int n = Math.Min(Longest, s.Length); n > 0; n--)
        {
            if (!Zh.TryGetValue(s[..n], out var word)) continue;
            int mark = found.Count;
            found.Add(word);
            if (Split(s[n..], found)) return true;
            found.RemoveRange(mark, found.Count - mark);
        }
        return false;
    }

    /// <summary>本机识别用的词表：确认卡显示期间加入。</summary>
    public static IReadOnlyList<string> Spoken { get; } =
    [
        "确认", "确定", "执行", "可以", "可以的", "好", "好的", "好吧", "行", "是", "是的", "对", "对的", "同意", "没问题", "继续", "开始", "开始吧", "就这样", "那就这样吧", "打开吧", "当然可以",
        "嗯好的", "嗯可以", "嗯确认", "那就执行吧", "那就好", "请确认", "请执行", "请继续", "确认执行", "确认删除", "确认发送", "确认安装", "确认提交", "确认发布", "确认关机", "确认重启",
        "ok", "okay", "yes", "yes please", "yeah", "sure", "confirm", "go ahead", "do it", "yes do it", "continue", "proceed", "agree", "no problem",
        "不", "不要", "不行", "不可以", "不用", "不确认", "不同意", "不执行", "不是", "先别", "先别执行", "先不要", "取消", "算了", "no", "no thanks", "cancel", "don't", "not now", "never mind",
    ];
}
