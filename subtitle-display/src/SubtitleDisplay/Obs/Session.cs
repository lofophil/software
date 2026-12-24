using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
namespace SubtitleDisplay.Obs;
internal sealed class Session(WebSocket socket, FrameHub hub, bool obs)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    readonly Channel<object> queue = Channel.CreateBounded<object>(10);
    // --timing: samples sent to this page and not settled yet, and the frames that may still confirm one of them.
    readonly List<Receipt> pending = new();
    readonly SortedDictionary<long, Frame> frames = new();
    static long pages;
    readonly long number = Interlocked.Increment(ref pages);
    const double PaintLimit = 2000;
    bool traced;
    readonly object sync = new();
    readonly CancellationTokenSource cancel = new();
    int aspect, reason;
    double? hello;
    string epoch = "";
    static readonly Said none = new(new(), 0);
    Said? lastEn, lastTr;
    Frame? test;
    public string Remote { get; init; } = "";
    public Action? Incompatible { get; init; }
    public Action<Session>? Identify { get; init; }
    public bool Obs => obs;
    public bool? Active { get; private set; }
    public double Beat { get; private set; } = Clock.Now;
    public string Page { get; private set; } = "";
    public bool Live => Page != "" && Clock.Now - Beat < 3500 && reason == 0;
    public void Close(int code)
    {
        if (Interlocked.CompareExchange(ref reason, code, 0) == 0) cancel.Cancel();
    }
    void Push(object message)
    {
        if (!queue.Writer.TryWrite(message)) { Log.Event(LogCode.Overflow); Close(4003); }
    }
    public void Offer(int key, Frame frame, bool changed, Frame? preview, Scene scene)
    {
        lock (sync)
        {
            if (key != aspect || reason != 0) return;
            if (hello is double c)
            {
                epoch = frame.Epoch; hello = null;
                double t = Clock.Now;
                if (TimingTrace.Enabled && !traced)
                {
                    // words received before this page connected are not a delay sample
                    traced = true; lastEn = frame.En; lastTr = frame.Tr; TimingTrace.Page(number, true);
                }
                else Track(frame);
                Push(new { type = "welcome", v = 1, epoch, c0 = c, s1 = t, frame = frame.Current(t) });
                // The canvas changed while the test subtitle was on: again, for the new size, until the same moment.
                if (scene.En.HideAt > t || scene.Tr.HideAt > t || test?.Current(t).Blocks.Length == 0) test = null;
                else if (test != null) Push(test = test with { Seq = hub.Next() });
            }
            else if (changed)
            {
                Track(frame); test = null;
                Push(frame);
            }
            if (preview != null) Push(test = preview);
            if (pending.Count > 0) Settle(w => Clock.Now - w.At > PaintLimit ? TimingTrace.Timeout : null, 0);
        }
    }
    void Track(Frame frame)
    {
        if (!TimingTrace.Enabled) return;
        frames[frame.Seq] = frame;
        void Add(string role, Said? said, ref Said? last)
        {
            var before = last ?? none; last = said;
            if (said == null || said.Cue.Sample == 0 || said.Cue.Sample == before.Cue.Sample) return;
            var receipt = new Receipt(role, said, frame.Seq, Clock.Now);
            if (receipt.Expect(before.Cue, frame)) pending.Add(receipt);
            else TimingTrace.NotShown(said.Cue.Sample, frame.Seq, number, TimingTrace.Replaced, said.Rows);
        }
        Add("en", frame.En, ref lastEn); Add("tr", frame.Tr, ref lastTr);
        if (pending.Count == 0) frames.Clear();
    }
    // The page confirms the frame that was current at a paint. Frames replaced before that are never confirmed themselves,
    // but words that the painted frame still shows have reached the viewer. The others were never seen and are listed as such.
    void Painted(long seq, HashSet<string> lines)
    {
        lock (sync)
        {
            if (!frames.TryGetValue(seq, out var frame)) return;
            Settle(w => w.Seq > seq ? null : w.Look(frame, lines), seq);
            foreach (long old in frames.Keys.TakeWhile(k => k <= seq).ToArray()) if (old < seq || pending.Count == 0) frames.Remove(old);
        }
    }
    void Settle(Func<Receipt, int?> outcome, long seq)
    {
        pending.RemoveAll(w =>
        {
            if (outcome(w) is not int reason) return false;
            if (reason == 0) TimingTrace.Painted(w.Sample, seq, number, w.Rows); else TimingTrace.NotShown(w.Sample, w.Seq, number, reason, w.Rows);
            return true;
        });
        if (pending.Count == 0) frames.Clear();
    }
    async Task Send()
    {
        await foreach (var item in queue.Reader.ReadAllAsync(cancel.Token))
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(item, Json);
            if (data.Length > 16384) { Close(4003); return; }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
            timeout.CancelAfter(1500);
            await socket.SendAsync(data.AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
        }
    }
    async Task Receive()
    {
        var buf = new byte[1024];
        while (!cancel.IsCancellationRequested)
        {
            var r = await socket.ReceiveAsync(buf.AsMemory(), CancellationToken.None);
            if (r.MessageType == WebSocketMessageType.Close) return;
            if (r.MessageType != WebSocketMessageType.Text || !r.EndOfMessage) throw new FormatException();
            using var doc = JsonDocument.Parse(buf.AsMemory(0, r.Count));
            var root = doc.RootElement; var type = root.GetProperty("type").GetString();
            if (Page == "" && type != "hello") throw new FormatException();
            if (type == "painted")
            {
                if (root.GetProperty("epoch").GetString() != epoch) continue;
                if (TimingTrace.Enabled)
                    Painted(root.GetProperty("seq").GetInt64(), root.GetProperty("lines").EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet());
                continue;
            }
            double c0 = root.GetProperty("c0").GetDouble();
            if (!double.IsFinite(c0)) throw new FormatException();
            if (type == "hello")
            {
                if (root.GetProperty("v").GetInt32() != 1) { Incompatible?.Invoke(); Close(4002); return; }
                int w = root.GetProperty("w").GetInt32(), h = root.GetProperty("h").GetInt32();
                var name = root.GetProperty("page").GetString() ?? "";
                if (name.Length != 16 || !name.All(Uri.IsHexDigit) || w is < 1 or > 16384 || h is < 1 or > 16384) throw new FormatException();
                lock (sync)
                {
                    hello = c0; aspect = (int)Math.Round(w * 1000d / h);
                    if (Page != "" && Page != name) throw new FormatException();
                    bool fresh = Page == "";
                    Page = name; Beat = Clock.Now;
                    if (fresh) Identify?.Invoke(this);
                    if (reason == 0) hub.Attach(this, aspect);
                }
            }
            else if (type == "ping")
            {
                Beat = Clock.Now;
                Active = root.TryGetProperty("active", out var a) && a.ValueKind != JsonValueKind.Null ? a.GetBoolean() : null;
                Push(new { type = "pong", c0, s1 = Beat });
            }
            else throw new FormatException();
        }
    }
    async Task Watch()
    {
        while (!cancel.IsCancellationRequested)
        {
            await Task.Delay(200, cancel.Token);
            if (Clock.Now - Beat > (Page == "" ? 2000 : 3500)) { Close(4003); return; }
        }
    }
    public async Task Serve()
    {
        var rx = Receive(); var tx = Send(); var watch = Watch();
        try { await await Task.WhenAny(rx, tx, watch); }
        catch { }
        finally
        {
            Close(1001); hub.Drop(this);
            if (TimingTrace.Enabled) lock (sync)
                {
                    Settle(_ => TimingTrace.Closed, 0);
                    if (traced) TimingTrace.Page(number, false, Math.Max(lastEn?.Cue.Sample ?? 0, lastTr?.Cue.Sample ?? 0));
                }
            try { await tx; } catch { }
            try
            {
                using var timeout = new CancellationTokenSource(400);
                await socket.CloseOutputAsync((WebSocketCloseStatus)reason, "", timeout.Token);
            }
            catch { }
            socket.Dispose();
            try { await rx; } catch { }
            hub.Drop(this);
        }
    }
}
