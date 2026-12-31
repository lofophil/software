using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using OmniPilot.Assist.Voice;
using Xunit.Abstractions;

namespace OmniPilot.Assist.Tests;

/// <summary>
/// 真实的 WebView2 和 WebRTC：用声音文件代替麦克风，用测试中的另一个页面代替语音服务，不连接外部网络。
/// 需要已安装 WebView2。
/// </summary>
[Trait("Kind", "Page")]
public class PageTests(ITestOutputHelper output)
{
    /// <summary>1.2 秒安静，1.5 秒类似说话的声音，循环播放。一轮 2.7 秒，测量时间要比一轮长。</summary>
    private static void WriteVoice(string file)
    {
        const int rate = 48000;
        int n = rate * 27 / 10;
        using var w = new BinaryWriter(File.Create(file));
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
        double phase = 0;
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / rate, v = 0;
            if (t >= 1.2)
            {
                phase += (140 + 40 * Math.Sin(t * 5)) / rate; // 音高一直变化，不会被当成噪声去掉
                for (int h = 1; h <= 12; h++) v += Math.Sin(2 * Math.PI * h * phase) / h;
                v *= 0.22 * (0.65 + 0.35 * Math.Sin(t * 23));
            }
            w.Write((short)(Math.Clamp(v, -1, 1) * 32000));
        }
    }

    /// <summary>代替语音服务：回答连接，测量收到的声音，也能播放声音。</summary>
    private sealed class Peer : IDisposable
    {
        private const string Html = """
            <!doctype html><audio id=a autoplay></audio><script>
            const send = m => chrome.webview.postMessage(m);
            let pc, dc, ctx, gain;
            chrome.webview.addEventListener('message', async e => {
              const m = e.data;
              if (m.type === 'tone') { gain.gain.value = m.on ? 0.3 : 0; return; }
              if (m.type === 'send') { dc.send(m.data); return; }
              pc = new RTCPeerConnection();
              ctx = new AudioContext(); await ctx.resume();
              const osc = ctx.createOscillator(); gain = ctx.createGain(); gain.gain.value = 0; osc.connect(gain); osc.start();
              const out = ctx.createMediaStreamDestination(); gain.connect(out);
              pc.addTrack(out.stream.getAudioTracks()[0], out.stream);
              pc.ondatachannel = x => { dc = x.channel; dc.onmessage = y => send({ type: 'event', data: y.data }); dc.onopen = () => send({ type: 'event', data: 'open' }); };
              pc.onconnectionstatechange = () => send({ type: 'state', data: pc.connectionState });
              pc.ontrack = x => {
                const s = x.streams[0]; a.srcObject = s;
                const an = ctx.createAnalyser(); an.fftSize = 4096; ctx.createMediaStreamSource(s).connect(an);
                const b = new Float32Array(4096);
                setInterval(() => { an.getFloatTimeDomainData(b); send({ type: 'rms', rms: Math.sqrt(b.reduce((q, v) => q + v * v, 0) / b.length) }); }, 80);
              };
              await pc.setRemoteDescription({ type: 'offer', sdp: m.data });
              await pc.setLocalDescription(await pc.createAnswer());
              if (pc.iceGatheringState !== 'complete') await new Promise(r => { pc.onicegatheringstatechange = () => pc.iceGatheringState === 'complete' && r(); setTimeout(r, 1500); });
              send({ type: 'answer', data: pc.localDescription.sdp });
            });
            </script>
            """;
        private CoreWebView2Controller _c = null!;
        public readonly ConcurrentQueue<(string Type, string Data)> Got = new();
        public volatile float Rms;

        public static async Task<Peer> Start(string dir)
        {
            var p = new Peer();
            var env = await CoreWebView2Environment.CreateAsync(null, dir, new("--autoplay-policy=no-user-gesture-required --disable-features=WebRtcHideLocalIpsWithMdns"));
            p._c = await env.CreateCoreWebView2ControllerAsync(-3);
            p._c.CoreWebView2.WebMessageReceived += (_, e) =>
            {
                var m = JsonDocument.Parse(e.WebMessageAsJson).RootElement;
                var type = m.GetProperty("type").GetString()!;
                if (type == "rms") p.Rms = m.GetProperty("rms").GetSingle(); else p.Got.Enqueue((type, m.GetProperty("data").GetString()!));
            };
            var ready = new TaskCompletionSource();
            p._c.CoreWebView2.NavigationCompleted += (_, _) => ready.TrySetResult();
            p._c.CoreWebView2.NavigateToString(Html);
            await ready.Task;
            return p;
        }

        public void Post(object m) => _c.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(m));
        public string? Find(string type) => Got.FirstOrDefault(g => g.Type == type).Data;
        public void Dispose() => _c.Close();
    }

    /// <summary>AT8-01、AT8-02：判断有人说话；没有打开时声音不离开本机，打开时对方收到，关闭后马上收不到；开口时立即静音。</summary>
    [Fact]
    public async Task SendsSoundOnlyWhenOpen()
    {
        Assert.NotNull(WebVoicePage.Runtime());
        var dir = Bench.NewDir();
        var wav = Path.Combine(dir, "voice.wav");
        WriteVoice(wav);
        await UiHost.On(async (Dispatcher ui) =>
        {
            using var peer = await Peer.Start(Path.Combine(dir, "peer"));
            using var page = new WebVoicePage(ui, Path.Combine(dir, "page"), $"--use-fake-device-for-media-stream --use-fake-ui-for-media-stream --use-file-for-fake-audio-capture=\"{wav}\"");
            var got = new ConcurrentQueue<PageEvent>();
            page.Received += got.Enqueue;
            int Count(string type, bool on) => got.Count(e => e.Type == type && e.On == on);
            async Task<float> Peak(double seconds) { float max = 0; for (int i = 0; i < seconds * 20; i++) { await Task.Delay(50); max = Math.Max(max, peer.Rms); } return max; }

            page.Microphone(true);
            page.Standby(true);
            await Until.True(() => got.Any(e => e.Type == "mic"), "麦克风", 20000);
            Assert.Equal((true, ""), (got.First(e => e.Type == "mic").On, got.First(e => e.Type == "mic").Error));
            await Until.True(() => Count("speech", true) > 0 && Count("speech", false) > 0, "听到说话和停下");
            Assert.Contains(got, e => e.Type == "level" && e.Level > 0.1);

            page.Connect(7);
            await Until.True(() => got.Any(e => e.Type == "offer"), "连接信息");
            var offer = got.First(e => e.Type == "offer");
            Assert.Equal(7, offer.Id);
            peer.Post(new { type = "offer", data = offer.Data });
            await Until.True(() => peer.Find("answer") is not null, "对方的回答");
            page.Answer(7, peer.Find("answer")!);
            await Until.True(() => got.Any(e => e.Type == "link"), "连接", 15000);
            Assert.True(got.First(e => e.Type == "link").On);

            // 没有打开：完整的一轮声音中什么也没送出
            var closed = await Peak(3.5);
            Assert.Equal(0, closed, 3);
            page.Capture(true, false);
            var open = await Peak(3.5);
            page.Capture(false, true);
            await Task.Delay(500);
            var after = await Peak(3.5);
            output.WriteLine($"对方收到的音量：关闭 {closed:0.0000}，打开 {open:0.0000}，再关闭 {after:0.0000}");
            Assert.InRange(open, 0.02f, 1);
            Assert.Equal(0, after, 3);

            // 数据通道
            await Until.True(() => peer.Got.Any(g => g == ("event", "open")), "数据通道");
            page.SendEvent("""{"type":"hello"}""");
            await Until.True(() => peer.Got.Any(g => g.Type == "event" && g.Data.Contains("hello")), "发出消息");
            peer.Post(new { type = "send", data = "你好" });
            await Until.True(() => got.Any(e => e is { Type: "event", Data: "你好", Id: 7 }), "收到消息");

            // 对方说话时开口：本机先停止播放
            page.Play(true);
            page.Standby(false);
            peer.Post(new { type = "tone", on = true });
            await Until.True(() => Count("playing", true) == 1, "正在播放");
            await Until.True(() => got.Any(e => e.Type == "barge"), "插话");
            peer.Post(new { type = "tone", on = false });
            await Until.True(() => Count("playing", false) == 1, "播放停止");

            page.Hang();
            page.Microphone(false);
            await Until.True(() => Count("mic", false) == 1, "麦克风关闭");
        });
        for (int i = 0; i < 20 && Directory.Exists(dir); i++) try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(150); }
    }
}
