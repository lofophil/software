using SubtitleDisplay.Captions;
using SubtitleDisplay.Reader;

// A page that joins again, with or without reporting the loss first. The channel is followed by hand here;
// the scenarios "rejoin" and "rejoin-idle" do the same in a real WebView2.
internal partial class Program
{
    sealed class HandChannel
    {
        readonly JoinPolicy policy = new();
        readonly CaptionTimeline time = new();
        int generation;
        string raw = "";
        double received;
        Appended added;
        public string Lang = "en-US";
        public readonly HashSet<string> Seen = new();
        public string Text => time.Current.Text;
        public HandChannel() { policy.Navigate(0); Page("", 50); Join(100); }
        public void Look(double now)
        {
            bool found = policy.Live;
            time.Update(found ? "feed" + generation : null, found ? raw : "", Lang, now, 2000, found ? received : now, found ? policy.JoinedAt : null, added);
            foreach (int n in Track.Numbers(Text)) Seen.Add(n.ToString());
        }
        public void Page(string text, double now, Appended parts = default) { raw = text; added = parts; received = now; policy.Text(now, text.Length != 0); Look(now); }
        /// <summary>The watchdog gave up waiting and opened the page again. It starts empty.</summary>
        public void Open(double now) { raw = ""; generation++; policy.Navigate(now); Look(now); Page("", now + 50); }
        public bool Join(double now, bool look = true) { bool again = policy.Joined(now); if (again) generation++; if (look) Look(now); return again; }
        public void Lose(double now) { policy.Lost(now); generation++; Look(now); }
        public void Wait(double from, double to) { for (double t = from; t <= to; t += 25) Look(t); }
    }
    static string Said(params int[] numbers) => string.Join(" ", numbers.Select(n => $"Marker {n} we are reading together."));

    static void Rejoin()
    {
        foreach (bool reported in new[] { false, true })
            foreach (bool look in new[] { true, false })          // with and without a tick between the join and the text
            {
                var c = new HandChannel();
                c.Page(Said(10001), 1000); c.Wait(1025, 5000);
                if (reported) c.Lose(5000);
                bool again = c.Join(9000, look);
                c.Page(Said(10001, 10002, 10003), 9010); c.Wait(9025, 9500);
                bool hidden = !c.Seen.Contains("10002") && !c.Seen.Contains("10003");
                c.Page(Said(10001, 10002, 10003, 10004), 10000);
                Check(again && hidden && c.Text.Contains("10004") && !c.Text.Contains("10003"), $"AC1.3 rejoin reported={reported} tick={look}: outage not replayed, next sentence shown");
            }
        foreach (bool reported in new[] { false, true })
        {
            // Nobody spoke meanwhile and the page sends nothing: the next sentence is new, even when it arrives whole.
            var c = new HandChannel();
            c.Page(Said(10001), 1000); c.Wait(1025, 5000);
            if (reported) c.Lose(5000);
            c.Join(9000); c.Wait(9025, 10100);
            c.Page(Said(10001, 10002), 10200);
            Check(c.Text.Contains("10002") && !c.Text.Contains("10001"), $"AC1.3 rejoin reported={reported}, silent meanwhile: next sentence shown");
            // The same on a page that was empty: a single sentence is new, several are its history.
            c = new HandChannel(); c.Wait(125, 5000);
            if (reported) c.Lose(5000);
            c.Join(9000); c.Page(Said(10001), 9400);
            Check(c.Text.Contains("10001"), $"AC1.3 rejoin reported={reported}, empty page: first sentence shown");
            c = new HandChannel(); c.Wait(125, 5000);
            if (reported) c.Lose(5000);
            c.Join(9000); c.Page(Said(10001, 10002, 10003), 9010);
            Check(c.Text.Length == 0, $"AC1.3 rejoin reported={reported}, empty page: outage not replayed");
        }
        // A second join line while someone is speaking is no gap: nothing is hidden or lost.
        var live = new HandChannel();
        live.Page(Said(10001), 1000);
        bool gap = live.Join(1500);
        bool kept = live.Text.Contains("10001");
        live.Page(Said(10001, 10002), 1700);
        Check(!gap && kept && live.Text.Contains("10001") && live.Text.Contains("10002"), "AC1.3 second join line during speech changes nothing");
        // The first join after the text alone had already been taken as proof is not a rejoin either.
        var late = new JoinPolicy(); late.Navigate(0); late.Text(100, true); late.Text(700, true);
        Check(late.State == ChannelState.Assumed && !late.Joined(9000) && late.JoinedAt == 700, "AC1.3 late first join is no rejoin");
    }
}
