using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using SubtitleDisplay;
using SubtitleDisplay.Captions;
using SubtitleDisplay.Reader;

internal static class Pump
{
    /// <summary>Runs an async check on this STA thread's dispatcher. No Application object, so the real app does not start.</summary>
    public static int Run(Func<Task<bool>> check)
    {
        int result = 1;
        var d = Dispatcher.CurrentDispatcher;
        d.InvokeAsync(async () =>
        {
            try { result = await check() ? 0 : 1; }
            catch (Exception e) { Console.WriteLine($"ERROR {e.GetType().Name} {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}"); }
            finally { d.InvokeShutdown(); }
        });
        Dispatcher.Run();
        return result;
    }
    /// <summary>Milliseconds until the condition held, or -1 after the limit.</summary>
    public static async Task<long> Until(Func<bool> done, int limit)
    {
        var sw = Stopwatch.StartNew();
        while (!done()) { if (sw.ElapsedMilliseconds > limit) return -1; await Task.Delay(20); }
        return sw.ElapsedMilliseconds;
    }
}

/// <summary>Follows numbered sentences: first appearance, order, and anything shown a second time.</summary>
internal sealed class Track
{
    HashSet<int> visible = new();
    public readonly Dictionary<int, double> Seen = new();
    public int Repeats, Disorder, Last;
    public int Visible => visible.Count;
    public void Show(IEnumerable<int> numbers)
    {
        var next = numbers.ToHashSet();
        foreach (int n in next.Where(n => !visible.Contains(n)).Order())
        {
            if (!Seen.TryAdd(n, Clock.Now)) { Repeats++; continue; }
            if (n < Last) Disorder++;
            Last = Math.Max(Last, n);
        }
        visible = next;
    }
    public static IEnumerable<int> Numbers(string text) => Regex.Matches(text, @"\d{5}").Select(m => int.Parse(m.Value));
}

/// <summary>The production CaptionFeed in a real WebView2, against the loopback caption service.</summary>
internal static class FeedProbe
{
    public static readonly string[] Names = { "init", "translation", "english", "both", "empty", "rejoin", "rejoin-idle", "rejoin-parts", "tidy", "hang-short", "hang-12", "hang-24", "hang-quiet", "reconnect", "toggle", "join8", "join15", "render-crash", "browser-crash" };
    static bool ok = true;
    static void Check(bool value, string name) { Console.WriteLine((value ? "PASS " : "FAIL ") + name); ok &= value; }

    public static int Run(string name) => Pump.Run(() => Scenario(name));

