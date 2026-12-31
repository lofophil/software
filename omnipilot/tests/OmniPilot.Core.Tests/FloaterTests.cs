using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Interop;
using OmniPilot.Core.Overlay;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using Xunit.Abstractions;

namespace OmniPilot.Core.Tests;

/// <summary>语音浮标的状态、位置和画面。这里不显示窗口。</summary>
public class FloaterTests
{
    /// <summary>六种状态各不相同，同时发生时显示最重要的一种。</summary>
    [Theory]
    [InlineData(false, false, false, false, false, FloaterMode.MicOff)]
    [InlineData(false, true, false, false, false, FloaterMode.Standby)]
    [InlineData(false, true, true, false, false, FloaterMode.Uploading)]
    [InlineData(false, true, true, true, false, FloaterMode.Processing)]
    [InlineData(false, true, false, true, true, FloaterMode.Speaking)]
    [InlineData(true, true, true, true, true, FloaterMode.Operating)]
    public void ShowsTheMostImportantState(bool seeing, bool hearing, bool uploading, bool working, bool speaking, FloaterMode mode) =>
        Assert.Equal(mode, FloaterView.Choose(new(seeing, seeing ? "记事本" : null, hearing, uploading), working, speaking));

    /// <summary>没有 Codex 和 API 时用本机语音：写明只能做基本操作；有声音上传或麦克风关闭时，仍显示真实情况。</summary>
    [Theory]
    [InlineData("zh")] [InlineData("en")]
    public void SaysWhenOnlyBasicCommandsWork(string language)
    {
        var t = new TextCatalog { Language = language };
        FloaterView View(bool hearing, bool uploading, LocalVoice local, string? work = null) => OverlayHost.View(t, new(false, null, hearing, uploading), work, false, false, "", null, local);

        var ready = View(true, false, LocalVoice.Ready);
        Assert.Equal((FloaterMode.Standby, t["core.floater.short.local"], t["core.floater.local"], false), (ready.Mode, ready.Label, ready.Title, ready.Waves));
        var hears = View(true, false, LocalVoice.Hearing);
        Assert.Equal((FloaterMode.Standby, t["core.floater.short.local_hearing"], t["core.floater.local"], true), (hears.Mode, hears.Label, hears.Title, hears.Waves));
        foreach (var local in Enum.GetValues<LocalVoice>())
        {
            Assert.Equal(View(true, true, LocalVoice.None), View(true, true, local));
            Assert.Equal(View(false, false, LocalVoice.None), View(false, false, local));
            Assert.Equal(View(true, false, LocalVoice.None, "x"), View(true, false, local, "x"));
        }
        Assert.Equal(t["core.floater.short.standby"], View(true, false, LocalVoice.None).Label);
    }

    [Fact]
    public void RemembersTheEdgeItIsNearestTo()
    {
        var m = Screens.One.Monitors[0];
        var right = FloaterSpot.From(new(1700, 300, 120, 40), m);
        Assert.Equal(new(true, 1820, 320), right);
        Assert.Equal(right, FloaterSpot.Parse(right.ToString()));
        // 文字变长时向屏幕里面伸，不会离开屏幕
        Assert.Equal(new PixelRect(1620, 300, 200, 40), right.Pill(m, 200, 40));
        var left = FloaterSpot.From(new(30, 300, 120, 40), m);
        Assert.Equal(new PixelRect(30, 300, 200, 40), left.Pill(m, 200, 40));
        foreach (var bad in new[] { "", "R,1", "X,1,2", "R,a,2" }) Assert.Null(FloaterSpot.Parse(bad));
    }

    /// <summary>屏幕变少或变小后，浮标回到看得见的地方；屏幕接回来后回到原处。</summary>
    [Fact]
    public void ComesBackOnScreen()
    {
        var spot = new FloaterSpot(true, 6000, 1500); // 在右边的第三块屏幕上
        Assert.Equal(Screens.Three.Monitors[2], spot.Monitor(Screens.Three));
        var m = spot.Monitor(Screens.One);
        var pill = spot.Pill(m, 120, 40);
        Assert.Equal(pill, m.Work.Intersect(pill));
        Assert.Equal(1920, pill.Right);
        Assert.Equal(new PixelRect(5880, 1480, 120, 40), spot.Pill(spot.Monitor(Screens.Three), 120, 40));
    }

