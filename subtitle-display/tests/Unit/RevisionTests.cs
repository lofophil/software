using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using SubtitleDisplay;
using SubtitleDisplay.Captions;
using SubtitleDisplay.Network;
using SubtitleDisplay.Obs;

internal partial class Program
{
    static void PartialRows()
    {
        foreach (var (name, old, next, width) in new[]
        {
            ("en", "First.", "First. Next 10002 we are reading and sharing the good news today.", 18),
            ("zh", "第一句。", "第一句。第二句我们今天一起分享阅读学习共同进步直到结束。", 8),
            ("mixed", "Hello中", "Hello中文10002 mixed 中英 read along 今天一起读书。", 10),
            ("edit", "We reed", "We read and keep reading together all the way to the end.", 11),
            ("narrow", "甲乙", "甲乙丙丁戊己庚辛壬癸一二三四五六七八", 3),
            ("word", "hel", "helloWorldThisIsOneLongWord", 5)
        })
        {
            var stream = new CaptionStream { Wrap = text => TextUtil.Wrap(text, width, part => part.Length) };
            stream.Tick(new(old, 1, 17, 2000), 0);
            var cue = new Cue(next, 1, 17, 2100);
            int first = 0;
            while (first < old.Length && old[first] == next[first]) first++;
            while (char.IsWhiteSpace(next[first])) first++;
            long top = 17;
            HashSet<int> covered = new();
            bool forward = true, immediate = false;
            for (int ms = 0; ms <= 500; ms += 10)
            {
                stream.Tick(cue, 100 + ms);
                var rows = stream.Rows().ToArray();
                forward &= rows.Length <= 2 && rows[0].Id >= top;
                top = rows[0].Id;
                foreach (var row in rows)
                    for (int i = 0; i < row.Text.Length; i++) covered.Add((int)(row.Id - 17) + i);
                if (ms == 0) immediate = covered.Contains(first);
            }
            Check(immediate && forward && Enumerable.Range(first, next.Length - first)
                .All(i => char.IsWhiteSpace(next[i]) || covered.Contains(i)) &&
                stream.VisibleLines.Last().EndsWith(next[^1]), $"D1 {name} first, coverage, order and tail");
            stream.Invalidate();
            stream.Tick(cue, 610);
            Check(stream.Rows().First().Id >= top && !stream.Tick(cue, 2099)
                && stream.Tick(cue, 2100) && !stream.Rows().Any(), $"D1 {name} no replay or extension");
        }
        var rolling = new CaptionStream { Wrap = text => TextUtil.Wrap(text, 3, part => part.Length) };
        rolling.Tick(new("甲乙丙丁戊己庚辛壬癸", 1, 0, 2000), 0);
        rolling.Tick(new("甲乙丙丁戊己庚辛壬癸", 1, 0, 2000), 500);
        long prior = rolling.Rows().First().Id;
        rolling.Tick(new("甲乙丙丁戊己庚辛壬癸一二三四五六七八九", 1, 0, 2600), 600);
        bool continued = rolling.Rows().First().Id >= prior && rolling.VisibleLines.First().Contains('一');
        var final = new Cue("甲乙丙丁戊己庚辛壬癸一二三四五六七八九十", 1, 0, 2800);
        for (int t = 800; t <= 1100; t += 25) rolling.Tick(final, t);
        Check(continued && rolling.VisibleLines.Last().EndsWith('十'), "D1 continuation during roll does not postpone deadline");
    }

    static void RejoinBaselines()
    {
        foreach (bool cn in new[] { false, true })
        foreach (bool ended in new[] { false, true })
        foreach (string path in new[] { "empty", "history", "delayed", "delayed one", "switch", "lost history" })
        {
            string lang = cn ? "zh-Hans" : "en-US";
            string old = cn ? "第10001句。" : "Marker 10001.";
            // Two sentences behind the old one are the outage. A single one may just as well be new and is shown.
            string gap = path == "delayed" ? cn ? "断开期间。还在断开。" : " During outage. Still away." : cn ? "断开期间。" : " During outage.";
            string first = cn ? "第10002句" : "Marker 10002";
            if (ended) first += cn ? "。" : ".";
            var t = new CaptionTimeline();
            void Send(double ms, string? key, string text) => t.Update(key, text, lang, ms, 2000, ms);
            Send(0, "old", ""); Send(100, "old", old);
            if (path != "switch") Send(200, null, "");
            Send(2500, path == "switch" ? "old" : null, old);
            string baseline = path == "history" ? old : "";
            Send(60200, "new", baseline); Send(61200, "new", baseline);
            if (path is "delayed" or "delayed one" or "lost history")
            {
                baseline = (path != "lost history" ? old : cn ? "已删头。" : "Trimmed.") + gap;
                Send(61500, "new", baseline);
            }
            bool quiet = path == "delayed one" ? t.Current.Text == gap.Trim() : t.Current.Text.Length == 0;
            if (path == "delayed one") for (double ms = 61525; ms < 63600; ms += 25) Send(ms, "new", baseline);   // hidden again before the next words
            double at = path == "delayed one" ? 63600 : 62200;
            Send(at, "new", baseline + " " + first);
            bool live = t.Current.Text == first;
            Send(at + 1000, "new", baseline + " " + first + " 10003");
            Check(quiet && live && t.Current.Text == first + " 10003", $"D2 {lang} {path} ended={ended}");
        }
        foreach (string first in new[] { "Marker 10002", "第10002句" })
        {
            var t = new CaptionTimeline();
            string lang = first[0] == 'M' ? "en-US" : "zh-Hans";
            t.Update("a", "", lang, 0, 2000, 0);
            t.Update("a", first.Replace("2", "1"), lang, 1, 2000, 1);
            t.Update(null, "", lang, 3000, 2000, 3000);
            t.Update("b", "", lang, 4000, 2000, 4000);
            bool each = true;
            for (int n = 1; n <= first.Length; n++)
            {
                t.Update("b", first[..n], lang, 4100 + n, 2000, 4100 + n);
                each &= t.Current.Text == first[..n].TrimEnd();
            }
            Check(each, $"D2 {lang} incremental after empty snapshot");
        }
    }

