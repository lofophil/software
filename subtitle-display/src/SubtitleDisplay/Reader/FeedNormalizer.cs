using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using SubtitleDisplay.Captions;

namespace SubtitleDisplay.Reader;

// One input window per language. All offsets are UTF-16 indices on element boundaries.
internal sealed class FeedNormalizer
{
    string window = "";
    int used;
    bool initial = true, firstBatch, reattach, emptyBaseline;
    int since = -1;      // where the words begin that were shown after a rejoin, before any history came. -1: does not apply
    public int Rebases { get; private set; }
    public int Segment { get; private set; }
    public long Origin { get; private set; }
    public string Fresh => window[used..].TrimStart(" \n\t\r,.;:!?，。、；：！？".ToCharArray());
    public void Consume() => used = window.Length;
    /// <summary>The source was lost. Stays in force until the page itself writes something after joining again.</summary>
    public void Reattach() { if (!initial) { reattach = true; emptyBaseline = false; since = -1; Consume(); } }
    public void Reset() { initial = true; firstBatch = reattach = emptyBaseline = false; since = -1; window = ""; used = 0; Segment++; Origin = 0; }
    static readonly Regex Ends = new(@"[?!…。？！.]+[""'”’」』）)]*(?=\s|$|[\u2e80-\u9fff])\s*|[。？！…]+[""'”’」』）)]*\s*");
    static int[] Borders(string s) => Ends.Matches(s).Select(m => m.Index + m.Length).ToArray();
    static int[] Letters(string s) => StringInfo.ParseCombiningCharacters(s).Where(i => char.IsLetterOrDigit(s, i)).ToArray();
    record struct Token(string Word, int Start, int End);
    static Token[] Words(string text, int after = 0)
    {
        var list = new List<Token>();
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        for (int i = 0; i < starts.Length; i++)
        {
            int a = starts[i]; if (!char.IsLetterOrDigit(text, a)) continue;
            if (!TextUtil.IsCjk(text[a]))
                while (i + 1 < starts.Length && char.IsLetterOrDigit(text, starts[i + 1]) && !TextUtil.IsCjk(text[starts[i + 1]])) i++;
            int b = i + 1 < starts.Length ? starts[i + 1] : text.Length;
            if (b > after) list.Add(new(text[a..b].ToLowerInvariant(), a, b));
        }
        return list.TakeLast(200).ToArray();
    }
    static double Cost(string a, string b)
    {
        if (a == b) return 0;
        if (a.Length == 1 && b.Length == 1) return 1.2;
        if (Math.Max(a.Length, b.Length) > 40) return 1.8;
        Span<int> row = stackalloc int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) row[j] = j;
        foreach (char c in a)
        {
            int diag = row[0]++;
            for (int j = 1; j <= b.Length; j++)
            {
                int old = row[j]; row[j] = Math.Min(Math.Min(old, row[j - 1]) + 1, diag + (c == b[j - 1] ? 0 : 1)); diag = old;
            }
        }
        return .2 + 1.8 * row[^1] / Math.Max(a.Length, b.Length);
    }
    static double[] Distance(IEnumerable<Token> a, Token[] b, bool similarity = false)
    {
        var row = new double[b.Length + 1];
        if (!similarity) for (int j = 0; j < row.Length; j++) row[j] = j;
        foreach (var x in a)
        {
            double diag = row[0]; if (!similarity) row[0]++;
            for (int j = 1; j <= b.Length; j++)
            {
                double old = row[j], cost = Cost(x.Word, b[j - 1].Word);
                row[j] = similarity ? Math.Max(Math.Max(old, row[j - 1]), diag + 1 - cost / 2) : Math.Min(Math.Min(old, row[j - 1]) + 1, diag + cost);
                diag = old;
            }
        }
        return row;
    }
    static bool Similar(string x, string y)
    {
        var a = Words(x); return a.Length > 0 && Distance(a, Words(y).Take(a.Length + 3).ToArray(), true)[^1] >= a.Length * .5;
    }
    static int Align(Token[] a, int consumed, Token[] b)
    {
        if (b.Length == 0 || consumed <= 0) return 0;
        int k = a.Count(t => t.Start < consumed);
        var left = Distance(a.Take(k), b);
        var right = Distance(a.Skip(k).Reverse(), b.Reverse().ToArray());
        int best = 0;
        for (int j = 1; j <= b.Length; j++) if (left[j] + right[b.Length - j] + 1e-9 < left[best] + right[b.Length - best]) best = j;
        return best == 0 ? b[0].Start : b[best - 1].End;
    }
    static int[] Prefixes(string prefix, string text)
    {
        string s = prefix + "\0" + text;
        int[] z = new int[s.Length];
        for (int i = 1, l = 0, r = 0; i < s.Length; i++)
        {
            if (i < r) z[i] = Math.Min(r - i, z[i - l]);
            while (i + z[i] < s.Length && s[z[i]] == s[i + z[i]]) z[i]++;
            if (i + z[i] > r) { l = i; r = i + z[i]; }
        }
        return z[(prefix.Length + 1)..];
    }
    static string Fold(string s, int[] indices) => new(indices.Select(i => char.ToLowerInvariant(s[i])).ToArray());
    bool IncludesPreviousTail(string raw)
    {
        var letters = Letters(window);
        if (letters.Length == 0) return false;
        var matches = Prefixes(Fold(raw, Letters(raw)), Fold(window, letters));
        var starts = Borders(window).Prepend(0).ToHashSet();
        for (int i = 0; i < letters.Length; i++)
            if (i + matches[i] == letters.Length && (i == 0 || starts.Contains(letters[i]))) return true;
        return false;
    }
    /// <summary>
    /// Speech is added at the end. When whole sentences appear in front of the words shown since the rejoin, they are
    /// the history arriving late. Returns where the known words begin in the new text.
    /// </summary>
    int? Inserted(string raw)
    {
        if (since < 0 || since >= window.Length) return null;
        string known = Fold(window[since..], Letters(window[since..]));
        if (known.Length < 4) return null;
        int from = Borders(window[..since]).LastOrDefault(b => b < since);
        string before = Fold(window[from..since], Letters(window[from..since]));
        var letters = Letters(raw); string all = Fold(raw, letters);
        int at = all.IndexOf(before, StringComparison.Ordinal);
        at = at < 0 ? 0 : at + before.Length;                     // not found: the sentence before the gap has left the page
        var borders = Borders(raw);
        int hit = all.IndexOf(known, at, StringComparison.Ordinal);
        if (hit == at) return null;
        while (hit > at && !borders.Contains(letters[hit])) hit = all.IndexOf(known, hit + 1, StringComparison.Ordinal);
        return hit > at ? letters[hit] : null;
    }
    (int Cut, int Match, int Offset)? Locate(string raw)
    {
        var ii = Letters(window); var old = Fold(window, ii);
        var starts = Borders(window).Where(i => i < window.Length).Prepend(0).ToHashSet(); int tail = starts.Max();
        foreach (int q in Borders(raw).Prepend(0).Take(3))
        {
            string part = raw[q..], f = Fold(part, Letters(part));
            if (f.Length == 0 || ii.Length == 0) continue;
            if (q == 0 && f.StartsWith(old, StringComparison.Ordinal)) return (0, old.Length, 0);
            var z = Prefixes(f, old); var score = new int[f.Length + 1];
            for (int j = 0; j < f.Length; j++) score[j + 1] = score[j] + (TextUtil.IsCjk(f[j]) ? 2 : 1);
            int best = -1, cut = 0;
            for (int d = 0; d < ii.Length; d++)
            {
                int m = z[d], pos = ii[d], s = score[m]; if (m < best || m == 0 && d > 0) continue;
                bool full = d + m == ii.Length;
                bool ok = d == 0 && q == 0 ? s >= 16 || (full || ii[m] >= tail) && (s >= 8 || full || Similar(window, part))
                    : starts.Contains(pos) ? full || s >= 8
                    : TextUtil.IsCjk(window[pos]) || !char.IsLetterOrDigit(window[pos - 1]) ? s >= 16 : s >= 24;
                if (ok) { best = m; cut = d == 0 ? 0 : pos; }
            }
            if (best >= 0) return (cut, best, q);
        }
        if (tail > 0 && Similar(window[tail..], raw)) return (tail, 0, 0);
        return null;
    }
    int Map(string raw, int cut, int m, int q)
    {
        string a = window[cut..], b = raw[q..];
        int[] x = Letters(a), y = Letters(b);
        int same = m < x.Length ? x[m] : a.Length, next = m < y.Length ? y[m] : b.Length;
        int k = used - cut;
        if (k <= 0)
        {
            int lo = Math.Max(0, cut - q);
            return k == 0 ? q : Align(Words(window[lo..cut]), used - lo, Words(raw[..q]));
        }
        if (k <= same && m > 0)
        {
            int j = x.Count(i => i < k);
            return q + (j == 0 ? 0 : y[j - 1] + StringInfo.GetNextTextElementLength(b.AsSpan(y[j - 1])));
        }
        var nt = Words(b, next);
        return nt.Length == 0 ? raw.Length : q + Align(Words(a, same), k, nt);
    }
    // A sentence that is already complete when the join arrives cannot have been said after it.
    const double WithJoin = 100;
    // How long a page is given to answer (first join time-out in JoinPolicy). Silent for longer: nothing was left to fill in.
    const double Answer = 10000;
    /// <summary>
    /// age: milliseconds from the join to the arrival of this text. Negative: received before the join.
    /// added: new paragraphs behind ones that stayed on the page.
    /// </summary>
    public bool Push(string raw, double age = 0, Appended added = default)
    {
        raw = raw.Trim();
        if (!initial && !reattach && raw == window) return false;
        var elements = StringInfo.ParseCombiningCharacters(raw);
        if (elements.Length > 5600) raw = raw[elements[^5600]..];
        if (initial) { initial = false; window = raw; used = raw.Length; firstBatch = used == 0; return false; }
        // Only a found snapshot can get here. Keep the old window for a late
        // history fill, but an observed empty page is itself a valid baseline.
        if (reattach && raw.Length == 0) { emptyBaseline = true; return false; }
        // Looking at the old text again proves nothing. Only text that came after the join is the page's answer.
        // What follows is new, so sentences that turn up in front of it later are the history arriving late.
        if (raw == window) { emptyBaseline = false; if (age >= 0) { reattach = false; since = window.Length; } return false; }
        var before = Fresh;
        if (raw.Length == 0) { window = ""; used = 0; Origin = 0; Segment++; return true; }
        bool refill = emptyBaseline;       // the page was seen empty: this text is a snapshot, not an addition
        if (emptyBaseline)
        {
            emptyBaseline = false;
            // A common opening ("Marker", "第", etc.) is not evidence of
            // history. Require the previous tail, not just a fuzzy prefix.
            if (!IncludesPreviousTail(raw))
            {
                window = ""; used = 0; Origin = 0; Segment++;
                reattach = false; firstBatch = true;
            }
        }
        if (window.Length == 0)
        {
            var borders = Borders(raw);
            bool history = !reattach && firstBatch && (borders.Length > 1 || borders.Length == 1 && borders[0] < raw.Length);
            used = history ? borders[^1] : 0;
            since = refill && !history ? 0 : -1;
        }
        else if (!raw.StartsWith(window, StringComparison.Ordinal) && !reattach && Inserted(raw) is int known)
        {
            // Rows are numbered from Origin. The words on screen keep their numbers.
            Origin += since - known;
            used = Math.Min(raw.Length, known + Math.Max(0, used - since)); since = -1;
        }
        else if (!raw.StartsWith(window, StringComparison.Ordinal))
        {
            if (Locate(raw) is { } h)
            {
                used = Map(raw, h.Cut, h.Match, h.Offset);
                int cut = Math.Max(0, h.Cut - h.Offset);
                Origin += cut;
                since = since >= cut ? since - cut : -1;
            }
            else { Rebases++; Segment++; Origin = 0; used = 0; since = -1; }
        }
        if (reattach)
        {
            // The first text after a rejoin, counted from where this channel stopped reading. Speech comes one piece at a
            // time, a backlog comes as several at once. A piece is a paragraph if the page kept the older ones, otherwise a
            // finished sentence. How long the words are plays no part. A single piece may be either; it is shown, because
            // new words must not be lost. So one sentence of the outage can appear late, and two that were really said
            // within the same update are taken for history.
            var ends = Borders(raw);
            // Counted from the first new word: the space after the old sentence is not a sentence of its own.
            int said = ends.LastOrDefault(), start = Letters(raw).Where(i => i >= used).DefaultIfEmpty(raw.Length).First();
            int known = raw.Length - (added.Count > 0 ? added.Length : 0);
            int pieces = added.Count + ends.Count(b => b > start && b <= known);
            bool history = age <= WithJoin || pieces >= 2 && (refill || age < Answer);
            if (history) used = Math.Max(used, said);
            since = history ? -1 : start;
        }
        reattach &= age < 0;
        firstBatch = false;
        window = raw;
        return before != Fresh;
    }
    public long Start => Origin + window.Length - Fresh.Length;
}
