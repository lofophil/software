using OmniPilot.Core.Input;
using OmniPilot.Core.Interop;
using OmniPilot.Core.Screen;

namespace OmniPilot.Core.Tests;

public class GeometryTests
{
    private static RawImage Picture(Func<int, int, int> colour)
    {
        var px = new byte[200 * 200 * 4];
        for (int y = 0; y < 200; y++) for (int x = 0; x < 200; x++) BitConverter.TryWriteBytes(px.AsSpan((y * 200 + x) * 4), colour(x, y));
        return new(new(-50, 20, 200, 200), px);
    }

    /// <summary>被挡住的窗口：没有画完的部分用窗口自己的缓冲区补上；缓冲区是空的或旧的（浏览器、视频）时不用。</summary>
    [Fact]
    public void 没有画完的部分才用缓冲区补上()
    {
        const int white = 0xFFFFFF, grey = 0xF0F0F0;
        var inside = new PixelRect(-50, 40, 200, 180);
        static int Text(int x, int y) => y % 10 < 5 && x * 7 % 11 < 4 ? 0x202020 + x % 5 : 0xFFFFFF;
        var full = Picture((x, y) => y >= 180 ? x * 3 % 7 == 0 ? 0x303030 : grey : Text(x, y));
        var noBar = Picture((x, y) => y >= 180 ? white : Text(x, y));
        var half = Picture((x, y) => y >= 90 ? white : Text(x, y));
        Assert.Equal(full.Pixels, ScreenGrabber.Fill(noBar, full, inside).Pixels);
        Assert.Equal(full.Pixels, ScreenGrabber.Fill(half, full, inside).Pixels);
        Assert.Same(full, ScreenGrabber.Fill(full, full, inside));
        foreach (var blank in new[] { Picture((_, _) => 0), Picture((_, _) => white), noBar, half }) Assert.Same(full, ScreenGrabber.Fill(full, blank, inside));
        // 标题栏由系统绘制，缓冲区中的不对，不能带过来
        var title = Picture((x, y) => y < 20 ? 0x112233 : y >= 180 ? x * 3 % 7 == 0 ? 0x303030 : grey : Text(x, y));
        Assert.Equal(full.Pixels, ScreenGrabber.Fill(noBar, title, inside).Pixels);
    }

    /// <summary>两块屏幕：第一个窗口在左边的屏幕，第二个在右边的屏幕，都要放到第一个窗口的屏幕。</summary>
    [Fact]
    public void 左右并排都放在第一个窗口的屏幕()
    {
        var d = new VirtualDesktop([new(new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 1, true), new(new(1920, 0, 2560, 1440), new(1920, 0, 2560, 1400), 1, false)]);
        WindowRef W(int id, PixelRect r, bool min = false) => new(id, id, 1, "p", "w" + id, "c", r, min);
        var (a, b) = (W(1, new(100, 100, 800, 600)), W(2, new(2500, 200, 800, 600)));
        Assert.Equal(new PixelRect(0, 0, 960, 1040), OmniPilot.Core.Tools.CoreTools.Placement("left", d, a, null));
        Assert.Equal(new PixelRect(960, 0, 960, 1040), OmniPilot.Core.Tools.CoreTools.Placement("right", d, b, a));
        Assert.Equal(new PixelRect(3200, 0, 1280, 1400), OmniPilot.Core.Tools.CoreTools.Placement("right", d, a, b));
        Assert.Equal(new PixelRect(3200, 0, 1280, 1400), OmniPilot.Core.Tools.CoreTools.Placement("right", d, b, null)); // 单独放一个窗口时仍在它自己的屏幕
    }

    public static TheoryData<int, int, int, int> Windows => new()
    {
        { -1920, 200, 1920, 1080 }, { -1500, 300, 801, 603 }, { 0, 0, 2560, 1392 }, { 333, 77, 1237, 911 }, { 2560, -300, 3840, 2160 },
        { 2701, -111, 3001, 1777 }, { -400, 250, 1300, 900 }, { 2300, 10, 900, 1300 },
    };

    [Theory, MemberData(nameof(Windows))]
    public void 三屏和不同缩放时_截图坐标换回屏幕误差不超过2像素(int x, int y, int w, int h)
    {
        var region = new PixelRect(x, y, w, h);
        var map = ScaleMap.For(region);
        Assert.True(w * map.Scale <= ScaleMap.MaxSide + 0.001 && h * map.Scale <= ScaleMap.MaxSide + 0.001);
        var d = Screens.Three;
        for (int i = 0; i <= 40; i++)
            for (int j = 0; j <= 40; j++)
            {
                var p = new PixelPoint(x + (w - 1) * i / 40, y + (h - 1) * j / 40);
                var (ix, iy) = map.ToImage(p);
                var back = map.ToScreen(Math.Round(ix), Math.Round(iy)); // 模型只会给出整数坐标
                Assert.InRange(Math.Abs(back.X - p.X), 0, 2);
                Assert.InRange(Math.Abs(back.Y - p.Y), 0, 2);
                if (!d.OnScreen(p)) continue;
                var (ax, ay) = d.ToAbsolute(p);
                Assert.InRange(ax, 0, 65535);
                Assert.InRange(ay, 0, 65535);
                Assert.Equal(p, d.FromAbsolute(ax, ay));
            }
    }