    static CoreWebView2 Browser(FeedChannel channel) =>
        (CoreWebView2)typeof(FeedChannel).GetField("_web", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(channel)!;

    static async Task<bool> Scenario(string name)
    {
        int joinDelay = name == "join8" ? 8000 : name == "join15" ? 15000 : 300;
        await using var mock = await MockService.Start(joinDelay, name == "rejoin-parts");
        Environment.SetEnvironmentVariable("SUBTITLE_DISPLAY_FEED_BASE", mock.Url);
        int attempts = 0, faults = name == "init" ? 2 : 0;
        using var feed = new CaptionFeed(Dispatcher.CurrentDispatcher)
        {
            TidyEvery = name == "tidy" ? 1000 : 300000,
            BeforeInitialize = () => ++attempts <= faults ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask
        };
        if (!feed.RuntimeAvailable) { Check(false, "WebView2 runtime is not installed, nothing was tested"); return false; }

        // the same path as MainWindow.OnTick: channel -> timeline -> visible cue
        var tracks = new[] { new Track(), new Track() };
        var times = new[] { new CaptionTimeline(), new CaptionTimeline() };
        void Look()
        {
            for (int i = 0; i < 2; i++)
            {
                var channel = i == 0 ? feed.English : feed.Translation;
                double now = Clock.Now;
                var snap = channel.Joined ? channel.Snapshot : PanelSnapshot.Empty;
                times[i].Update(snap.Found ? "feed" + channel.Generation : null, snap.Text, channel.Language, now, 2000, snap.Found ? channel.Received : now,
                    snap.Found ? channel.Policy.JoinedAt : null, snap.Added);
                tracks[i].Show(Track.Numbers(times[i].Current.Text));
            }
        }
        feed.Changed += (_, _) => Look();
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        tick.Tick += (_, _) => Look();
        tick.Start();

        int number = 10000;
        async Task<int[]> Speak(int count)
        {
            var said = new List<int>();
            for (int i = 0; i < count; i++)
            {
                said.Add(++number);
                mock.Say(false, $"Marker {number} we are reading together.");
                mock.Say(true, $"第{number}句我们今天一起阅读。");
                await Task.Delay(400);
            }
            return said.ToArray();
        }
        bool Shown(int track, int[] numbers) => numbers.All(tracks[track].Seen.ContainsKey);

        _ = feed.StartAsync("TEST01", "zh-Hans");
        long joined = await Pump.Until(() => feed.Healthy, name.StartsWith("join") ? 45000 : 30000);
        Check(joined >= 0, $"{name}: joined after {joined} ms, init attempts={attempts}, page loads={mock.Loads(false)}/{mock.Loads(true)}");
        if (joined < 0) return false;
        if (name == "init") Check(attempts == 3, "init: two failed starts were retried");
        if (name == "join8") Check(mock.Loads(false) == 1 && mock.Loads(true) == 1, "join8: page not reloaded while joining");
        if (name == "join15") Check(mock.Loads(false) <= 2 && mock.Loads(true) <= 2, "join15: at most one reload while joining");

        int[] outage = Array.Empty<int>();
        var before = await Speak(5);
        Check(Shown(0, before) && Shown(1, before), $"{name}: both languages shown");
        if (name is "translation" or "english" or "both" or "empty")
        {
            bool cutEn = name != "translation", cutTr = name != "english";
            int loadsEn = mock.Loads(false), loadsTr = mock.Loads(true);
            if (cutEn) mock.Cut(false);
            if (cutTr) mock.Cut(true);
            long noticed = await Pump.Until(() => feed.English.Joined != cutEn && feed.Translation.Joined != cutTr, 2000);
            var choice = SourceChoice.Decide(DisplayMode.Both, feed.English.Joined, feed.Translation.Joined, false);
            Check(noticed >= 0 && !choice.Healthy && choice.English != cutEn && choice.Translation != cutTr, $"{name}: loss reported after {noticed} ms, state not healthy");
            var during = await Speak(20);                              // 8 s outage
            if (!cutEn) Check(Shown(0, during) && mock.Loads(false) == loadsEn, name + ": English kept running without a reload");
            if (!cutTr) Check(Shown(1, during) && mock.Loads(true) == loadsTr, name + ": translation kept running without a reload");
            if (name == "empty") { mock.Clear(false); mock.Clear(true); }
            outage = during;
            mock.Restore(false); mock.Restore(true);
            long back = await Pump.Until(() => feed.Healthy, 12000);
            Check(back is >= 0 and <= 7000, $"{name}: joined again {back} ms after the service returned");
            if (name == "empty") await Task.Delay(1500);     // the page stays empty for a while before anyone speaks
        }
        if (name.StartsWith("rejoin"))
        {
            // The page reports no loss, only a second join. "idle": nobody spoke meanwhile, so the next sentence is new.
            int joinsEn = mock.Joins(false), joinsTr = mock.Joins(true);
            mock.Drop(false); mock.Drop(true);
            if (name == "rejoin") outage = await Speak(5);
            await Task.Delay(name == "rejoin" ? 2000 : 4000);
            mock.Restore(false); mock.Restore(true);
            long back = await Pump.Until(() => mock.Joins(false) > joinsEn && mock.Joins(true) > joinsTr, 12000);
            Check(back is >= 0 and <= 7000 && mock.Loads(false) == 1 && mock.Loads(true) == 1, $"{name}: joined again {back} ms after the service returned, page not reloaded");
            if (name != "rejoin") await Task.Delay(800);
        }
        if (name.StartsWith("hang"))
        {
            // The network stands still: no connection is closed and the page reports nothing. Too short to be noticed (4 s),
            // noticed (12 s), and long enough for the pages to be opened again (24 s). "quiet": nobody spoke meanwhile.
            int length = name == "hang-24" ? 24000 : name == "hang-short" ? 4000 : 12000;
            var stood = Stopwatch.StartNew(); long noticed = -1;
            mock.Hold();
            var during = Array.Empty<int>();
            async Task Talk() => during = await Speak(length / 400);
            var speech = name == "hang-quiet" ? Task.Delay(length) : Talk();
            while (!speech.IsCompleted) { if (noticed < 0 && !feed.English.Joined && !feed.Translation.Joined) noticed = stood.ElapsedMilliseconds; await Task.Delay(50); }
            await speech;
            if (length > 10000) Check(noticed is >= 0 and <= 10000, $"{name}: no longer shown as connected after {noticed} ms");
            else Check(noticed < 0, $"{name}: a short pause is no loss");
            mock.Release();
            long back = await Pump.Until(() => feed.Healthy, 30000);
            Check(back >= 0, $"{name}: healthy again {back} ms after the network went on, page loads={mock.Loads(false)}/{mock.Loads(true)}");
            if (length > 10000) outage = during;
            await Task.Delay(1500);
        }
        if (name == "toggle")
        {
            // "Read directly" switched off and on again, twice, the second time without waiting for anything.
            for (int round = 0; round < 2; round++)
            {
                feed.Stop();
                Check(!feed.Started && !feed.English.Joined && !feed.Translation.Joined, "toggle: off");
                if (round == 0) await Task.Delay(1000);
                _ = feed.StartAsync("TEST01", "zh-Hans");
                if (round == 1) { feed.Stop(); _ = feed.StartAsync("TEST01", "zh-Hans"); }
                long back = await Pump.Until(() => feed.Healthy, 15000);
                Check(back >= 0, $"toggle: joined {back} ms after it was switched on again");
                await Task.Delay(700);
                var again = await Speak(3); await Task.Delay(300);
                Check(Shown(0, again) && Shown(1, again), "toggle: both languages shown again");
            }
        }
        if (name == "reconnect")
        {
            // The page loses its connection for 3 s and reports it, connects again by itself and says only "connected".
            mock.Blink(false, true); mock.Blink(true, true);
            long noticed = await Pump.Until(() => !feed.English.Joined && !feed.Translation.Joined, 1000);
            await Task.Delay(3000);
            mock.Blink(false, false); mock.Blink(true, false);
            long back = await Pump.Until(() => feed.Healthy, 3000);
            Check(noticed >= 0 && back is >= 0 and <= 500, $"reconnect: loss noticed after {noticed} ms, joined again {back} ms after the page was");
            Check(mock.Loads(false) == 1 && mock.Loads(true) == 1, "reconnect: page not reloaded");
        }
        if (name.EndsWith("-crash"))
        {
            var web = Browser(feed.English);
            if (name == "render-crash") _ = web.CallDevToolsProtocolMethodAsync("Page.crash", "{}");
            else using (var process = Process.GetProcessById((int)web.BrowserProcessId)) process.Kill();   // this test's own WebView2
            long lost = await Pump.Until(() => !feed.English.Joined, 5000);
            Check(lost >= 0, $"{name}: noticed after {lost} ms");
            if (name == "render-crash") Check(feed.Translation.Joined && mock.Loads(true) == 1, "render-crash: other channel untouched");
            long back = await Pump.Until(() => feed.Healthy, 20000);
            Check(back >= 0, $"{name}: rebuilt and joined after {back} ms");
        }
        if (name == "tidy")
        {
            // The pages collect their garbage once a second here, in the middle of the speech. Nothing may be lost or late.
            // 3000 replaced text nodes of 2 KB are made first; they must be gone afterwards.
            var web = Browser(feed.Translation);
            async Task<double> Nodes() => System.Text.Json.JsonDocument.Parse(await web.CallDevToolsProtocolMethodAsync("Memory.getDOMCounters", "{}")).RootElement.GetProperty("nodes").GetDouble();
            await web.ExecuteScriptAsync("(()=>{const d=document.createElement('div');for(let i=0;i<3000;i++)d.textContent=String(i).repeat(500)})()");
            double full = await Nodes(); int begun = feed.Tidied;
            var said = new Dictionary<int, double>();
            for (int i = 0; i < 15; i++) { said[number + 1] = Clock.Now; await Speak(1); }
            await Task.Delay(300);
            double left = await Nodes();
            Check(feed.Tidied - begun >= 4, $"tidy: collected {feed.Tidied - begun} times during the speech");
            Check(full > 3000 && left < 500, $"tidy: document nodes {full} before, {left} after");
            Check(Shown(0, said.Keys.ToArray()) && Shown(1, said.Keys.ToArray()), "tidy: every sentence shown in both languages");
            double worst = said.Max(s => tracks.Max(t => t.Seen.GetValueOrDefault(s.Key, double.MaxValue) - s.Value));
            Check(worst < 300, $"tidy: slowest sentence {worst:0} ms");
            // 40 MB arrive on the caption connection, as in many hours of speech. The page's process must not keep them.
            async Task<double> Memory()
            {
                await feed.Translation.Collect(); await Task.Delay(300);
                var page = (await web.Environment.GetProcessExtendedInfosAsync()).First(p => p.ProcessInfo.Kind == CoreWebView2ProcessKind.Renderer && p.AssociatedFrameInfos.Any(f => f.FrameId == web.FrameId));
                using var process = Process.GetProcessById(page.ProcessInfo.ProcessId);
                return process.PrivateMemorySize64 / 1048576.0;
            }
            double small = await Memory();
            mock.Fill(true, 8000, 5000); await Task.Delay(4000);
            double large = await Memory();
            Check(large - small < 15, $"tidy: page process {small:0} MB, after 40 MB of traffic {large:0} MB");
            Check(mock.Loads(false) == 1 && mock.Loads(true) == 1, "tidy: page not reloaded");
        }
        if (name == "rejoin-parts")
        {
            // Two sentences in the first new paragraph: one piece of speech, because the page kept the older paragraphs.
            int[] both = { ++number, ++number };
            mock.Say(false, $"This is {both[0]}. This is {both[1]}."); mock.Say(true, $"这是{both[0]}。这是{both[1]}。");
            await Task.Delay(400);
            Check(Shown(0, both) && Shown(1, both), "rejoin-parts: one new paragraph with two sentences is shown");
        }
        await Task.Delay(700);
        var after = await Speak(5);
        await Task.Delay(300);
        Check(Shown(0, after) && Shown(1, after), $"{name}: new sentences shown in both languages");
        int[] cut = name == "translation" ? new[] { 1 } : name == "english" ? new[] { 0 } : new[] { 0, 1 };
        if (outage.Length > 0) Check(!cut.Any(i => outage.Any(tracks[i].Seen.ContainsKey)), $"{name}: sentences said during the outage are not shown afterwards");
        Check(tracks.All(t => t.Repeats == 0 && t.Disorder == 0), $"{name}: repeats={tracks[0].Repeats}/{tracks[1].Repeats} disorder={tracks[0].Disorder}/{tracks[1].Disorder}");
        tick.Stop();
        return ok;
    }
}
