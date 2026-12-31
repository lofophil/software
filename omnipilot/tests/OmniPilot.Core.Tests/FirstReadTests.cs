using System.Diagnostics;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Interop;
using OmniPilot.Core.Overlay;
using OmniPilot.Core.Screen;
using Xunit.Abstractions;

namespace OmniPilot.Core.Tests;

/// <summary>AT2-01：大窗口第一次就要读到控件，不改用截图。只看自制测试窗口。需要已解锁的桌面。</summary>
[Trait("Kind", "Desktop")]
public class FirstReadTests(ITestOutputHelper output)
{
    /// <summary>软件刚启动、边框还没有显示过时最慢：每种大小都用新的一套。</summary>
    [Theory]
    [InlineData(1920, 1040)] [InlineData(960, 720)]
    public async Task TheFirstReadGetsTheControls(int w, int h)
    {
        Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");
        for (int round = 1; round <= 3; round++)
        {
            using var b = new Bench(desktop: true, overlay: true);
            using var app = new TestApp(x: 0, y: 0, w: w, h: h);
            var sw = Stopwatch.StartNew();
            var r = await b.Call("observe", new { window = app.Title });
            output.WriteLine($"{w}×{h} 第 {round} 套：{sw.ElapsedMilliseconds} 毫秒");
            Assert.True(r.Ok, r.Json);
            Assert.DoesNotContain("controls_unavailable", r.Json);
            Assert.Contains("点击我", r.Json);
            Assert.Null(r.ImagePng);
            Assert.True(sw.ElapsedMilliseconds < Observer.ReadTimeout.TotalMilliseconds + 200, $"{sw.ElapsedMilliseconds} 毫秒");
        }
    }

    /// <summary>对方忙了一会儿：超时后再读一次就有了，不截图。一直不回答的：改用截图，下一次不再多等。</summary>
    [Fact]
    public async Task BusyWindowsAreReadOnceMore()
    {
        Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");
        using var b = new Bench(desktop: true);
        using var app = new TestApp();
        async Task<(ToolResult R, long Ms)> Look() { var sw = Stopwatch.StartNew(); return (await b.Call("observe", new { window = app.Title }), sw.ElapsedMilliseconds); }
        void Hang(int ms) { Native.PostMessageW(app.Window.Hwnd, 0x8000 + 77, ms, 0); Thread.Sleep(50); }

        Hang(1100);
        var (busy, took) = await Look();
        output.WriteLine($"忙 1.1 秒：{took} 毫秒");
        Assert.DoesNotContain("controls_unavailable", busy.Json);
        Assert.Contains("点击我", busy.Json);
        Assert.Null(busy.ImagePng);

        Hang(6500);
        var (first, twice) = await Look();
        var (second, once) = await Look();
        output.WriteLine($"一直不回答：第一次 {twice} 毫秒，第二次 {once} 毫秒");
        foreach (var r in new[] { first, second }) { Assert.Contains("controls_unavailable", r.Json); Assert.NotNull(r.ImagePng); }
        Assert.True(once < twice - 400, $"第二次没有少等：{twice} → {once} 毫秒");
    }
}

/// <summary>边框由四条窄窗口组成，位置和原来的一圈相同，画起来很省。不显示窗口。</summary>
public class BorderTests
{
    [Theory]
    [InlineData(1)] [InlineData(1.5)] [InlineData(2)]
    public void FourThinEdgesAroundTheWindow(double scale)
    {
        var w = new PixelRect(300, 200, 1920, 1040);
        var all = WindowBorder.Around(w, scale);
        var edges = WindowBorder.Split(all, scale);
        Assert.Equal(all, edges.Aggregate((a, x) => a.Union(x)));
        Assert.All(edges, e => Assert.True(e.Intersect(w).IsEmpty, $"挡住窗口的内容：{e}"));
        for (int i = 0; i < 4; i++) for (int j = i + 1; j < 4; j++) Assert.True(edges[i].Intersect(edges[j]).IsEmpty, $"{edges[i]} 和 {edges[j]} 重叠");
        Assert.True(edges.Sum(e => (long)e.Width * e.Height) < (long)all.Width * all.Height / 10);
    }
}
