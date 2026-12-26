using SubtitleDisplay;
using SubtitleDisplay.Reader;

// "Read directly" showed nothing on the real site although the page was connected (reported 2026-12-24).
internal partial class Program
{
    static void PageAddress()
    {
        const string open = "https://app.sunflowerai.io/caption/TEST01/en-US?lines=0";
        const string settings = "&bg=true&color=51.5%2C0%2C100&size=1&width=true&font=ar-one-sans&green=false";
        foreach (var (actual, same) in new[]
        {
            (open, true), (open + settings, true), ("https://app.sunflowerai.io/caption/TEST01/en-US?bg=true&lines=2", true), ("https://app.sunflowerai.io/caption/TEST01/en-US/", true),
            ("https://app.sunflowerai.io/caption/TEST01/zh-Hans?lines=0", false), ("https://app.sunflowerai.io/caption/TEST02/en-US?lines=0", false),
            ("https://app.sunflowerai.io/speaker/TEST01", false), ("https://app.sunflowerai.io.invalid/caption/TEST01/en-US?lines=0", false),
            ("http://app.sunflowerai.io/caption/TEST01/en-US?lines=0", false), 
            ("https://user" + "@" + "app.sunflowerai.io/caption/TEST01/en-US", false), // a user name in the address; in parts, because in one piece it reads like an e-mail address
            ("about:blank", false), ("", false)
        }) Check(PageUrl.Same(open, actual) == same, $"page address {(same ? "accepted" : "refused")}: {actual}");
        const string test = "http://127.0.0.1:28266/caption?room=TEST01&lang=en-US";
        Check(PageUrl.Same(test, test + settings) && !PageUrl.Same(test, test.Replace("en-US", "zh-Hans")) && !PageUrl.Same(test, test.Replace("TEST01", "TEST02")), "page address of the test page");
    }

    static void SilentChannel()
    {
        const double never = double.NegativeInfinity;
        // Both pages are connected. The browser shows a new word every 500 ms from 1000 on. en / tr: when the hidden page brings words.
        static (SourceSelector S, SourceChoice Last, double? At) Run(DisplayMode mode, Func<double, double> en, Func<double, double> tr, double until, bool speech = true, bool sameRoom = true)
        {
            var s = new SourceSelector(); SourceChoice last = default; double? at = null;
            for (double t = 0; t <= until; t += 25)
            {
                int words = speech && t >= 1000 ? (int)(t / 500) : 0;
                last = s.Look(mode, true, true, en(t), tr(t), sameRoom, "word " + words, "词" + words, t);
                if (last.Browser) at ??= t;
            }
            return (s, last, at);
        }
        static double Live(double t) => t < 1500 ? double.NegativeInfinity : t - t % 500;
        foreach (var mode in Enum.GetValues<DisplayMode>())
        {
            var r = Run(mode, _ => never, _ => never, 15000);
            Check(r.Last.Browser && !r.Last.Healthy && r.S.Silent && r.At is >= 8000 and <= 10000, $"silent {mode}: browser read instead after {r.At} ms, not healthy");
            r = Run(mode, Live, Live, 60000);
            Check(r.At == null && r.Last.Healthy && !r.S.Silent, $"silent {mode}: a working channel is kept");
            r = Run(mode, _ => never, _ => never, 60000, speech: false);
            Check(r.At == null && r.Last.Healthy, $"silent {mode}: nobody speaks, nothing changes");
            r = Run(mode, _ => never, _ => never, 60000, sameRoom: false);
            Check(r.At == null && r.Last.Healthy, $"silent {mode}: another room in the browser proves nothing");
        }
        foreach (string lang in new[] { "en", "zh" })
        {
            Loc.Apply(lang);
            Check(new[] { "Ss_Silent", "Sf_Silent", "Sf_SilentFallback", "St_NoWords", "St_WordsAt" }.All(k => Loc.Get(k) != k && Loc.Get(k) != ""), "silent: texts " + lang);
        }
        Loc.Apply("zh");
        // One language silent, the other one works: never mixed with the browser.
        var one = Run(DisplayMode.Both, Live, _ => never, 30000);
        Check(one.At == null && one.Last.English && !one.Last.Translation && !one.Last.Healthy, "silent translation: English goes on, status not healthy");
        // Whole sentences only, every 7 s, while the browser shows each word. That is slow, not silent.
        var slow = Run(DisplayMode.Both, t => t < 7000 ? never : t - t % 7000, t => t < 7000 ? never : t - t % 7000, 120000);
        Check(slow.At == null, "silent: finished sentences every 7 s are enough");
        // It stops after having worked, and comes back.
        var s2 = Run(DisplayMode.Both, t => Live(Math.Min(t, 10000)), t => Live(Math.Min(t, 10000)), 40000);
        Check(s2.At is >= 30000 and <= 34000 && s2.Last.Browser, $"silent after having worked: browser after {s2.At} ms");
        var back = s2.S.Look(DisplayMode.Both, true, true, 40010, 40010, true, "word 81", "词81", 40025);
        Check(back.English && back.Translation && !back.Browser && back.Healthy && !s2.S.Silent, "silent: used again as soon as it brings words");
        // The browser is closed: the hidden page is all there is.
        s2 = Run(DisplayMode.Both, _ => never, _ => never, 15000);
        var alone = s2.S.Look(DisplayMode.Both, true, true, never, never, false, null, null, 15025);
        Check(alone.English && alone.Translation && s2.S.Silent, "silent without a browser: channel stays in use, still marked");
        // A window that was restored shows one jump, then a long pause.
        var jump = new SourceSelector(); bool moved = false;
        for (double t = 0; t <= 90000; t += 25) moved |= jump.Look(DisplayMode.Both, true, true, never, never, true, t < 5000 ? "a" : t < 65000 ? "b" : "c", "x", t).Browser;
        Check(!moved, "silent: single changes far apart prove nothing");
    }

