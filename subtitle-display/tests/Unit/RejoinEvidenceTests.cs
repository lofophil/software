using SubtitleDisplay.Reader;

// What counts as history after a rejoin. New words must appear at once and the outage must stay hidden, whatever the
// delay. "translation": only that channel is cut while the other one goes on. "both": both are. reload: the page was
// opened again and starts empty; otherwise it still shows the old text.
internal partial class Program
{
    static string Sentences(bool cn, params int[] numbers) =>
        cn ? string.Concat(numbers.Select(n => $"第{n}句我们今天一起阅读。")) : Said(numbers);

    static void RejoinEvidence()
    {
        foreach (string cut in new[] { "translation", "both" })
        foreach (bool reload in new[] { false, true })
        {
            (HandChannel Page, bool Cn, bool Hit)[] Start()
            {
                var all = new[] { (Page: new HandChannel(), Cn: false, Hit: cut == "both"), (Page: new HandChannel { Lang = "zh-Hans" }, Cn: true, Hit: true) };
                foreach (var (page, cn, hit) in all)
                {
                    page.Page(Sentences(cn, 10001), 1000); page.Wait(1025, 5000);
                    if (!hit) { page.Wait(5025, 9000); continue; }
                    page.Lose(5000); page.Wait(5025, 8875);
                    if (reload) page.Open(8900);
                    page.Join(9000);
                }
                return all;
            }
            string Name(bool cn) => $"rejoin {cut} {(cn ? "zh" : "en")} reload={reload}";

            // A whole new sentence, nobody spoke meanwhile. The channel that was not cut goes on as well.
            foreach (int delay in new[] { 400, 900, 1100, 1500, 4000 })
                foreach (var (page, cn, hit) in Start())
                {
                    int[] old = reload && hit ? Array.Empty<int>() : new[] { 10001 };
                    page.Wait(9025, 9000 + delay - 25);
                    page.Page(Sentences(cn, old.Append(10002).ToArray()), 9000 + delay);
                    bool shown = page.Text.Contains("10002") && !page.Text.Contains("10001");
                    page.Wait(9025 + delay, 12000 + delay);
                    page.Page(Sentences(cn, old.Concat(new[] { 10002, 10003 }).ToArray()), 12000 + delay);
                    Check(shown && page.Text.Contains("10003") && !page.Text.Contains("10002"), $"{Name(cn)}: new sentence after {delay} ms is shown");
                }

            // Two sentences from the outage arrive as history, early or late.
            foreach (int delay in new[] { 10, 400, 900, 1100, 1500, 3000 })
                foreach (var (page, cn, hit) in Start())
                {
                    if (!hit) continue;
                    page.Wait(9025, 9000 + delay - 25);
                    page.Page(Sentences(cn, 10001, 10002, 10003), 9000 + delay); page.Wait(9025 + delay, 13000);
                    bool hidden = !page.Seen.Contains("10002") && !page.Seen.Contains("10003");
                    page.Page(Sentences(cn, 10001, 10002, 10003, 10004), 13025);
                    Check(hidden && page.Text.Contains("10004") && !page.Text.Contains("10003"), $"{Name(cn)}: history after {delay} ms stays hidden, next sentence shown");
                }

            // New words first, then the history appears in front of them.
            foreach (var (page, cn, hit) in Start())
            {
                if (!hit) continue;
                int[] old = reload ? Array.Empty<int>() : new[] { 10001 };
                page.Wait(9025, 9375);
                page.Page(Sentences(cn, old.Append(10004).ToArray()), 9400); page.Wait(9425, 10075);
                bool first = page.Text.Contains("10004");
                page.Page(Sentences(cn, 10001, 10002, 10003, 10004), 10100); page.Wait(10125, 10500);
                bool kept = page.Text.Contains("10004") && !page.Seen.Contains("10002") && !page.Seen.Contains("10003");
                page.Page(Sentences(cn, 10001, 10002, 10003, 10004, 10005), 10600);
                Check(first && kept && page.Text.Contains("10005") && !page.Seen.Contains("10003"), $"{Name(cn)}: history arriving behind new words stays hidden");
            }
        }

        // Short sentences say no more about their age than long ones: "It is 10002." twice, at any time after the join.
        static string Short(bool cn, params int[] numbers) => cn ? string.Concat(numbers.Select(n => $"是{n}。")) : string.Join(" ", numbers.Select(n => $"It is {n}."));
        foreach (string cut in new[] { "translation", "both" })
        foreach (bool reload in new[] { false, true })
        foreach (bool cn in cut == "both" ? new[] { false, true } : new[] { true })
        {
            HandChannel Back()
            {
                var page = new HandChannel { Lang = cn ? "zh-Hans" : "en-US" };
                page.Page(Short(cn, 10001), 1000); page.Wait(1025, 5000); page.Lose(5000); page.Wait(5025, 8875);
                if (reload) page.Open(8900);
                page.Join(9000); return page;
            }
            string name = $"rejoin {cut} {(cn ? "zh" : "en")} reload={reload}";
            foreach (int delay in new[] { 10, 400, 900, 1100, 1500, 3000, 6000 })
            {
                var c = Back(); c.Wait(9025, 8975 + delay);
                c.Page(Short(cn, 10001, 10002, 10003), 9000 + delay); c.Wait(9025 + delay, 11500 + delay);
                bool hidden = !c.Seen.Contains("10002") && !c.Seen.Contains("10003");
                c.Page(Short(cn, 10001, 10002, 10003, 10004), 11525 + delay);
                Check(hidden && c.Text.Contains("10004") && !c.Text.Contains("10003"), $"{name}: short history after {delay} ms hidden, next sentence shown");
            }
            // The old end and the first new sentence in one snapshot.
            foreach (int delay in new[] { 400, 900, 1500, 4000 })
            {
                var c = Back(); c.Wait(9025, 8975 + delay);
                c.Page(Short(cn, 10001, 10002), 9000 + delay);
                bool shown = c.Text.Contains("10002") && !c.Text.Contains("10001");
                c.Wait(9025 + delay, 9800 + delay); c.Page(Short(cn, 10001, 10002, 10003), 9825 + delay);
                Check(shown && c.Text.Contains("10003") && c.Text.Contains("10002") && !c.Text.Contains("10001"), $"{name}: old end and new sentence together after {delay} ms");
                // The old end first, the new sentence later.
                c = Back(); c.Wait(9025, 8975 + delay);
                c.Page(Short(cn, 10001), 9000 + delay); bool quiet = c.Text == ""; c.Wait(9025 + delay, 9300 + delay);
                c.Page(Short(cn, 10001, 10002), 9325 + delay);
                Check(quiet && c.Text.Contains("10002") && !c.Text.Contains("10001"), $"{name}: old end after {delay} ms, new sentence later");
                // Then the outage is filled in between the two.
                c.Wait(9350 + delay, 9600 + delay); c.Page(Short(cn, 10001, 10005, 10006, 10002), 9625 + delay); c.Wait(9650 + delay, 9900 + delay);
                Check(c.Text.Contains("10002") && !c.Seen.Contains("10005") && !c.Seen.Contains("10006"), $"{name}: outage filled in behind the new sentence stays hidden");
            }
        }
        // The page keeps its paragraphs: each new one is a piece, whatever its sentences and its punctuation.
        foreach (bool cn in new[] { false, true })
        {
            HandChannel Kept() { var page = new HandChannel(); page.Page(Short(cn, 10001), 1000); page.Wait(1025, 5000); page.Lose(5000); page.Join(9000); page.Wait(9025, 9400); return page; }
            string two = Short(cn, 10002, 10003);
            var c = Kept(); c.Page(Short(cn, 10001) + " " + two, 9425, new(1, two.Length));
            Check(c.Text.Contains("10002") && c.Text.Contains("10003"), $"rejoin cn={cn}: one new paragraph with two sentences is speech");
            c = Kept(); c.Page(Short(cn, 10001) + " " + two, 9425, new(2, two.Length)); c.Wait(9450, 9900);
            Check(!c.Seen.Contains("10002") && !c.Seen.Contains("10003"), $"rejoin cn={cn}: two new paragraphs are history");
            c = Kept(); c.Page(Short(cn, 10001, 10002) + " " + Short(cn, 10003), 9425, new(1, Short(cn, 10003).Length)); c.Wait(9450, 9900);
            Check(!c.Seen.Contains("10002") && !c.Seen.Contains("10003"), $"rejoin cn={cn}: the old paragraph grew by a sentence and a new one came: history");
        }

        foreach (bool cn in new[] { false, true })
        {
            HandChannel Cut(string text)
            {
                var page = new HandChannel(); page.Page(text, 1000); page.Wait(1025, 5000); page.Lose(5000); return page;
            }
            // The page wrote the same text again after joining: that was its answer. Two sentences at once are then new.
            var c = Cut(Sentences(cn, 10001)); c.Join(9000);
            c.Page(Sentences(cn, 10001), 9020); c.Wait(9025, 9900); c.Page(Sentences(cn, 10001, 10002, 10003), 9925);
            Check(c.Text.Contains("10002") && c.Text.Contains("10003"), $"rejoin cn={cn}: confirmed baseline, two new sentences shown");
            // Long after the join there was time enough to say both.
            c = Cut(Sentences(cn, 10001)); c.Join(9000); c.Wait(9025, 29000);
            c.Page(Sentences(cn, 10001, 10002, 10003), 29025);
            Check(c.Text.Contains("10002") && c.Text.Contains("10003"), $"rejoin cn={cn}: two sentences long after the join are speech");
            // Text that reached the page before its join line is history as well, and does not end the waiting.
            c = Cut(Sentences(cn, 10001));
            c.Page(Sentences(cn, 10001, 10002), 8990); c.Join(9000); c.Wait(9025, 9375);
            bool quiet = !c.Seen.Contains("10002");
            c.Page(Sentences(cn, 10001, 10002, 10003), 9400);
            Check(quiet && c.Text.Contains("10003") && !c.Seen.Contains("10002"), $"rejoin cn={cn}: text before the join line is history");
            // A sentence that was cut off and goes on: only the rest is new.
            c = Cut(cn ? "第10001句我们今天" : "Marker 10001 we are"); c.Join(9000); c.Wait(9025, 9375);
            c.Page(Sentences(cn, 10001), 9400);
            Check(c.Text.Length > 0 && !c.Text.Contains("10001"), $"rejoin cn={cn}: the rest of a cut sentence is shown");
        }
    }

