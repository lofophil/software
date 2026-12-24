using System;
using System.Collections.Generic;
using System.Linq;
using SubtitleDisplay.Captions;
namespace SubtitleDisplay.Obs;

/// <summary>
/// --timing: one delay sample on its way to one page. It counts as painted once every character that the new words changed
/// has been in a painted row, whichever row that is. Rows that come later in a burst have to be painted as well.
/// Positions are those of the caption text (Cue.Start + index), as in the row ids.
/// </summary>
internal sealed class Receipt(string role, Said said, long seq, double at)
{
    readonly Cue cue = said.Cue;
    readonly HashSet<long> open = new();
    bool passed;
    public long Sample => cue.Sample;
    public int Rows => said.Rows;
    public long Seq => seq;
    public double At => at;

    /// <summary>What two versions of the text have in common at both ends, position by position.</summary>
    readonly record struct Same(long From, long Head, long Tail, long Shift)
    {
        public static Same Of(Cue a, Cue b)
        {
            if (a.Segment != b.Segment) return new(long.MaxValue, 0, long.MaxValue, 0);
            long from = Math.Max(a.Start, b.Start), endA = a.Start + a.Text.Length, endB = b.Start + b.Text.Length;
            if (from > endA || from > endB) return new(long.MaxValue, 0, long.MaxValue, 0);
            long head = from, room = Math.Min(endA, endB);
            while (head < room && a.Text[(int)(head - a.Start)] == b.Text[(int)(head - b.Start)]) head++;
            long tail = 0;
            while (tail < room - head && a.Text[^(int)(tail + 1)] == b.Text[^(int)(tail + 1)]) tail++;
            return new(from, head, endA - tail, endB - endA);
        }
        /// <summary>Where this character is in the other text, or null when it is not there any more.</summary>
        public long? Map(long position) => position >= From && position < Head ? position : position >= Tail ? position + Shift : null;
    }
    static bool Ink(Cue c, long position) => !char.IsWhiteSpace(c.Text[(int)(position - c.Start)]);
    static IEnumerable<(long From, long To)> RowsOf(Frame frame, string role, HashSet<string>? painted) =>
        from line in frame.Blocks.FirstOrDefault(b => b.Role == role)?.Lines ?? Array.Empty<Line>()
        where painted == null || painted.Contains(line.Id)
        let start = long.Parse(line.Id[(line.Id.LastIndexOf('-') + 1)..], System.Globalization.CultureInfo.InvariantCulture)
        select (start, start + line.Text.Length);

    /// <summary>Notes what changed against the words before. False: nothing of it is on the output.</summary>
    public bool Expect(Cue before, Frame frame)
    {
        var rows = RowsOf(frame, role, null).ToArray();
        if (rows.Length == 0) return false;
        long end = cue.Start + cue.Text.Length;
        var same = before.Text.Length == 0 ? new(long.MaxValue, 0, long.MaxValue, 0) : Same.Of(cue, before);
        // A correction in a row that has left the screen before is not shown again.
        for (long i = rows[0].From; i < end; i++) if (Ink(cue, i) && same.Map(i) == null) open.Add(i);
        if (open.Count > 0) return true;
        // Words were only taken away: what stands next to the gap has to be painted.
        for (long i = Math.Min(end, Math.Max(same.Head, rows[0].From + 1)) - 1; i >= rows[0].From; i--) if (Ink(cue, i)) { open.Add(i); return true; }
        for (long i = rows[0].From; i < end; i++) if (Ink(cue, i)) { open.Add(i); return true; }
        return false;
    }

    /// <summary>0 once everything has been painted, a reason when some of it never will be, null while it is still coming.</summary>
    public int? Look(Frame frame, HashSet<string> painted)
    {
        var now = (role == "en" ? frame.En : frame.Tr)?.Cue;
        var rows = RowsOf(frame, role, painted).ToArray();
        if (now == null || rows.Length == 0) return TimingTrace.Replaced;
        var same = Same.Of(cue, now);
        bool replaced = false;
        open.RemoveWhere(i =>
        {
            // Text in front of the present start was consumed, which only happens after it has scrolled out.
            if (cue.Segment == now.Segment && i < now.Start) { passed = true; return true; }
            if (same.Map(i) is not long position) { replaced = true; return true; }
            if (position < rows[0].From) { passed = true; return true; }
            return rows.Any(r => position >= r.From && position < r.To);
        });
        return replaced ? TimingTrace.Replaced : passed ? TimingTrace.Passed : open.Count == 0 ? 0 : null;
    }
}