    [Theory]
    [InlineData(1.0)] [InlineData(1.25)] [InlineData(1.5)] [InlineData(1.75)] [InlineData(2.0)]
    public void 每种缩放下_绝对坐标准确到同一个像素(double scale)
    {
        int w = (int)(1920 * scale), h = (int)(1080 * scale);
        var d = new VirtualDesktop([Screens.Area(0, 0, w, h, scale, true), Screens.Area(-w, -137, w, h, scale), Screens.Area(w, 91, 1366, 768, 1)]);
        for (int x = d.Bounds.X; x < d.Bounds.Right; x += 7)
            Assert.Equal(x, d.FromAbsolute(d.ToAbsolute(new(x, 0)).X, 0).X);
        for (int y = d.Bounds.Y; y < d.Bounds.Bottom; y++)
            Assert.Equal(y, d.FromAbsolute(0, d.ToAbsolute(new(0, y)).Y).Y);
    }

    [Fact]
    public void 缩小后的截图和坐标换算一致()
    {
        // 在一张大图上画一个小方块，缩小后找到它，再换算回去
        var region = new PixelRect(-3000, -200, 3000, 1700);
        var img = new RawImage(region, new byte[region.Width * region.Height * 4]);
        var spot = new PixelPoint(-777, 1203);
        for (int dy = -3; dy <= 3; dy++)
            for (int dx = -3; dx <= 3; dx++)
                for (int k = 0; k < 4; k++) img.Pixels[((spot.Y + dy - region.Y) * region.Width + spot.X + dx - region.X) * 4 + k] = 255;
        var map = ScaleMap.For(region);
        var (px, w, h) = img.Scaled(map.Scale);
        int best = Enumerable.Range(0, w * h).MaxBy(i => px[i * 4]);
        var back = map.ToScreen(best % w, best / w);
        Assert.InRange(back.DistanceTo(spot), 0, 3); // 方块宽 7 像素，最亮处可能偏离中心
    }

    [Fact]
    public void 屏幕之间的空白不算屏幕()
    {
        Assert.False(Screens.Three.OnScreen(new(-100, 100)));
        Assert.True(Screens.Three.OnScreen(new(-100, 300)));
        Assert.True(Screens.Three.OnScreen(new(6000, -200)));
        Assert.Equal(2, Screens.Three.MonitorOf(new(6000, -200)).Scale);
    }

    private static WindowRef Win(nint h, PixelRect r) => new(h, 1, 1, "a", "t", "c", r, false);

    [Fact]
    public void 禁止的窗口只涂黑看得见的部分()
    {
        var target = Win(1, new(0, 0, 100, 100));
        var secret = Win(2, new(50, 50, 200, 100));
        // 禁止的窗口在目标后面：目标范围内看不见它
        Assert.Empty(ScreenMask.Regions([target, secret], new(0, 0, 100, 100), w => w.Hwnd == 2, _ => true));
        // 在前面：重叠部分涂黑
        Assert.Equal([new PixelRect(50, 50, 50, 50)], ScreenMask.Regions([secret, target], new(0, 0, 100, 100), w => w.Hwnd == 2, _ => true));
        // 挡在前面的窗口可能透明：仍然涂黑
        Assert.NotEmpty(ScreenMask.Regions([target, secret], new(0, 0, 100, 100), w => w.Hwnd == 2, _ => false));
    }

    [Fact]
    public void 涂黑的区域在图中是全黑()
    {
        var img = new RawImage(new(-10, -10, 40, 40), Enumerable.Repeat((byte)200, 40 * 40 * 4).ToArray());
        img.FillBlack(new(0, 0, 10, 100));
        Assert.Equal(0, img.Pixels[(10 * 40 + 10) * 4]);
        Assert.Equal(200, img.Pixels[(9 * 40 + 10) * 4]);
        Assert.Equal(200, img.Pixels[(10 * 40 + 20) * 4]);
        Assert.Equal(300, img.DiffCount(new(img.Region, Enumerable.Repeat((byte)200, 40 * 40 * 4).ToArray())));
    }
}

public class InputSenderTests
{
    private static (InputSender, FakeDevice) New(VirtualDesktop? d = null)
    {
        var f = new FakeDevice { Desktop = d ?? Screens.One };
        return (new InputSender(f, () => f.Desktop), f);
    }

