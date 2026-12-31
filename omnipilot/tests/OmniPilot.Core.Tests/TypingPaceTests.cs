using System.Diagnostics;
using OmniPilot.Core.Input;

namespace OmniPilot.Core.Tests;

/// <summary>输入速度的规则，用模拟的文字框，不发送按键。</summary>
public class TypingPaceTests
{
    /// <summary>每 ms 毫秒处理一个字的文字框。</summary>
    private sealed class Box(double ms, bool readable = true, bool oneByOne = false, bool hidden = false) : ITypingTarget
    {
        /// <summary>画面：show 正常显示，still 从不变化，movie 一直在变，none 取不到。</summary>
        public string Screen = "none";
        private int _shown = -1, _looks;
        public Task<bool?> ChangedAsync(CancellationToken ct)
        {
            if (Screen == "none") return Task.FromResult<bool?>(null);
            int before = _shown;
            _shown = Done;
            return Task.FromResult<bool?>(before >= 0 && (Screen == "movie" || Screen == "show" && _shown != before) && ++_looks > 0);
        }
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _done, _last;
        public int Queued, Refocused, Animating;
        public bool Responds = true, Focused = true, Stuck;
        public Exception? Fail;
        public int Done { get { Step(); return (int)_done; } }
        private void Step()
        {
            double now = _clock.Elapsed.TotalMilliseconds;
            _done = Stuck ? _done : Math.Min(Queued, _done + (now - _last) / ms);
            if ((int)_done == Queued) _done = Queued;
            _last = now;
        }
        public void Add(int n) { Step(); Queued += n; }
        public void Check() { if (Fail is not null) throw Fail; }
        public bool OneByOne => oneByOne;
        public Task RefocusAsync(CancellationToken ct) { Refocused++; return Task.CompletedTask; }
        public Task<int?> LengthAsync(CancellationToken ct) => Task.FromResult(readable ? 100 + Done : (int?)null);
        public Task<bool> StillFocusedAsync(CancellationToken ct) => Task.FromResult(Focused);
        /// <summary>正在处理一个字时，要处理完才回答。</summary>
        public async Task<int?> ReplyAsync(CancellationToken ct)
        {
            if (!Responds) return null;
            if (hidden || Done == Queued || Stuck) return Animating;
            await Task.Delay((int)Math.Ceiling(ms), ct);
            return (int)Math.Ceiling(ms);
        }
    }

    /// <summary>发送 count 个字，返回任何时候没有处理的字最多有多少，不计开始的 500 毫秒。</summary>
    private static async Task<int> Type(TypingPace p, Box b, int count)
    {
        int most = 0;
        var sw = Stopwatch.StartNew();
        await p.StartAsync(default);
        for (int sent = 0; sent < count;)
        {
            int n = Math.Min(count - sent, await p.RoomAsync(default));
            b.Add(n);
            p.Sent(n);
            sent += n;
            if (sw.ElapsedMilliseconds > 500) most = Math.Max(most, b.Queued - b.Done);
        }
        await p.DrainAsync(default);
        return most;
    }

    /// <summary>目标每秒处理 30 到 1000 字：停止时还没有处理的字，都要在 1 秒内处理完。</summary>
    [Theory]
    [InlineData(33)] [InlineData(12)] [InlineData(4)] [InlineData(1)]
    public async Task 没有处理的字很快就能处理完(double ms)
    {
        var b = new Box(ms);
        int most = await Type(new(b), b, (int)Math.Min(1500, 2500 / ms));
        Assert.True(most * ms < 800, $"最多积压 {most} 字，要 {most * ms} 毫秒");
        Assert.True(most <= TypingPace.MaxPending);
        Assert.Equal(b.Queued, b.Done);
    }

    [Fact]
    public async Task 逐字确认时_最多一个字没有处理()
    {
        var b = new Box(2, oneByOne: true);
        Assert.InRange(await Type(new(b), b, 300), 0, 1);
    }

    /// <summary>读不到字数时，每秒不超过约 90 字。</summary>
    [Fact]
    public async Task 读不到字数时限制速度()
    {
        var b = new Box(1, readable: false);
        var p = new TypingPace(b);
        var sw = Stopwatch.StartNew();
        await Type(p, b, 120);
        Assert.True(p.Blind);
        Assert.True(sw.ElapsedMilliseconds > 1200, $"用了 {sw.ElapsedMilliseconds} 毫秒");
    }

