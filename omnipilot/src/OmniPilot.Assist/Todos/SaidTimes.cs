using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OmniPilot.Assist.Todos;

/// <summary>
/// 按原话核对一项任务的提醒日期。Day 不为空时能唯一确定；Fits 为 false 表示和原话不同，或者核对不了。
/// Quote 是原话中的时间，Clause 是它所在的半句。
/// </summary>
internal sealed record DayCheck(bool Fits, DateOnly? Day, string Quote, string Clause = "");

/// <summary>
/// 找出原话中的日期，用来核对模型换算的结果。紧挨“提醒”的日期最优先：“周五办读书会，周四提醒我”要在周四提醒。
/// 只认下面列出的说法，其他说法（“月底”“改天”）由用户在草稿上检查。
/// </summary>
internal sealed partial class SaidTimes
{
    /// <summary>一处日期。只写“周三”而今天就是周三时，今天和下周都说得通，所以可能有两个。</summary>
    private sealed record Mention(int At, int Length, string Text, DateOnly[] Days);

    private sealed class Clause(string text, List<Mention> days, bool endsSentence)
    {
        public readonly string Text = text;
        public readonly List<Mention> Days = days;
        public readonly bool EndsSentence = endsSentence;
        public bool Reminds;
    }

    /// <summary>Subject：提醒的事；Unclear：前面有几件带日期的事，说不清提醒的是哪一件。</summary>
    private sealed record Reminder(Mention Day, string Subject, bool OwnSubject, bool Unclear, string Quote, string Clause);

    private const string Number = "[0-9]+|[一二两三四五六七八九十]+";

