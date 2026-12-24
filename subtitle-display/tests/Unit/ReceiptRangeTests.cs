using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using SubtitleDisplay;
using SubtitleDisplay.Captions;
using SubtitleDisplay.Obs;

// A sample is confirmed by the words it changed, wherever they stand, and every sample has its line when a page closes.
// Real service, real layout, a page driven by hand. Narrow output: 30 % of 16:9, about twelve Chinese characters a row.
internal partial class Program
{
    sealed class HandPage : IDisposable
    {
        readonly ClientWebSocket ws = new();
        readonly CancellationTokenSource limit = new(20000);
        readonly byte[] buffer = new byte[20000];
        public async Task Open(Endpoint ep)
        {
            ws.Options.Proxy = null; ws.Options.SetRequestHeader("Origin", "http://" + ep.Authority);
            string path = ep.Url(true)[..^"overlay".Length].Replace("http://", "ws://") + "live";
            await ws.ConnectAsync(new Uri(path), limit.Token);
            await Send(new { type = "hello", v = 1, page = Guid.NewGuid().ToString("N")[..16], w = 1920, h = 1080, c0 = 1 });
            await Frame("welcome");
        }
        public Task Send(object o) => ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(o), WebSocketMessageType.Text, true, limit.Token);
        public async Task<JsonElement> Frame(string type = "frame")
        {
            while (true)
            {
                int size = 0;
                while (true)
                {
                    var got = await ws.ReceiveAsync(new ArraySegment<byte>(buffer, size, buffer.Length - size), limit.Token);
                    if (got.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("closed");
                    size += got.Count;
                    if (got.EndOfMessage) break;
                }
                var m = JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, size));
                if (m.GetProperty("type").GetString() == type) return m;
            }
        }
        public static JsonElement[] Lines(JsonElement frame) => frame.GetProperty("blocks").EnumerateArray().SelectMany(b => b.GetProperty("lines").EnumerateArray()).ToArray();
        public static string Last(JsonElement frame) => Lines(frame) is { Length: > 0 } l ? l[^1].GetProperty("text").GetString()! : "";
        public Task Paint(JsonElement frame) => Send(new
        {
            type = "painted", epoch = frame.GetProperty("epoch").GetString(), seq = frame.GetProperty("seq").GetInt64(),
            lines = Lines(frame).Select(l => l.GetProperty("id").GetString()).ToArray()
        });
        public Task Close() => ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", limit.Token);
        public void Dispose() { ws.Dispose(); limit.Dispose(); }
    }

    static Scene Narrow30(int max) => new(new(), new(), SubtitleDisplay.Obs.Style.Read(new AppSettings(), new() { WidthPct = 30 }), 0, max, 2);

    static async Task ReceiptRanges()
    {
        TimingTrace.Enabled = true;
        int before = TimingTrace.Lines().Length;
        try
        {
            foreach (string? code in new[] { null, SecretBox.Generate() })          // this computer, and the handler for LAN
            {
                var scene = Narrow30(2);
                using var hub = new FrameHub(scene);
                var ep = new Endpoint(IPAddress.Loopback, PortPicker.First(), 32, code);
                await using var host = new ObsHost(ep, hub);
                await host.Start();
                using var page = new HandPage();
                await page.Open(ep);
                string mode = code == null ? "local" : "coded";
                long n = 910000 + (code == null ? 0 : 1000);
                Cue Say(string text, int segment = 1) { TimingTrace.Received(++n, Clock.Now); return new(text, segment, 0, Clock.Now + 9000, n, "zh-Hans"); }
                string[][] Rows() => TimingTrace.Lines().Skip(before).Select(r => r.Split(',')).ToArray();
                string Of(long sample) => string.Join(" ", Rows().Where(r => r[0] is "1" or "3" && r[1] == sample.ToString()).Select(r => r[0] + "/" + r[6]));
                async Task Settled(long sample) { for (int i = 0; i < 100 && Of(sample) == ""; i++) await Task.Delay(20); }

                // Two rows. The first one is corrected twice, the second never changes. Only the last frame is painted.
                string rows = Letters(20);
                hub.Post(scene = scene with { Tr = Say(rows) }); await page.Paint(await page.Frame()); await Settled(n);
                bool whole = Of(n) == "1/0";
                hub.Post(scene = scene with { Tr = Say(rows[..3] + "甲" + rows[4..]) }); long a = n; var f1 = await page.Frame();
                hub.Post(scene = scene with { Tr = Say(rows[..3] + "乙" + rows[4..]) }); long b = n; var f2 = await page.Frame();
                await page.Paint(f2); await Settled(b); await Settled(a);
                Check(whole && HandPage.Lines(f1).Length == 2 && HandPage.Last(f1) == HandPage.Last(f2) && Of(a) == "3/1" && Of(b) == "1/0", $"receipts {mode}: first row corrected before a paint, was {Of(a)}, now {Of(b)}");
                // Painted in between: both count.
                hub.Post(scene = scene with { Tr = Say(rows[..3] + "丙" + rows[4..]) }); a = n; await page.Paint(await page.Frame()); await Settled(a);
                Check(Of(a) == "1/0", $"receipts {mode}: first row corrected and painted {Of(a)}");
                // The same word stands further right because one was added in front of it: still the same word.
                hub.Post(scene = scene with { Tr = Say(rows + "丁") }); a = n; await page.Frame();
                hub.Post(scene = scene with { Tr = Say("戊" + rows + "丁") }); b = n;
                var f3 = await page.Frame(); while (!HandPage.Last(f3).EndsWith("丁")) f3 = await page.Frame();
                await page.Paint(f3); await Settled(b); await Settled(a);
                Check(Of(b) != "" && Of(a) != "", $"receipts {mode}: text moved {Of(a)} {Of(b)}");

                // A burst: the first screen does not stand for the last row, and every row has to be seen.
                hub.Post(scene = scene with { Tr = Say(Letters(70), 2) }); a = n;
                var first = await page.Frame(); await page.Paint(first); await Task.Delay(100);
                bool open = Of(a) == "";
                var frame = first;
                while (!HandPage.Last(frame).EndsWith(Letters(70)[^1])) { frame = await page.Frame(); await page.Paint(frame); }
                await Settled(a);
                Check(open && Of(a) == "1/0" && int.Parse(Rows().Last(r => r[0] == "1" && r[1] == a.ToString())[7]) > 2, $"receipts {mode}: burst confirmed by its last row {Of(a)}");
                // Only the last screen is painted: the rows before it were never seen.
                hub.Post(scene = scene with { Tr = Say(Letters(70), 3) }); a = n;
                do frame = await page.Frame(); while (!HandPage.Last(frame).EndsWith(Letters(70)[^1]));
                await page.Paint(frame); await Settled(a);
                Check(Of(a) == "3/4", $"receipts {mode}: rows that scrolled out unseen {Of(a)}");

                // Received just before the page closes: settled on its own, not left out. One that never reached the page
                // although a later one did has no line and is found missing.
                TimingTrace.Received(++n, Clock.Now); long lost = n;
                hub.Post(scene = scene with { Tr = Say("最后一句", 4) }); a = n; await page.Frame();
                TimingTrace.Received(++n, Clock.Now); b = n;
                await page.Close(); await Settled(b); await Task.Delay(50);
                Check(Of(a) == "3/3" && Of(b) == "3/3" && Of(lost) == "", $"receipts {mode}: page closed {Of(a)} {Of(b)}, lost sample {(Of(lost) == "" ? "has no line" : Of(lost))}");
                TimingTrace.Received(++n, Clock.Now); await Task.Delay(20);
                Check(Of(n) == "", $"receipts {mode}: words after the page closed are not owed");
            }
        }
        finally { TimingTrace.Enabled = false; }
    }

    /// <summary>From the words to the frame with their last row, over the real service: one and two rows, one and two added.</summary>
    static async Task LastRowArrival()
    {
        foreach (int max in new[] { 1, 2 })
        {
            var scene = Narrow30(max);
            using var hub = new FrameHub(scene);
            var ep = new Endpoint(IPAddress.Loopback, PortPicker.First());
            await using var host = new ObsHost(ep, hub);
            await host.Start();
            using var page = new HandPage();
            await page.Open(ep);
            // Settle the text before, then add: the row in progress grows and one or two more come.
            foreach (int target in new[] { 24, 30 })
            {
                var times = new List<double>();
                for (int round = 0; round < 5; round++)
                {
                    int segment = target * 10 + round;
                    string text = Letters(target);
                    hub.Post(scene = scene with { Tr = new(text[..1], segment, 0, Clock.Now + 9000, 0, "zh-Hans") });
                    await page.Frame();
                    double start = Clock.Now;
                    hub.Post(scene = scene with { Tr = new(text, segment, 0, start + 9000, 0, "zh-Hans") });
                    var rows = new HashSet<string>();
                    JsonElement frame;
                    do { frame = await page.Frame(); foreach (var l in HandPage.Lines(frame)) rows.Add(l.GetProperty("text").GetString()!); } while (!HandPage.Last(frame).EndsWith(text[^1]));
                    times.Add(Clock.Now - start);
                    if (string.Concat(rows).Distinct().Count() != target) times.Add(double.PositiveInfinity);     // a row was left out
                }
                // 0.3 s less what the page needs to draw.
                Check(times.All(t => t <= 200), $"last row: rows={max} text={target} arrives after {string.Join(" ", times.Select(t => t.ToString("0")))} ms");
            }
        }
    }
}