    /// <summary>读不到字数、处理又慢的软件：没有处理的字也要在 1 秒内处理完，不能越积越多。</summary>
    [Theory]
    [InlineData(33)] [InlineData(12)] [InlineData(100)] [InlineData(200)]
    public async Task 读不到字数又很慢时_没有处理的字很快就能处理完(double ms)
    {
        var b = new Box(ms, readable: false);
        var p = new TypingPace(b);
        int most = await Type(p, b, (int)Math.Min(200, 2500 / ms));
        Assert.True(p.Blind);
        Assert.True(most * ms < 800, $"最多积压 {most} 字，要 {most * ms} 毫秒");
    }

    /// <summary>不停播放动画的软件一直答得慢，但不能因此一直不输入。</summary>
    [Fact]
    public async Task 一直很忙的软件也能输入()
    {
        var b = new Box(1, readable: false) { Animating = 12 };
        var p = new TypingPace(b);
        var sw = Stopwatch.StartNew();
        await Type(p, b, 100);
        Assert.InRange(sw.ElapsedMilliseconds, 1000, 6000);
    }

    /// <summary>总是马上回答消息、读不到字数的慢软件：看画面有没有跟上。任何时候停止，剩下的文字都在 1 秒内出现完。</summary>
    [Theory]
    [InlineData(33)] [InlineData(10)] [InlineData(100)] [InlineData(200)]
    public async Task 看不出忙不忙时_看画面有没有跟上(double ms)
    {
        var b = new Box(ms, readable: false, hidden: true) { Screen = "show" };
        var p = new TypingPace(b);
        int most = await Type(p, b, (int)Math.Clamp(5000 / ms, 12, 200));
        Assert.True(p.Blind);
        Assert.True(most * ms < 800, $"最多积压 {most} 字，要 {most * ms} 毫秒");
        Assert.Equal(b.Queued, b.Done); // 结束时已经全部出现
    }

    /// <summary>画面看不出来时，只限制速度，不会一直等下去。</summary>
    [Theory]
    [InlineData("none", 3000)] [InlineData("still", 7000)] [InlineData("movie", 9000)]
    public async Task 画面看不出来时也能输入(string screen, int within)
    {
        var b = new Box(1, readable: false, hidden: true) { Screen = screen };
        var sw = Stopwatch.StartNew();
        await Type(new(b), b, 100);
        Assert.InRange(sw.ElapsedMilliseconds, 1000, within);
    }

    /// <summary>光标只有很窄的一条，它闪烁不算画面有变化。</summary>
    [Fact]
    public void 光标闪烁不算变化()
    {
        var at = new Screen.PixelRect(10, 10, 60, 30);
        Screen.RawImage Draw(int x, int width)
        {
            var img = new Screen.RawImage(at, new byte[at.Width * at.Height * 4]);
            for (int y = 5; y < 25; y++) for (int i = x; i < x + width; i++) img.Pixels[(y * at.Width + i) * 4] = 255;
            return img;
        }
        Assert.False(Draw(20, 2).ChangedWider(Draw(20, 0), 4));
        Assert.True(Draw(20, 9).ChangedWider(Draw(20, 0), 4));
        Assert.True(Draw(20, 2).ChangedWider(Draw(30, 2), 4)); // 光标移动了
    }

    [Fact]
    public async Task 目标没有响应时不继续发送()
    {
        var b = new Box(1, readable: false) { Responds = false };
        var p = new TypingPace(b);
        await p.StartAsync(default);
        var room = p.RoomAsync(default);
        await Task.Delay(400);
        Assert.False(room.IsCompleted);
        b.Responds = true;
        Assert.InRange(await room.WaitAsync(TimeSpan.FromSeconds(2)), 1, 16);
    }

    /// <summary>文字框不再增加：焦点不在了就报错；还在时改为限速。</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task 字数不再变化时(bool focused)
    {
        var b = new Box(1);
        var p = new TypingPace(b);
        await Type(p, b, 40);
        (b.Stuck, b.Focused) = (true, focused);
        b.Add(4);
        p.Sent(4);
        if (focused) { await p.DrainAsync(default); Assert.True(p.Blind); }
        else await Assert.ThrowsAsync<InvalidOperationException>(() => p.DrainAsync(default));
    }

    [Fact]
    public async Task 换了窗口或取消时马上停下()
    {
        var b = new Box(20);
        var p = new TypingPace(b);
        await p.StartAsync(default);
        b.Add(6);
        p.Sent(6);
        b.Fail = new InvalidOperationException("前台换了窗口");
        await Assert.ThrowsAsync<InvalidOperationException>(() => p.DrainAsync(default));
        b.Fail = null;
        using var stop = new CancellationTokenSource(30);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => p.DrainAsync(stop.Token));
    }
}