    [Fact]
    public void FourCornersStayInsideTheWorkArea()
    {
        foreach (var m in Screens.Three.Monitors)
        {
            var all = Enumerable.Range(0, 4).Select(i => FloaterSpot.Corner(m, new(0, 0, 120, 40), i).Pill(m, 120, 40)).ToList();
            Assert.Equal(4, all.Distinct().Count());
            Assert.All(all, p => Assert.Equal(p, m.Work.Intersect(p)));
        }
    }

    private static void OnUi(Action a)
    {
        Exception? failed = null;
        var t = new Thread(() => { try { a(); } catch (Exception e) { failed = e; } finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (failed is not null) throw new Xunit.Sdk.XunitException(failed.ToString());
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is UIElement { Visibility: not Visibility.Visible }) continue;
            if (c is T t) yield return t;
            foreach (var x in All<T>(c)) yield return x;
        }
    }

    /// <summary>一：正在操作或处理时换了来源，小条上写明现在用哪一种额度，“停止”还在；点开看得到重置时间和费用上限。平常的结果仍不盖住状态。</summary>
    [Theory]
    [InlineData("zh")] [InlineData("en")]
    public void HintsShowWhileWorking(string language) => OnUi(() =>
    {
        var t = new TextCatalog { Language = language };
        bool zh = language == "zh";
        var (title, text) = zh ? ("已改用 OpenAI API（按用量收费）", "Codex 的额度用完了，后面的步骤改用 OpenAI API，会按用量收费。01-02 08:00 重置后自动切回。费用上限：本次 $1.00，今天 $5.00。")
            : ("Now using OpenAI API (billed)", "Claude Code has reached its limit. OpenAI API is used for the next steps and is billed by usage. Switches back after the reset at 01-02 08:00. Cost limits: $1.00 for this task, $5.00 for today.");
        foreach (var seeing in new[] { true, false })
        {
            var plain = OverlayHost.View(t, new(seeing, seeing ? "记事本" : null, true, false), "示例要求", false, false, "", (title, text));
            Assert.True(plain.Busy);
            var f = new Floater(t, ThemeName.Light, null, _ => { }, _ => { }, () => { });
            var root = (FrameworkElement)f.Content;
            List<string> Words(FloaterView v, bool open)
            {
                if (open) f.ExpandForTest(v); else f.Fill(v);
                root.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
                root.Arrange(new(root.DesiredSize));
                root.UpdateLayout();
                foreach (var x in All<TextBlock>(root))
                {
                    var need = new TextBlock { Text = x.Text, FontSize = x.FontSize, FontWeight = x.FontWeight, FontFamily = f.FontFamily, TextWrapping = x.TextWrapping };
                    need.Measure(new(x.TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : x.ActualWidth + 0.5, double.PositiveInfinity));
                    Assert.True(need.DesiredSize.Width <= x.ActualWidth + 1 && need.DesiredSize.Height <= x.ActualHeight + 1, $"“{x.Text}”需要 {need.DesiredSize}，只有 {x.RenderSize}");
                }
                return [.. All<TextBlock>(root).Select(x => x.Text)];
            }
            Assert.DoesNotContain(title, Words(plain, false)); // 普通结果
            var small = Words(plain with { Hint = true }, false);
            Assert.Equal([title, t["core.stop"]], small);
            Assert.InRange(root.DesiredSize.Height, 30, 60); // 还是一个小条
            var open = Words(plain with { Hint = true }, true);
            Assert.Contains(text, open);
            Assert.Contains(t["core.stop"], open);
            Assert.DoesNotContain(t["core.floater.open"], open); // 内容都在这里，没有别的全文
        }
    });