    private static bool IsDown(Native.INPUT i) => i.type == Native.INPUT_KEYBOARD ? (i.u.ki.dwFlags & Native.KEYEVENTF_KEYUP) == 0
        : (i.u.mi.dwFlags & (Native.MOUSEEVENTF_LEFTDOWN | Native.MOUSEEVENTF_RIGHTDOWN)) != 0;
    private static bool IsUp(Native.INPUT i) => i.type == Native.INPUT_KEYBOARD ? (i.u.ki.dwFlags & Native.KEYEVENTF_KEYUP) != 0
        : (i.u.mi.dwFlags & (Native.MOUSEEVENTF_LEFTUP | Native.MOUSEEVENTF_RIGHTUP)) != 0;

    [Fact]
    public void 点击的按下和抬起在同一次发送中()
    {
        var (s, f) = New(Screens.Three);
        s.Click(new(-1000, 500), MouseButton.Left, 2, default);
        Assert.Equal(new PixelPoint(-1000, 500), f.Position);
        var b = f.Batches.Single(x => x.Any(IsDown));
        Assert.Equal(2, b.Count(IsDown));
        Assert.Equal(2, b.Count(IsUp));
        Assert.False(s.AnythingHeld);
    }

    [Fact]
    public async Task 所有输入都带标记()
    {
        var (s, f) = New();
        s.Click(new(5, 5), MouseButton.Right, 1, default);
        await s.TypeAsync("中a\n", default);
        await s.ScrollAsync(new(9, 9), 1, -2, default);
        s.Press(new([KeyChord.Ctrl], 'S'), default);
        await s.DragAsync(new(1, 1), new(50, 60), default);
        Assert.All(f.All, i => Assert.Equal(InputSender.Tag, i.type == Native.INPUT_KEYBOARD ? i.u.ki.dwExtraInfo : i.u.mi.dwExtraInfo));
    }

    [Fact]
    public async Task 拖动中途取消会松开鼠标()
    {
        var (s, f) = New();
        using var cts = new CancellationTokenSource(120);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => s.DragAsync(new(10, 10), new(500, 500), cts.Token));
        Assert.False(s.AnythingHeld);
        Assert.Equal(f.All.Count(IsDown), f.All.Count(IsUp));
    }

    [Fact]
    public void 取消后不再发送任何输入()
    {
        var (s, f) = New();
        var ct = new CancellationToken(true);
        Assert.ThrowsAny<OperationCanceledException>(() => s.Click(new(1, 1), MouseButton.Left, 1, ct));
        Assert.ThrowsAny<OperationCanceledException>(() => s.Press(new([], KeyChord.Enter), ct));
        Assert.Empty(f.Batches);
    }

    [Fact]
    public async Task 锁屏时释放失败会保留记录_之后再释放()
    {
        var (s, f) = New();
        var drag = s.DragAsync(new(10, 10), new(500, 500), default);
        Wait.Until(() => s.AnythingHeld, "没有按下");
        f.Refuse = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => drag);
        Assert.True(s.AnythingHeld);
        f.Refuse = false;
        Assert.True(s.ReleaseAll());
        Assert.False(s.AnythingHeld);
    }

    [Fact]
    public async Task 中文和表情逐字发送且不拆开()
    {
        var (s, f) = New();
        var text = new string('字', 15) + "😀完";
        await s.TypeAsync(text, default);
        var sent = new string(f.All.Where(i => i.type == Native.INPUT_KEYBOARD && IsDown(i)).Select(i => (char)i.u.ki.wScan).ToArray());
        Assert.Equal(text, sent);
        Assert.All(f.Batches, b => Assert.False(char.IsHighSurrogate((char)b[^1].u.ki.wScan)));
    }

    [Fact]
    public void 不在屏幕上的坐标被拒绝()
    {
        var (s, _) = New(Screens.Three);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.MoveTo(new(-100, 100), default));
    }

    [Theory]
    [InlineData("ctrl+shift+s", "Ctrl+Shift+S")] [InlineData("Enter", "Enter")] [InlineData("alt+F4", "Alt+F4")] [InlineData("win", "Win")] [InlineData("ctrl+=", "Ctrl+Plus")]
    public void 能识别快捷键(string s, string shown)
    {
        Assert.True(KeyChord.TryParse(s, out var k));
        Assert.Equal(shown, k.ToString());
    }

    [Theory]
    [InlineData("")] [InlineData("ctrl")] [InlineData("ctrl+中")] [InlineData("a+b")] [InlineData("f99")] [InlineData(null)]
    public void 无法识别的快捷键返回失败(string? s) => Assert.False(KeyChord.TryParse(s, out _));
}
