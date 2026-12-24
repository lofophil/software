using SubtitleDisplay.Captions;

// Three characters a row. The text shown before leaves its last row partly filled.
internal partial class Program
{
    static CaptionStream Narrow(int max) => new() { MaxLines = max, Wrap = text => TextUtil.Wrap(text, 3, part => part.Length) };
    static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(i => (char)('一' + i)));

    // Every added character is on screen at some tick, rows only move forward, and the last one is there in time.
    static (bool All, double Last, bool Forward) Play(CaptionStream s, string old, params (double At, string Text)[] steps)
    {
        for (int t = -1000; t <= 0; t += 25) s.Tick(new(old, 1, 0, 9000), t);     // completely shown before anything is added
        string full = steps[^1].Text;
        var seen = new HashSet<int>();
        double last = -1;
        long top = 0;
        bool forward = true;
        int step = -1;
        for (double t = steps[0].At; t <= steps[^1].At + 1000; t += 25)
        {
            while (step + 1 < steps.Length && steps[step + 1].At <= t) step++;
            s.Tick(new(steps[step].Text, 1, 0, 9000), t);
            foreach (var row in s.Rows()) for (int i = 0; i < row.Text.Length; i++) seen.Add((int)row.Id + i);
            long first = s.Rows().First().Id;
            forward &= first >= top;
            top = first;
            if (last < 0 && step == steps.Length - 1 && seen.Contains(full.Length - 1)) last = t - steps[^1].At;
        }
        return (Enumerable.Range(old.Length, full.Length - old.Length).All(seen.Contains), last, forward);
    }

    static void RowPace()
    {
        // A grown row plus one or two more is ordinary speech: AC2.1 allows 0.3 s including the way to the page. The same
        // limit for every number of rows, one included. 25 ms is the step of this clock.
        foreach (int max in new[] { 1, 2, 3, 4 })
            foreach (int rows in new[] { 1, 2 })
            {
                var r = Play(Narrow(max), Letters(max * 3 + 1), (100, Letters(max * 3 + 3 + rows * 3)));
                Check(r.All && r.Forward && r.Last is >= 0 and <= 125, $"D1 pace max={max} grown row + {rows} last={r.Last}");
            }
        foreach (int max in new[] { 1, 2, 4 })
            foreach (int rows in new[] { 3, 5, 10 })
            {
                var r = Play(Narrow(max), Letters(max * 3 + 1), (100, Letters(max * 3 + 3 + rows * 3)));
                Check(r.All && r.Forward && r.Last >= 0 && r.Last <= 600, $"D1 burst max={max} grown row + {rows} last={r.Last}");
            }
        // A second burst while the first one is still moving, also just before its limit. At most 10 rows are
        // waiting, so nothing may be jumped over.
        foreach (double gap in new double[] { 25, 250, 475, 500 })
        {
            var r = Play(Narrow(2), Letters(7), (100, Letters(24)), (100 + gap, Letters(39)));
            Check(r.All && r.Forward && r.Last >= 0 && r.Last <= 700, $"D1 overlapping bursts gap={gap} last={r.Last}");
        }
        // The row above is corrected while one more row arrives.
        var fix = Narrow(2);
        fix.Tick(new("甲乙丙丁戊己", 1, 0, 9000), 0);
        double shown = -1;
        for (double t = 100; t <= 900 && shown < 0; t += 25)
        {
            fix.Tick(new("甲丑丙丁戊己庚辛壬", 1, 0, 9000), t);
            if (fix.VisibleLines.Last() == "庚辛壬") shown = t - 100;
        }
        Check(shown is >= 0 and <= 125, $"D1 correction above plus one row last={shown}");
    }
}