    /// <summary>六种状态的中英文、浅色深色画面：文字没有被截断，图标和颜色互不相同，英文界面没有中文。</summary>
    [Theory]
    [InlineData("zh", ThemeName.Light)] [InlineData("zh", ThemeName.Dark)] [InlineData("en", ThemeName.Light)] [InlineData("en", ThemeName.Dark)]
    public void EveryStateIsReadable(string language, ThemeName theme) => OnUi(() =>
    {
        var t = new TextCatalog { Language = language };
        bool zh = language == "zh";
        var looks = new HashSet<string>();
        var column = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(120, 130, 140)) };
        var work = zh ? "把上午的会议记录整理成三条要点，再写进记事本" : "Turn this morning's meeting notes into three points and put them in Notepad";
        var answer = zh ? "会议定在周五下午三点，地点是二楼。需要带上季度的数据，另外请提前十分钟到。" : "The meeting is on Friday at three, on the second floor. Bring last quarter's numbers and arrive ten minutes early.";
        foreach (var (mode, local) in Enum.GetValues<FloaterMode>().Select(m => (m, LocalVoice.None)).Concat([(FloaterMode.Standby, LocalVoice.Ready), (FloaterMode.Standby, LocalVoice.Hearing)]))
        {
            var s = new SensingState(mode == FloaterMode.Operating, zh ? "无标题 - 记事本" : "Untitled - Notepad", mode != FloaterMode.MicOff, mode is FloaterMode.Uploading or FloaterMode.Processing);
            var v = OverlayHost.View(t, s, mode == FloaterMode.Processing ? work : null, mode == FloaterMode.Speaking, false, mode == FloaterMode.Operating ? t.Format("core.status.step", 2, 3, zh ? "输入文字" : "Type text") : "",
                mode == FloaterMode.Speaking ? (zh ? "已完成：会议什么时候" : "Done: when is the meeting", answer) : null, local);
            Assert.Equal(mode, v.Mode);
            var f = new Floater(t, theme, null, _ => { }, _ => { }, () => { });
            f.Fill(v);
            var root = (FrameworkElement)f.Content;
            root.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            root.Arrange(new(root.DesiredSize));
            root.UpdateLayout();
            // 1.1.1 第 4 条：任何状态都只有一个小条；做事时小条上有“停止”，没有别的按钮
            Assert.InRange(root.DesiredSize.Height, 30, 60);
            Assert.InRange(root.DesiredSize.Width, 60, 330);
            var small = All<TextBlock>(root).Select(x => x.Text).ToList();
            Assert.Equal(mode >= FloaterMode.Processing, small.Contains(t["core.stop"]));
            Assert.DoesNotContain(t["core.more"], small);
            Assert.False(f.Expanded);
            // 用户点开以后才有详情。没有显示的窗口不能调用 Expanded，直接填入
            f.ExpandForTest(v);
            root.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            root.Arrange(new(root.DesiredSize));
            root.UpdateLayout();
            Assert.True(root.DesiredSize.Height > (mode >= FloaterMode.Processing ? 100 : 60), $"{mode} {local} 展开后高 {root.DesiredSize.Height}");
            foreach (var x in All<TextBlock>(root))
            {
                Assert.True(x.Text.Length > 0);
                if (!zh) Assert.DoesNotContain(x.Text, c => c is >= '一' and <= '鿿');
                var need = new TextBlock { Text = x.Text, FontSize = x.FontSize, FontWeight = x.FontWeight, FontFamily = f.FontFamily, TextWrapping = x.TextWrapping };
                need.Measure(new(x.TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : x.ActualWidth + 0.5, double.PositiveInfinity));
                Assert.True(need.DesiredSize.Width <= x.ActualWidth + 1 && need.DesiredSize.Height <= x.ActualHeight + 1, $"{mode}：“{x.Text}”需要 {need.DesiredSize}，只有 {x.RenderSize}");
            }
            var words = All<TextBlock>(root).Select(x => x.Text).ToList();
            Assert.Equal(mode >= FloaterMode.Processing, words.Contains(t["core.stop"]) && words.Contains(t["core.more"]));
            if (mode == FloaterMode.Operating) Assert.Contains(words, w => w.Contains(zh ? "记事本" : "Notepad"));
            var icon = All<System.Windows.Shapes.Path>(root).Single();
            Assert.True(looks.Add(icon.Data + "|" + small[0]), $"{mode} {local} 和别的状态看不出区别");
            f.Content = null;
            column.Children.Add(new Border { Child = root, Padding = new(12), HorizontalAlignment = HorizontalAlignment.Left });
        }
        if (Environment.GetEnvironmentVariable("OMNIPILOT_SHOTS") is not { Length: > 0 } dir) return;
        column.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, new FontFamily("Microsoft YaHei UI, Segoe UI"));
        column.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        column.Arrange(new(column.DesiredSize));
        column.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)(column.ActualWidth * 1.5), (int)(column.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
        bmp.Render(column);
        Directory.CreateDirectory(dir);
        using var file = File.Create(System.IO.Path.Combine(dir, $"floater-{language}-{theme}.png"));
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } }.Save(file);
    });
}