    [GeneratedRegex(@"大后天|后天|明天|明早|明晚|今天|今早|今晚|今夜"
        + @"|(?<weeks>下+|这|本)?个?(?:周|星期|礼拜)(?<week>[一二三四五六日天])"
        + @"|(?<month>" + Number + @")月(?<day>" + Number + @")[日号]?|(?<![0-9月一二三四五六七八九十])(?<dom>" + Number + @")[日号]"
        + @"|(?<after>" + Number + @")天[以之]?后"
        + @"|\b(?:today|tonight|tomorrow|(?<en>(?:next|this)\s+)?(?<enday>mon|tues|wednes|thurs|fri|satur|sun)day)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Days();

    [GeneratedRegex(@"提醒|叫我|\bremind(er)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Remind();

    /// <summary>时刻和虚词，去掉以后剩下的才是要提醒的事。</summary>
    [GeneratedRegex(@"(?:" + Number + @"|半)(?:点|时)(?:半|整|一刻|(?:" + Number + @")分?)?|\d{1,2}[:：]\d{2}|早上|上午|中午|下午|傍晚|晚上|凌晨|前一天|当天|一下|一声|我们|到时候?|记得|\b(?:me|on|at|to|by|the|in|of|morning|afternoon|evening|night|noon|\d{1,2}\s*(?:am|pm))\b|[我在要请和的]", RegexOptions.IgnoreCase)]
    private static partial Regex Filler();

    private static readonly char[] Breaks = ['，', ',', '；', ';', '、', '。', '！', '!', '？', '?', '\n', '\r'];

    private readonly DateOnly _today;
    private readonly List<Clause> _clauses = [];
    private readonly List<Reminder> _reminders = [];

    public SaidTimes(string said, DateOnly today)
    {
        _today = today;
        for (int from = 0; from < said.Length;)
        {
            int to = said.IndexOfAny(Breaks, from);
            if (to < 0) to = said.Length;
            var text = said[from..to];
            if (text.Trim().Length > 0) _clauses.Add(new(text, Find(text), to < said.Length && "。！!？?\n\r".Contains(said[to])));
            from = to + 1;
        }
        for (int i = 0; i < _clauses.Count; i++) if (FindReminder(i) is { } r) { _reminders.Add(r); _clauses[i].Reminds = true; }
    }

    private static int Num(string s)
    {
        if (int.TryParse(s, CultureInfo.InvariantCulture, out var n)) return n;
        int total = 0, digit = 0;
        foreach (var c in s)
        {
            if (c == '十') { total += (digit == 0 ? 1 : digit) * 10; digit = 0; }
            else digit = c == '两' ? 2 : "一二三四五六七八九".IndexOf(c) + 1;
        }
        return total + digit;
    }

    private static DateOnly? Date(int y, int m, int d) => m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m) ? new(y, m, d) : null;

    /// <summary>这个说法是哪一天；今天之后的第一个。</summary>
    private DateOnly[] Resolve(Match m)
    {
        var s = m.Value.ToLowerInvariant();
        // 周一是一周的第一天
        var monday = _today.AddDays(-(((int)_today.DayOfWeek + 6) % 7));
        DateOnly[] Weekday(int day, int weeks, bool bare)
        {
            var d = monday.AddDays(day + 7 * weeks);
            if (!bare) return [d];
            return d == _today ? [d, d.AddDays(7)] : [d < _today ? d.AddDays(7) : d];
        }
        if (m.Groups["week"].Success)
        {
            var w = m.Groups["weeks"].Value;
            int day = m.Groups["week"].Value is "日" or "天" ? 6 : "一二三四五六".IndexOf(m.Groups["week"].Value, StringComparison.Ordinal);
            return Weekday(day, w.StartsWith('下') ? w.Length : 0, w.Length == 0);
        }
        if (m.Groups["enday"].Success)
        {
            int day = Array.IndexOf(["mon", "tues", "wednes", "thurs", "fri", "satur", "sun"], m.Groups["enday"].Value.ToLowerInvariant());
            // next Friday 有人指最近的周五，有人指下周的，不替用户决定
            var soon = Weekday(day, 0, true);
            return m.Groups["en"].Value.StartsWith("next", StringComparison.OrdinalIgnoreCase) ? [.. soon.Union(Weekday(day, 1, false))] : soon;
        }
        if (m.Groups["month"].Success)
        {
            int month = Num(m.Groups["month"].Value), day = Num(m.Groups["day"].Value);
            return Date(_today.Year, month, day) is { } d && d >= _today ? [d] : Date(_today.Year + 1, month, day) is { } next ? [next] : [];
        }
        if (m.Groups["dom"].Success)
        {
            int day = Num(m.Groups["dom"].Value);
            var first = new DateOnly(_today.Year, _today.Month, 1);
            return Date(first.Year, first.Month, day) is { } d && d >= _today ? [d] : Date(first.AddMonths(1).Year, first.AddMonths(1).Month, day) is { } next ? [next] : [];
        }
        if (m.Groups["after"].Success) return Num(m.Groups["after"].Value) is var n && n is > 0 and < 4000 ? [_today.AddDays(n)] : [];
        return [_today.AddDays(s switch { "大后天" => 3, "后天" => 2, "明天" or "明早" or "明晚" or "tomorrow" => 1, _ => 0 })];
    }

    private List<Mention> Find(string s) => [.. Days().Matches(s).Select(m => new Mention(m.Index, m.Length, m.Value, Resolve(m))).Where(m => m.Days.Length > 0)];

    private static string Core(string s) => string.Concat(Filler().Replace(Days().Replace(s, " "), " ").Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private Reminder? FindReminder(int i)
    {
        var c = _clauses[i];
        if (Remind().Match(c.Text) is not { Success: true } m || c.Days.Count == 0) return null;
        // “周五的读书会周四提醒我”：离“提醒”最近的、写在前面的日期；前面没有时用后面的第一个
        var day = c.Days.LastOrDefault(d => d.At < m.Index) ?? c.Days[0];
        var quote = day.At < m.Index ? day.Text + m.Value : m.Value + " " + day.Text;
        var subject = Core(c.Text[(m.Index + m.Length)..]);
        if (subject.Length == 0) subject = Core(c.Text[..m.Index]);
        if (subject.Length > 0)
        {
            // “周四提醒我确认地点，还要带书”：没有另写日期的后半句也算
            for (int j = i + 1; j < _clauses.Count && !_clauses[j - 1].EndsSentence && _clauses[j].Days.Count == 0; j++) subject += "\n" + Core(_clauses[j].Text);
            return new(day, subject, true, false, quote, c.Text);
        }
        // “周五办读书会，周四提醒我”：提醒的是前面说的事
        var before = _clauses[..i].Where(x => !x.Reminds).ToList();
        return new(day, string.Join('\n', before.Select(x => Core(x.Text))), false, before.Count(x => x.Days.Count > 0) > 1, quote, c.Text);
    }

    /// <summary>两段文字最长的相同部分有多长；太短的不算（汉字 2 个，字母 4 个）。</summary>
    private static int Overlap(string a, string b)
    {
        int best = 0;
        var last = new int[b.Length + 1];
        for (int i = 0; i < a.Length; i++)
        {
            var row = new int[b.Length + 1];
            for (int j = 0; j < b.Length; j++)
            {
                if (a[i] != b[j]) continue;
                int n = row[j + 1] = last[j] + 1;
                if (n > best && n >= (a.AsSpan(i - n + 1, n).IndexOfAnyExceptInRange('\0', '\u007f') >= 0 ? 2 : 4)) best = n;
            }
            last = row;
        }
        return best;
    }

    /// <summary>
    /// item：任务；word：模型写的原话中的时间词，可以没有；due：模型换算的日期；only：整理结果只有这一项。
    /// 返回 null 表示原话和结果都没有日期，不用核对。
    /// </summary>
    public DayCheck? Check(string item, string word, DateOnly? due, bool only)
    {
        var core = Core(item);
        DayCheck Of(Mention m, string quote, bool sure = true) =>
            due is { } d && m.Days.Contains(d) ? new(true, d, quote) : new(false, sure && m.Days.Length == 1 ? m.Days[0] : null, quote);

        // 一、这件事是不是写在提醒里
        var plain = _clauses.Where(c => !c.Reminds && c.Days.Count > 0).ToList();
        bool Whole(string s) => core.Length > 0 && s.Contains(core, StringComparison.Ordinal);
        var hits = _reminders.Select(r => (Reminder: r, Size: Overlap(core, r.Subject))).Where(x => x.Size > 0)
            // “周四提醒我买书，周五买书架”：整件事写在另一句有日期的话里，就不属于这个提醒
            .Where(x => !x.Reminder.OwnSubject || Whole(x.Reminder.Subject) || !plain.Any(c => Whole(Core(c.Text)))).ToList();
        if (hits.Count == 0 && only && _reminders.Count == 1) hits = [(_reminders[0], 1)];
        if (hits.Count > 0)
        {
            int most = hits.Max(x => x.Size);
            var top = hits.Where(x => x.Size == most).Select(x => x.Reminder).ToList();
            bool same = top.All(r => r.Day.Days.SequenceEqual(top[0].Day.Days));
            // 没有写提醒时间的事项保持没有时间，除非原话直接要求提醒
            if (due is null && !(same && !top[0].Unclear && (only || top[0].OwnSubject && Overlap(core, top[0].Subject.Split('\n')[0]) > 0))) return null;
            return same ? Of(top[0].Day, top[0].Quote, !top[0].Unclear) with { Clause = top[0].Clause } : top.Select(r => Of(r.Day, r.Quote, false)).OrderByDescending(x => x.Fits).First();
        }
        if (due is null) return null;

        // 二、模型写的时间词，要在原话中能找到
        var all = _clauses.SelectMany(c => c.Days).ToList();
        if (word.Length > 0 && Find(word) is [var w] && all.Any(m => m.Days.SequenceEqual(w.Days)))
        {
            // 原话要求在别的日子提醒，这一项又对不上任何一句话，不能确定
            bool found = plain.Any(c => Overlap(core, Core(c.Text)) > 0);
            return _reminders.Count == 0 || found ? Of(w, w.Text) : new(false, null, _reminders[0].Quote);
        }

        // 三、模型没有写时间词，看这件事在哪一句
        var own = plain.Select(c => (c, Size: Overlap(core, Core(c.Text)))).Where(x => x.Size > 0).OrderByDescending(x => x.Size).ToList();
        if (own.Count > 0 && (own.Count == 1 || own[0].Size > own[1].Size) && own[0].c.Days.Count == 1) return Of(own[0].c.Days[0], own[0].c.Days[0].Text);
        if (all.Count > 0 && all.All(m => m.Days.SequenceEqual(all[0].Days))) return Of(all[0], _reminders.Count > 0 ? _reminders[0].Quote : all[0].Text);
        return new(false, null, word.Length > 0 ? word : "");
    }

    /// <summary>原话只写了大致时间时使用的时刻，和给模型的说明相同；写了具体几点时返回 null。</summary>
    public static TimeOnly? Usual(string clause) =>
        Clock().IsMatch(clause) ? null : new(Regex.IsMatch(clause, "晚|tonight|evening", RegexOptions.IgnoreCase) ? 20 : Regex.IsMatch(clause, "下午|afternoon", RegexOptions.IgnoreCase) ? 15 : 9, 0);

    [GeneratedRegex(@"(?:" + Number + @"|半)[点时]|\d[:：]\d|\d\s*(?:am|pm)|\bat\s+\d", RegexOptions.IgnoreCase)] private static partial Regex Clock();

    /// <summary>今天起两周的日期和星期，写进给模型的说明。</summary>
    public static string Calendar(DateOnly today)
    {
        var zh = CultureInfo.GetCultureInfo("zh-CN");
        var sb = new StringBuilder();
        for (int i = 0; i < 14; i++) sb.Append(i == 0 ? "" : "、").Append(today.AddDays(i).ToString("yyyy-MM-dd ddd", zh)).Append(i switch { 0 => "（今天）", 1 => "（明天）", _ => "" });
        return sb.ToString();
    }
}
