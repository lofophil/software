using System;
using System.Collections.Generic;
using SubtitleDisplay.Reader;

namespace SubtitleDisplay.Captions
{
    // Independent cursor per output and language. Reflow never extends the cue deadline.
    internal sealed class CaptionStream
    {
        public delegate List<(int Start, int Length)> WrapFunc(string text);
        public WrapFunc? Wrap { get; set; }
        public int MaxLines { get; set; } = 2;
        public TimeSpan Hold { get; set; } = TimeSpan.FromSeconds(2);
        public Cue Cue { get; private set; } = new();
        List<(int Start, int Length)> lines = new();
        int end, from;
        long consumed;
        const double Step = 160;   // ms per row when only a few rows are waiting
        const double Quick = 100;  // up to two added rows: all of them within this time, which leaves 0.2 s for the way to the page
        double start, until, limit;
        bool dirty = true;
        /// <summary>Rows that the latest words added on this output. A row that only grew does not count.</summary>
        public int Added { get; private set; }
        public void Invalidate() => dirty = true;
        public IEnumerable<(long Id, string Text)> Rows()
        {
            for (int i = Math.Max(0, end - MaxLines); i < end; i++)
                yield return (Cue.Start + lines[i].Start, Cue.Text.Substring(lines[i].Start, lines[i].Length));
        }
        public List<string> VisibleLines
        {
            get { var result = new List<string>(); foreach (var row in Rows()) result.Add(row.Text); return result; }
        }
        public bool Tick(Cue cue, double now, bool attach = false)
        {
            if (cue.HideAt <= now) cue = new();
            bool changed = false;
            if (dirty || cue != Cue)
            {
                bool reset = cue.Segment != Cue.Segment || cue.Text.Length == 0 || Cue.Text.Length == 0;
                if (reset) consumed = cue.Start;
                bool reflow = dirty && cue == Cue;
                int skip = (int)Math.Clamp(consumed - cue.Start, 0, cue.Text.Length);
                if (skip > 0 && skip < cue.Text.Length && char.IsLowSurrogate(cue.Text[skip])) skip--;
                // A partially filled row can grow or be corrected. Count only rows
                // fully contained in the unchanged text already shown on this output.
                int shown = skip;
                if (!reset && end > 0)
                {
                    var last = lines[end - 1];
                    long old = cue.Start + skip - Cue.Start;
                    while (shown < cue.Text.Length && old >= 0 && old < last.Start + last.Length
                        && cue.Text[shown] == Cue.Text[(int)old]) { shown++; old++; }
                }
                Cue = cue; dirty = false; changed = true;
                var wrapped = Wrap != null && skip < cue.Text.Length ? Wrap(cue.Text[skip..]) : new List<(int Start, int Length)>();
                lines = wrapped.ConvertAll(x => (x.Start + skip, x.Length));
                int prior = 0;
                while (prior < lines.Count && lines[prior].Start + lines[prior].Length <= shown) prior++;
                int count = lines.Count - prior;
                // A row that grew is shown again from its first new word, but it is not an added row.
                bool grown = count > 0 && lines[prior].Start < shown;
                int added = grown ? count - 1 : count;
                if (!reflow) Added = added;
                if (added > 10) Log.Event(LogCode.Skip, added);
                if (attach || reflow || added > 10 || count <= (grown ? MaxLines : Math.Max(2, MaxLines))) { end = lines.Count; limit = 0; }
                else
                {
                    from = end = Math.Min(lines.Count, prior + MaxLines);
                    start = now;
                    // A new batch never postpones the limit of the one before it. The pace follows the rows that were
                    // added: up to two are ordinary speech and must be on the page within 0.3 s, also when only one row
                    // is shown at a time. More are a burst.
                    double latest = now + Math.Min(500, Hold.TotalMilliseconds / 2);
                    limit = limit > 0 && !reset ? Math.Min(limit, latest) : latest;
                    until = Math.Min(limit, now + (added <= 2 ? Quick : Step * (lines.Count - end)));
                }
            }
            else if (end < lines.Count)
            {
                int next = now >= until ? lines.Count : from + (int)((lines.Count - from) * (now - start) / (until - start));
                // When late, catch up over several ticks. Every row is on screen at least once.
                next = Math.Min(next, end + MaxLines);
                changed |= end != next; end = next;
                if (end == lines.Count) limit = 0;
            }
            if (end > MaxLines) consumed = Cue.Start + lines[end - MaxLines].Start;
            return changed;
        }
    }
}