/// <summary>真的显示浮标，用没有标记的鼠标输入代替用户。需要已解锁的桌面。</summary>
[Trait("Kind", "Desktop")]
public class FloaterDesktopTests(ITestOutputHelper output)
{
    private static WindowRef? Window => WindowService.TopLevel().FirstOrDefault(w => w.IsOwn && w.Title == Floater.WindowTitle);

    private static unsafe void Button(uint flag, bool own = false)
    {
        var i = new Native.INPUT { type = Native.INPUT_MOUSE, u = { mi = new() { dwFlags = flag, dwExtraInfo = own ? OmniPilot.Core.Input.InputSender.Tag : 0 } } };
        Native.SendInput(1, &i, sizeof(Native.INPUT));
    }
    private const uint LeftDown = 2, LeftUp = 4, RightDown = 8, RightUp = 16;

    [System.Runtime.InteropServices.DllImport("user32")] private static extern int SetCursorPos(int x, int y);
    private static void PointAt(PixelPoint p) { Assert.NotEqual(0, SetCursorPos(p.X, p.Y)); Thread.Sleep(60); }

    /// <summary>小条靠右放，右边缘和高度不变就是没有动。Windows 会把刚显示的窗口加宽到最小宽度，多出的部分是透明的。</summary>
    private static bool SamePlace(PixelRect a, PixelRect b) => (a.Right, a.Y, a.Bottom) == (b.Right, b.Y, b.Bottom);

    /// <summary>一：操作途中的提示：小条变宽写出提示，不展开；任务马上做完时，提示至少留 4 秒再显示结果；新任务开始也不会清掉它。</summary>
    [Fact]
    public void 操作途中的提示留够时间再消失()
    {
        Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");
        var dir = TempData.New();
        try
        {
            using var core = new CoreServices(new CoreOptions { DataDir = dir, InstallHooks = false });
            core.Floater!.SetWork("示例要求");
            Wait.Until(() => Window is not null && core.Floater.Bounds.Width > 0, "没有显示浮标");
            Thread.Sleep(300);
            var working = core.Floater.Bounds;
            core.Floater.ShowHint("已改用 OpenAI API（按用量收费）", "示例说明");
            Wait.Until(() => core.Floater.Bounds.Width > working.Width + 60, "忙的时候没有显示提示");
            var hint = core.Floater.Bounds;
            Assert.Equal(working.Height, hint.Height);
            core.Floater.ShowResult("已完成", "", 0);
            core.Floater.SetWork(null);
            core.Floater.SetWork("下一个");
            Thread.Sleep(2500);
            Assert.InRange(core.Floater.Bounds.Width, hint.Width - 2, hint.Width + 2);
            Wait.Until(() => core.Floater.Bounds.Width <= working.Width + 2, "提示没有消失", 12000);
        }
        finally { TempData.Delete(dir); }
    }