    static void StoppedNetwork()
    {
        // The site is asked at the times the real timer would ask. stop: from then on nothing answers.
        static double? Noticed(double stop, double words, bool refused = false, bool everAnswered = true)
        {
            var link = new LinkCheck(); double done = -1, again = -1; bool answer = false;
            for (double t = 0; t <= 60000; t += 25)
            {
                if (done >= 0 && t >= done) { link.End(t, answer, words); done = -1; if (link.Down) return t - stop; if (!answer) again = t + LinkCheck.Again + 25; }
                if (t % 1000 != 0 && t != again || !link.Begin(t, words)) continue;
                answer = everAnswered && t < stop; done = t + (answer ? 50 : refused ? 5 : LinkCheck.Limit);
            }
            return null;
        }
        var delays = Enumerable.Range(0, 40).Select(i => Noticed(20000 + i * 100, 100)).ToArray();
        Check(delays.All(d => d is > 0 and <= 9100), $"stopped network noticed after {delays.Min():0} to {delays.Max():0} ms");
        Check(Noticed(20000, 100, refused: true) is >= 1000 and <= 9600, "refused connections noticed as well");
        var first = new LinkCheck();
        Check(first.Begin(1000, 900), "asked once at the start, although words arrive already");
        first.End(1050, true, 1000);
        Check(!first.Begin(5000, 4900) && first.Begin(9000, 4900), "asked again only when the words stop");
        var idle = new LinkCheck(); int requests = 0;
        for (double t = 0; t <= 3600000; t += 1000) if (idle.Begin(t, 0)) { requests++; idle.End(t + 50, true, 0); }
        Check(requests is > 300 and < 420, $"an hour of silence: {requests} requests");
        Check(Noticed(20000, 100, everAnswered: false) == null, "a site that never answered proves nothing");
        var busy = new LinkCheck(); busy.Begin(0, -1e9); busy.End(50, true, -1e9);
        bool asked = false, down = false;
        for (double t = 4000; t <= 60000; t += 1000) { if (busy.Begin(t, t - 400)) { asked = true; busy.End(t + 100, false, t); } down |= busy.Down; }
        Check(!asked && !down, "not asked while words arrive");
        for (double t = 64000; t <= 90000; t += 4000) if (busy.Begin(t, 60000)) { busy.End(t + 2500, false, t + 1000); down |= busy.Down; }
        Check(!down, "words that came meanwhile outweigh a missing answer");

        var page = new JoinPolicy(); page.Navigate(0); page.Joined(500);
        Check(page.Unreachable(10000) && !page.Live && page.Cut && !page.Due(14999) && page.Due(15000), "cut off: not connected, opened again after 5 s");
        Check(page.Reachable(12000) && page.State == ChannelState.Joined && page.JoinedAt == 12000 && !page.Due(99999), "cut off: connected again without a reload");
        page.Unreachable(20000); page.Lost(21000);
        Check(!page.Reachable(22000) && page.State == ChannelState.Lost, "a loss the page reported is not undone by an answer of the site");
    }
}
