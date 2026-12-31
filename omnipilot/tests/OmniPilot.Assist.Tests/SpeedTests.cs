using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Engine.Direct;
using OmniPilot.Engine.Sources;
using Xunit.Abstractions;

namespace OmniPilot.Assist.Tests;

/// <summary>
/// 从说完到窗口出现，每一步用了多少时间。声音文件代替麦克风，识别、判断、打开和窗口都是真实的。
/// 需要已解锁的桌面、中文识别和朗读。只关闭这次测试新打开的窗口。
/// </summary>
[Trait("Kind", "Desktop")]
public class SpeedTests(ITestOutputHelper output)
{
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int PostMessageW(nint h, uint m, nint w, nint l);

    private sealed class Clocked(ILocalRecognizer inner, Action<string> mark) : ILocalRecognizer
    {
        public bool Available => inner.Available;
        public async Task<LocalText> HearAsync(string take, IReadOnlyList<string> words, CancellationToken ct)
        {
            mark("开始识别");
            var r = await inner.HearAsync(take, words, ct);
            mark("识别完：" + r.Text);
            return r;
        }
        public void Warm() => inner.Warm(); // 和真实软件一样，监听开始时就准备好
        public void Dispose() => inner.Dispose();
    }

    private sealed class ClockedLauncher(Action<string> mark) : ILauncher
    {
        private readonly ShellLauncher _real = new();
        public int App(AppEntry app) { mark("开始打开"); return _real.App(app); }
        public int File(string path) { mark("开始打开"); return _real.File(path); }
        public int Url(string url) => throw new InvalidOperationException("这个测试不打开网址");
    }

    [Theory]
    [InlineData("打开我的电脑", "explorer")]
    [InlineData("打开计算器", "win32calc,CalculatorApp,ApplicationFrameHost,calc")]
    [InlineData("打开记事本", "notepad")]
    public async Task FromSpeechToWindow(string say, string processes)
    {
        Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");
        Assert.NotNull(WebVoicePage.Runtime());
        var names = processes.Split(',');
        bool Match(WindowRef w) => names.Contains(w.Process, StringComparer.OrdinalIgnoreCase) && !WindowService.IsShell(w);
        const int rounds = 4;
        var dir = Bench.NewDir();
        var wav = Path.Combine(dir, "voice.wav");
        var said = RealRecognitionTests.Say(RealRecognitionTests.Female, say);
        LocalPageTests.WriteWav(wav, [.. new byte[96000 * 2], .. Enumerable.Range(0, rounds).SelectMany(_ => (byte[])[.. said, .. new byte[96000 * 5]])]);
        var clock = Stopwatch.StartNew();
        var marks = new ConcurrentQueue<(string What, double At)>();
        void Mark(string what) => marks.Enqueue((what, clock.Elapsed.TotalMilliseconds));
        var known = WindowService.TopLevel().Select(w => w.Hwnd).ToHashSet();
        var mine = new ConcurrentQueue<WindowRef>();
        void CloseMine() { while (mine.TryDequeue(out var w)) _ = PostMessageW(w.Hwnd, 0x10, 0, 0); }
        using var end = new CancellationTokenSource();
        var watch = Task.Run(async () =>
        {
            while (!end.IsCancellationRequested)
            {
                foreach (var w in WindowService.TopLevel()) if (known.Add(w.Hwnd) && Match(w)) { Mark("窗口出现"); mine.Enqueue(w); }
                await Task.Delay(8);
            }
        });
        try
        {
            await using var b = new Bench(new() { Bare = true, RealApps = new ClockedLauncher(Mark) });
            await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
            await b.Engine.StartAsync(default);
            b.Engine.Tasks.Changed += t => { if (t.Ended) Mark("任务结束：" + t.Status); };
            await UiHost.On(async (Dispatcher ui) =>
            {
                var page = new WebVoicePage(ui, Path.Combine(dir, "page"), $"--use-fake-device-for-media-stream --use-fake-ui-for-media-stream --use-file-for-fake-audio-capture=\"{wav}%noloop\"");
                page.Received += e => { if (e.Type == "speech") Mark(e.On ? "开口" : "页面确定说完"); else if (e.Type is "take" or "early") Mark("交出声音"); };
                using var control = new VoiceController(b.Engine, page, (_, _) => throw new InvalidOperationException("不能连接语音服务"), new FakeSpeaker(), TimeProvider.System, new Clocked(new WindowsRecognizer(b.Engine.Direct.Phrases, () => "zh"), Mark));
                control.Start();
                int Count(string what) => marks.Count(m => m.What.StartsWith(what));
                for (int n = 1; n <= rounds; n++)
                {
                    int need = n;
                    await Until.True(() => Count("页面确定说完") >= need, $"第 {n} 遍说完", 25000);
                    await Task.Delay(1000); // 听错的一遍不会执行
                    await Until.True(() => Count("任务结束") >= b.Tasks.Count, $"第 {n} 遍结束", 25000);
                    CloseMine(); // 关闭这一遍打开的窗口，下一遍才是重新打开
                }
            });
            foreach (var t in b.Tasks) foreach (var s in b.Core.History.Steps(t.Id)) output.WriteLine($"  {s.Tool} {s.State} 决定 {s.MsDecide} 执行 {s.MsAct} 检查 {s.MsVerify} {s.Note}");
            Assert.All(b.Tasks, t => Assert.Equal((TaskState.Completed, true), (t.Status, t.Direct)));
            // 提速不能变成重复执行：听到几遍就只打开几次。真实的识别最多允许听错一遍
            Assert.InRange(b.Tasks.Count, rounds - 1, rounds);
            Assert.Equal(marks.Count(m => m.What == "识别完：" + say), b.Tasks.Count);
            Assert.Equal(b.Tasks.Count, marks.Count(m => m.What == "开始打开"));
        }
        finally
        {
            await end.CancelAsync();
            await watch;
            CloseMine();
            foreach (var (what, at) in marks) output.WriteLine($"{at,8:0} {what}");
            // 页面连续安静 24 块（每块 1024 个采样）才确定说完，往前推就是真正说完的时间
            foreach (var off in marks.Where(m => m.What == "页面确定说完"))
            {
                double zero = off.At - 24 * 1024 / 48.0;
                string After(string what) => marks.FirstOrDefault(m => m.At >= zero && m.What.StartsWith(what)) is { What: not null } m && m.At - zero < 5000 ? (m.At - zero).ToString("0") : "-";
                output.WriteLine($"计时 {say}：说完后 交出声音 {After("交出声音")}，识别完 {After("识别完")}，开始打开 {After("开始打开")}，窗口出现 {After("窗口出现")}，确认完成 {After("任务结束")} 毫秒");
            }
        }
        for (int i = 0; i < 20 && Directory.Exists(dir); i++) try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(150); }
    }
}