    /// <summary>
    /// 一直显示、不抢焦点、不在任务栏；点一下、按住、右键各有作用；拖动后重新启动位置相同；本软件自己的点击没有作用。
    /// </summary>
    [Fact]
    public void 浮标可以点_按住_拖动_并记住位置()
    {
        Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");
        var dir = TempData.New();
        Assert.True(Native.GetCursorPos(out var home));
        try
        {
            PixelRect dropped;
            using (var core = new CoreServices(new CoreOptions { DataDir = dir, InstallHooks = false }))
            {
                var got = new List<FloaterCommand>();
                core.Floater!.Command += (c, _) => { lock (got) got.Add(c); };
                FloaterCommand[] Got() { lock (got) { FloaterCommand[] x = [.. got]; got.Clear(); return x; } }
                Wait.Until(() => Window is not null, "没有显示浮标");
                Thread.Sleep(300);
                var before = Native.GetForegroundWindow();
                long style = Native.GetWindowLongPtrW(Window!.Hwnd, Native.GWL_EXSTYLE);
                Assert.Equal(Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW, style & (Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
                Assert.Equal(0, style & 0x40000); // 没有任务栏按钮

                var c = core.Floater.Bounds.Center;
                PointAt(c);
                Button(LeftDown, own: true); Button(LeftUp, own: true);
                Thread.Sleep(200);
                Assert.Empty(Got()); // 模型不能替用户点浮标

                Button(LeftDown); Thread.Sleep(80); Button(LeftUp);
                Thread.Sleep(200);
                Assert.Empty(Got()); // 点一下只展开详情，再点一下收起
                Wait.Until(() => core.Floater.Bounds.Height > 80, "点击后没有展开");
                PointAt(core.OverlayUi!.PillForTest.Center);
                Button(LeftDown); Thread.Sleep(80); Button(LeftUp);
                Wait.Until(() => core.Floater.Bounds.Height < 80, "再点一下没有收起");
                PointAt(c);
                Button(LeftDown); Thread.Sleep(700); Button(LeftUp);
                Thread.Sleep(200);
                Assert.Equal([FloaterCommand.HoldStart, FloaterCommand.HoldEnd], Got());
                Button(RightDown); Button(RightUp);
                Thread.Sleep(200);
                Assert.Equal([FloaterCommand.Menu], Got());

                var from = core.Floater.Bounds;
                Button(LeftDown);
                for (int i = 1; i <= 10; i++) PointAt(new(c.X - 40 * i, c.Y - 25 * i));
                Button(LeftUp);
                Thread.Sleep(300);
                Assert.Empty(Got()); // 拖动不算点击
                dropped = core.Floater.Bounds;
                output.WriteLine($"从 {from} 拖到 {dropped}");
                Assert.InRange(dropped.X - from.X, -404, -396);
                Assert.InRange(dropped.Y - from.Y, -254, -246);
                Assert.Equal(before, Native.GetForegroundWindow()); // 整个过程没有抢走焦点

                // 处理、朗读和操作时都只是一个小条，不会自己展开；挡住要点的位置时让开，操作结束后回来
                core.Floater.SetWork("示例要求");
                core.Floater.SetSpeaking(true);
                Thread.Sleep(400);
                Assert.True(SamePlace(core.Floater.Bounds, dropped), "处理时位置或高度变了：" + core.Floater.Bounds);
                core.Floater.SetSpeaking(false);
                core.Floater.ShowProblem("没有完成：示例", "示例原因", 0);
                core.Floater.SetWork(null);
                Thread.Sleep(400);
                Assert.True(SamePlace(core.Floater.Bounds, dropped), "没有完成时弹出了别的内容：" + core.Floater.Bounds);
                core.Sensing.SetSeeing(true, "示例窗口");
                Thread.Sleep(400);
                Assert.True(SamePlace(core.Floater.Bounds, dropped), "操作时展开了：" + core.Floater.Bounds);
                ((IOverlay)core.OverlayUi!).KeepClear(dropped.Center);
                Assert.False(core.Floater.Bounds.Contains(dropped.Center));
                core.Sensing.SetSeeing(false, null);
                Wait.Until(() => SamePlace(core.Floater.Bounds, dropped), "没有回到原来的位置");
            }
            using (var core = new CoreServices(new CoreOptions { DataDir = dir, InstallHooks = false }))
            {
                Wait.Until(() => SamePlace(core.Floater!.Bounds, dropped), "重新启动后位置不同：" + core.Floater!.Bounds);
                // 本机语音：文字变长（待命 → 基本操作 → 正在听指令），右边缘不动；结束后变回来
                core.Sensing.SetHearing(true, false);
                Wait.Until(() => core.Floater!.Bounds.Width < dropped.Width, "没有显示待命");
                var standby = core.Floater!.Bounds;
                core.Floater.SetLocalVoice(LocalVoice.Ready);
                Wait.Until(() => core.Floater.Bounds.Width > standby.Width, "没有显示基本操作");
                var ready = core.Floater.Bounds;
                core.Floater.SetLocalVoice(LocalVoice.Hearing);
                Wait.Until(() => core.Floater.Bounds.Width > ready.Width, "没有显示正在听指令");
                Assert.True(SamePlace(core.Floater.Bounds, dropped));
                core.Floater.SetLocalVoice(LocalVoice.None);
                Wait.Until(() => core.Floater.Bounds == standby, "没有变回待命");
            }
        }
        finally { _ = SetCursorPos(home.X, home.Y); TempData.Delete(dir); }
    }
}