    static void ProbeLimits()
    {
        foreach (string stage in new[] { "environment", "controller", "watch", "first-load" })
        {
            using var log = new System.IO.StringWriter();
            var pending = new TaskCompletionSource<bool>();
            var elapsed = Stopwatch.StartNew();
            try { AppCheck.Stage(stage, () => pending.Task, 40, log).GetAwaiter().GetResult(); Check(false, "D5 stage must time out"); }
            catch (TimeoutException)
            {
                Check(elapsed.ElapsedMilliseconds < 3000 && log.ToString().Contains($"FAIL stage={stage} error=TimeoutException"),
                    $"D5 {stage} bounded and diagnosed");
            }
        }
    }

    // Drive only the click continuations on the STA. Pumping the application's
    // dispatcher here would run App.OnStartup and start the real tray process.
    sealed class ClickContext : SynchronizationContext
    {
        readonly BlockingCollection<Action> queue = new();
        public override void Post(SendOrPostCallback callback, object? state) => queue.Add(() => callback(state));
        public void Until(Func<bool> done)
        {
            var sw = Stopwatch.StartNew();
            while (!done())
            {
                if (sw.ElapsedMilliseconds > 6000) throw new TimeoutException();
                if (queue.TryTake(out var callback, 50)) callback();
            }
        }
    }

    static void LanChoice()
    {
        var sync = new ClickContext();
        var saved = SynchronizationContext.Current;
        var net = new FakeNetwork();
        int confirmed = 0;
        OutputController? output = null;
        bool closed = true;
        var w = new MainWindow(net, (_, _) =>
        {
            confirmed++;
            closed &= output!.Host == null && !output.Settings.ObsEnabled;
            return false;
        });
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        output = (OutputController)typeof(MainWindow).GetField("_output", flags)!.GetValue(w)!;
        void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        void Update() => typeof(MainWindow).GetMethod("UpdateObs", flags)!.Invoke(w, null);
        try
        {
            SynchronizationContext.SetSynchronizationContext(sync);
            Click(w.LanButton);
            Check(w.LanButton.IsChecked == true && w.ModePanel.IsEnabled && w.NetworkPanel.IsEnabled &&
                !w.ApplyAdapter.IsEnabled && output.Host == null && confirmed == 0 && net.Inspections == 0 &&
                !output.Settings.ObsEnabled && output.Settings.Mode == ObsMode.Local, "D4 preselect LAN without activation");
            w.ObsSwitch.IsChecked = true; Click(w.ObsSwitch);
            sync.Until(() => w.ObsSwitch.IsEnabled);
            Check(confirmed == 1 && closed && net.Inspections == 1 && net.Result == Rule.Missing &&
                output.Host == null && w.LocalButton.IsChecked == true && w.ObsSwitch.IsChecked == false,
                "D4 immediate toggle waits for adapter, confirms once and stays off on cancel");

            SynchronizationContext.SetSynchronizationContext(saved);
            Check(output.Apply(output.Settings with { ObsEnabled = true }).GetAwaiter().GetResult(), "D3 start isolated listener");
            var h = output.Host!;
            for (int i = 1; i <= 2; i++)
            {
                SynchronizationContext.SetSynchronizationContext(sync);
                int lists = net.Lists;
                output.ChangedAddress = true;
                Update(); Update();
                sync.Until(() => net.Lists > lists);
                Check(net.Lists == lists + 1 && w.ObsBadge.Text.Contains(Loc.Get("Os_NewUrl")), $"D3 notification {i}");
                SynchronizationContext.SetSynchronizationContext(saved);
                foreach (bool obs in new[] { false, true })
                {
                    using var ws = new ClientWebSocket();
                    using var limit = new CancellationTokenSource(4000);
                    ws.Options.Proxy = null;
                    ws.Options.SetRequestHeader("Origin", "http://" + h.Endpoint.Authority);
                    ws.Options.SetRequestHeader("User-Agent", obs ? "OBS/31.0" : "Browser");
                    ws.ConnectAsync(new Uri("ws://" + h.Endpoint.Authority + "/live"), limit.Token).GetAwaiter().GetResult();
                    var hello = JsonSerializer.SerializeToUtf8Bytes(new { type = "hello", v = 1, page = Guid.NewGuid().ToString("N")[..16], w = 1920, h = 1080, c0 = 0 });
                    ws.SendAsync(hello, WebSocketMessageType.Text, true, limit.Token).GetAwaiter().GetResult();
                    var result = ws.ReceiveAsync(new byte[16384], limit.Token).GetAwaiter().GetResult();
                    Update();
                    Check(result.Count > 0 && output.ChangedAddress == !obs &&
                        w.ObsBadge.Text.Contains(obs ? Loc.Format("Os_On", 1) : Loc.Get("Os_NewUrl")), $"D3 round={i} OBS={obs}");
                    ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", limit.Token).GetAwaiter().GetResult();
                }
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(saved); output.Shutdown().GetAwaiter().GetResult(); }
    }
}