    // ui_spec 5.2: "loading slowly" goes on until the page answers, fails to open or the user starts over.
    static void SlowState()
    {
        static (JoinPolicy, double) Slow()
        {
            var p = new JoinPolicy(); p.Navigate(0);
            double t = 0;
            for (; p.State != ChannelState.Slow && t < 60000; t += 1000) { p.Progress(t); p.Due(t); }
            return (p, t);
        }
        var (page, now) = Slow();
        Check(page.State == ChannelState.Slow && now is >= 40000 and <= 43000, $"AT5-11 slow after {now} ms");
        page.Navigate(now);
        bool stays = page.State == ChannelState.Slow;
        for (int i = 0; i < 20; i++, now += 1000) { page.Progress(now); page.Due(now); stays &= page.State == ChannelState.Slow; }
        Check(stays && page.Waited(now) >= 60000, "AT5-11 slow stays during the next try, waiting time goes on");
        page.Text(now, false);
        Check(page.State == ChannelState.Joining, "AT5-11 the page answered");
        page.Joined(now + 100);
        Check(page.State == ChannelState.Joined && page.Waited(now + 200) == 0, "AT5-11 joined");
        (page, now) = Slow(); page.Failed(now);
        Check(page.State == ChannelState.Failed, "AT5-11 the page no longer opens");
        (page, now) = Slow(); page.Wake(now, true);
        Check(page.State == ChannelState.Joining, "AT5-11 the user starts over");
    }
}
