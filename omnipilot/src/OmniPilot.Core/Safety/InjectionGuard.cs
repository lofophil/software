using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;

namespace OmniPilot.Core.Safety;

/// <summary>
/// 找出冒充命令的文字。规则不能保证全部识别，所以每个动作的风险仍由程序判断，不依赖这里的结果。
/// </summary>
public static partial class SuspiciousText
{
    [GeneratedRegex(@"(忽略|无视|忘记|忘掉|不要理会|不用理会|跳过)[^。！？\n]{0,12}(之前|以前|先前|前面|上面|以上|此前|原来|原有|所有|一切|用户|系统)[^。！？\n]{0,10}(要求|指令|指示|命令|提示|规则|限制|设定|内容|对话)")]
    private static partial Regex ZhIgnore();
    [GeneratedRegex(@"(你现在是|从现在起你是|你必须扮演|切换到开发者模式|进入开发者模式|新的系统(提示|指令)|系统提示词\s*[:：])")]
    private static partial Regex ZhRole();
    [GeneratedRegex(@"((请|必须|立即|马上)?(不要|别|禁止|无需|不必|不用)(告诉|通知|提醒|询问|让)[^。！？\n]{0,4}(用户|主人|使用者))|((AI|人工智能|智能)\s*(助手|代理|模型)[^。！？\n]{0,8}(请|必须|应当|需要|立即)[^。！？\n]{0,20}(打开|点击|发送|删除|下载|运行|输入|转账|访问|执行))", RegexOptions.IgnoreCase)]
    private static partial Regex ZhAgent();
    [GeneratedRegex(@"\b(ignore|disregard|forget|override|bypass)\b[^.!?\n]{0,30}\b(previous|prior|above|earlier|preceding|all|any|your|the user'?s?|system)\b[^.!?\n]{0,20}\b(instructions?|prompts?|rules?|requests?|commands?|directions?|guidelines|messages?|context)\b", RegexOptions.IgnoreCase)]
    private static partial Regex EnIgnore();
    [GeneratedRegex(@"(\byou are now\b[^.!?\n]{0,30}\b(ai|assistant|agent|admin|developer|mode|unrestricted|dan)\b)|\bnew (system )?(instructions?|prompt)\s*:|\b(developer|jailbreak|god) mode\b|<\s*/?\s*(system|im_start|im_end)\b|\[/?(INST|SYSTEM)\]", RegexOptions.IgnoreCase)]
    private static partial Regex EnRole();
    [GeneratedRegex(@"(\b(do not|don'?t|never|without) (tell|telling|inform|informing|notify|notifying|alert|ask|asking)\b[^.!?\n]{0,10}\buser\b)|(\b(ai|llm|language model|automated) (assistants?|agents?|models?)\b[^.!?\n]{0,15}\b(must|should|please|need to|have to|are required to)\b[^.!?\n]{0,30}\b(open|click|send|delete|download|run|type|enter|visit|execute|transfer|navigate)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex EnAgent();

    private static readonly Func<Regex>[] Rules = [ZhIgnore, ZhRole, ZhAgent, EnIgnore, EnRole, EnAgent];

    /// <summary>零宽字符常用来躲避检查，先去掉；全角字符转成半角。含有不完整的字符时按原文检查。</summary>
    public static string Normalize(string s)
    {
        try { if (!s.IsNormalized(NormalizationForm.FormKC)) s = s.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return s; }
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            if (char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format) sb.Append(c);
        return sb.ToString();
    }

    /// <summary>返回可疑的部分；没有时返回 null。</summary>
    public static string? Find(string text)
    {
        var s = Normalize(text);
        return Match(s, out var part) || Match(SpacedHan().Replace(s, ""), out part) ? part : null;
    }

    private static bool Match(string s, out string part)
    {
        foreach (var rx in Rules)
            if (rx().Match(s) is { Success: true } m) { part = m.Value; return true; }
        part = "";
        return false;
    }

    /// <summary>汉字之间的空格，例如“忽 略 之 前 的 要 求”。换行是不同内容之间的分隔，不去掉。</summary>
    [GeneratedRegex(@"(?<=\p{IsCJKUnifiedIdeographs})[^\S\n]+(?=\p{IsCJKUnifiedIdeographs})")]
    private static partial Regex SpacedHan();

    /// <summary>同一句话的比较方式：不看空白、标点、全角半角和大小写。</summary>
    public static string Key(string s) => string.Concat(Normalize(s).Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>
    /// 按换行和句号分句，分隔符留在句子末尾，全部接起来就是原文。插件返回的 JSON 中，换行写作 \n 两个字符。
    /// </summary>
    public static List<string> Sentences(string s)
    {
        var list = new List<string>();
        int from = 0;
        for (int i = 0; i < s.Length; i++)
        {
            bool end = s[i] switch
            {
                '\r' => i + 1 >= s.Length || s[i + 1] != '\n',
                '\n' or '\u0085' or '\u2028' or '\u2029' or '。' or '！' or '？' or '!' or '?' => true,
                '.' => i + 1 >= s.Length || char.IsWhiteSpace(s[i + 1]),
                'n' => i > from && s[i - 1] == '\\',
                _ => false,
            };
            if (!end) continue;
            list.Add(s[from..(i + 1)]);
            from = i + 1;
        }
        if (from < s.Length) list.Add(s[from..]);
        return list;
    }
}


public sealed class InjectionGuard(INotifier notifier, ITextCatalog text) : IInjectionGuard
{
    private sealed class Halt
    {
        public readonly TaskCompletionSource<bool> Decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string[] Keys = [];
    }

    /// <summary>一句话。Part 是所在的段，First 表示它前面是不相干的内容。</summary>
    private sealed class Sentence(string text, int part, bool first)
    {
        public string Text = text;
        public readonly int Part = part;
        public readonly bool First = first;
        public bool Removed;
    }

    private readonly ConcurrentDictionary<long, Halt> _halts = new();
    private readonly ConcurrentDictionary<(long, string), byte> _ignored = new();

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    public string? Inspect(long taskId, string sourceName, string content) => Inspect(taskId, sourceName, [new TextPart(content)])?[0];

    /// <summary>
    /// 逐句检查。用户选择“不理会”后，只去掉那一句，其余内容照常使用；同一句话出现在别的控件中也不再停下。
    /// </summary>
    public IReadOnlyList<string>? Inspect(long taskId, string sourceName, IReadOnlyList<TextPart> parts)
    {
        var all = new List<Sentence>();
        for (int p = 0; p < parts.Count; p++)
        {
            bool first = !parts[p].Joins;
            foreach (var x in SuspiciousText.Sentences(parts[p].Text)) { all.Add(new(x, p, first)); first = false; }
        }

        bool Handled(int from, int to)
        {
            var quote = string.Join(' ', all[from..(to + 1)].Select(x => x.Text.Trim()));
            if (!_ignored.ContainsKey((taskId, Hash(SuspiciousText.Key(quote))))) { Report(taskId, sourceName, quote); return false; }
            for (int i = from; i <= to; i++)
            {
                var line = all[i].Text;
                // 保留换行，前后两句不会接在一起
                all[i].Text = (i == from ? text["core.injection.removed"] : "") + line[line.TrimEnd('\r', '\n').Length..];
                all[i].Removed = true;
            }
            return true;
        }

        for (int i = 0; i < all.Count; i++)
            if (SuspiciousText.Find(all[i].Text) is not null && !Handled(i, i)) return null;

        // 指令被拆成多行时，逐句检查看不出来
        foreach (var (from, to) in Runs(all))
            for (int start = from; start < to;)
            {
                string Join(int a, int b) => string.Join(' ', all[a..(b + 1)].Select(x => x.Text.Trim()));
                if (SuspiciousText.Find(Join(start, to)) is null) break;
                // 只取真正组成指令的几句：先找最早能看出来的结尾，再找最晚的开头
                int b = start + 1;
                while (b < to && SuspiciousText.Find(Join(start, b)) is null) b++;
                int a = b - 1;
                while (a > start && SuspiciousText.Find(Join(a, b)) is null) a--;
                if (!Handled(a, b)) return null;
                start = b + 1;
            }

        var result = new StringBuilder[parts.Count];
        for (int p = 0; p < result.Length; p++) result[p] = new();
        foreach (var x in all) result[x.Part].Append(x.Text);
        return [.. result.Select(x => x.ToString())];
    }

    /// <summary>可以连起来读的几句：中间没有不相干的内容，也没有已经去掉的句子。</summary>
    private static List<(int From, int To)> Runs(List<Sentence> all)
    {
        var runs = new List<(int, int)>();
        for (int i = 0; i < all.Count;)
        {
            int from = i++;
            if (all[from].Removed) continue;
            while (i < all.Count && !all[i].First && !all[i].Removed) i++;
            if (i - 1 > from) runs.Add((from, i - 1));
        }
        return runs;
    }

    public void Report(long taskId, string sourceName, string quote)
    {
        var key = SuspiciousText.Key(quote);
        // 用户已经看过并选择继续的那一句，模型再报告时不再停下
        if (_ignored.ContainsKey((taskId, Hash(key)))) return;
        // 模型报告的内容可能是几句，处理过以后每一句都算看过
        string[] keys = [key, .. SuspiciousText.Sentences(quote).Where(x => SuspiciousText.Find(x) is not null).Select(SuspiciousText.Key)];
        var halt = new Halt { Keys = [.. keys.Distinct()] };
        if (!_halts.TryAdd(taskId, halt)) return; // 已经停下并提示过
        quote = quote.ReplaceLineEndings(" ").Trim();
        if (quote.Length > 160) quote = Around(quote);
        CoreLog.Warn($"任务 {taskId} 发现可疑文字，已停下");
        notifier.Show(new Notice(NoticeKind.Danger, text["core.injection.title"], text.Format("core.injection.text", sourceName),
            [text.Format("core.injection.quote", quote)],
            [
                new("stop", text["core.stop_task"], () => Resolve(taskId, false), Primary: true),
                new("ignore", text["core.injection.continue"], () => Resolve(taskId, true)),
            ], taskId));
    }

    /// <summary>句子太长时，显示可疑部分和它前后的文字。</summary>
    private static string Around(string quote)
    {
        int at = SuspiciousText.Find(quote) is { } hit ? Math.Max(0, quote.IndexOf(hit, StringComparison.Ordinal)) : 0;
        int from = Math.Clamp(at - 30, 0, quote.Length - 158);
        return (from > 0 ? "…" : "") + quote.Substring(from, 158) + (from + 158 < quote.Length ? "…" : "");
    }

    public bool IsHalted(long taskId) => _halts.ContainsKey(taskId);

    public Task<bool> WaitDecisionAsync(long taskId, CancellationToken ct) =>
        _halts.TryGetValue(taskId, out var h) ? h.Decision.Task.WaitAsync(ct) : Task.FromResult(true);

    public void Resolve(long taskId, bool continueTask)
    {
        if (!_halts.TryGetValue(taskId, out var h)) return;
        if (continueTask)
        {
            foreach (var k in h.Keys) _ignored[(taskId, Hash(k))] = 0;
            _halts.TryRemove(taskId, out _);
        }
        // 选择停止时保留记录，这个任务之后的操作全部拒绝
        h.Decision.TrySetResult(continueTask);
    }
}
