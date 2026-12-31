using System.Diagnostics;
using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Engine.Sources;
using OmniPilot.Mocks;
using Xunit.Abstractions;

namespace OmniPilot.Engine.Tests;

/// <summary>自制测试窗口。只结束自己启动的进程。</summary>
internal sealed class TestApp : IDisposable
{
    private readonly Process _p;
    private readonly string _log;
    public readonly string Title = "测试窗口 " + Guid.NewGuid().ToString("N")[..6];

    private TestApp(string dir)
    {
        _log = Path.Combine(dir, Guid.NewGuid().ToString("N")[..8] + ".log");
        var si = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "OmniPilot.TestWindow.exe")) { UseShellExecute = false };
        foreach (var a in new[] { "--title", Title, "--log", _log, "--x", "80", "--y", "40", "--w", "960", "--h", "700" }) si.ArgumentList.Add(a);
        _p = Process.Start(si)!;
    }

    public static async Task<TestApp> Start(string dir)
    {
        var a = new TestApp(dir);
        await Until.True(() => a.Lines.Contains("ready") && a.Window is not null, "测试窗口");
        await Task.Delay(150);
        return a;
    }

    public WindowRef? Window => WindowService.TopLevel().FirstOrDefault(w => w.Pid == _p.Id && w.Title == Title);
    public IReadOnlyList<string> Lines
    {
        get
        {
            if (!File.Exists(_log)) return [];
            using var f = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return new StreamReader(f).ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        }
    }

    public void Dispose()
    {
        if (!_p.HasExited) { _p.Kill(); _p.WaitForExit(3000); }
        _p.Dispose();
    }
}

/// <summary>在真实桌面上只操作自制测试窗口、记事本和计算器。需要已解锁的桌面，不能和其他桌面测试同时运行。</summary>
[Trait("Kind", "Desktop")]
public class DesktopTests(ITestOutputHelper output)
{
    private static void NeedDesktop() => Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");

    private void Dump(Bench b, Tasks.EngineTask t)
    {
        output.WriteLine($"{t.Status} {t.Note}");
        foreach (var s in b.Core.History.Steps(t.Id)) output.WriteLine($"  {s.Tool} {s.State} 执行 {s.MsAct} 检查 {s.MsVerify} {s.Note}");
    }

    /// <summary>A12：真的打开软件，不用模型。用真实的软件索引和系统打开方式。</summary>
    [Theory]
    [InlineData("打开记事本", "notepad")]
    [InlineData("open calculator", "win32calc,CalculatorApp,ApplicationFrameHost,calc")]
    public async Task OpensRealApps(string say, string processes)
    {
        NeedDesktop();
        var names = processes.Split(',');
        bool Match(WindowRef w) => names.Contains(Path.GetFileNameWithoutExtension(w.Process), StringComparer.OrdinalIgnoreCase);
        var before = WindowService.TopLevel().Where(Match).Select(w => w.Hwnd).ToHashSet();
        await using var b = new Bench(new() { RealApps = true });
        Process? mine = null;
        try
        {
            var t = await b.Run(say);
            Dump(b, t);
            Assert.Equal((TaskState.Completed, true), (t.Status, t.Direct));
            var w = WindowService.TopLevel().FirstOrDefault(x => Match(x) && !before.Contains(x.Hwnd));
            Assert.NotNull(w);
            mine = Process.GetProcessById(w.Pid);
            Assert.Equal(0, b.Codex.Turns);
        }
        finally
        {
            // 只关闭这次测试新打开的窗口
            if (mine is not null) { mine.CloseMainWindow(); if (!mine.WaitForExit(3000) && !names[0].Equals("ApplicationFrameHost")) output.WriteLine("窗口没有在 3 秒内关闭"); mine.Dispose(); }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32")] private static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32")] private static extern void mouse_event(uint flags, int x, int y, int data, nuint extra);

    /// <summary>代替用户用鼠标点一下这个窗口。之后系统认为用户正在用它，后台启动的软件不能自己到前面。</summary>
    private static async Task ClickLikeAUser(TestApp app)
    {
        var at = app.Window!.Bounds;
        SetCursorPos(at.X + at.Width - 30, at.Bottom - 30);
        mouse_event(2, 0, 0, 0, 0);
        mouse_event(4, 0, 0, 0, 0);
        await Until.True(() => WindowService.Foreground()?.Title == app.Title, "测试窗口到前面");
        await Task.Delay(200);
    }

    [System.Runtime.InteropServices.DllImport("user32")] private static extern bool GetCursorPos(out System.Drawing.Point p);

    /// <summary>不经过模型：在当前窗口的输入框里输入文字、按回车，再移动鼠标。文字不会写进别的窗口，鼠标不点击。</summary>
    [Fact]
    public async Task TypesPressesAndMovesTheMouseInTheCurrentWindow()
    {
        NeedDesktop();
        await using var b = new Bench(new() { RealApps = true });
        using var app = await TestApp.Start(b.Dir);
        await ClickLikeAUser(app);
        var box = await Task.Run(() =>
        {
            using var a = new FlaUI.UIA3.UIA3Automation();
            return a.FromHandle(app.Window!.Hwnd).FindFirstDescendant("SearchBox")!.BoundingRectangle;
        });
        SetCursorPos(box.X + box.Width / 2, box.Y + box.Height / 2);
        mouse_event(2, 0, 0, 0, 0);
        mouse_event(4, 0, 0, 0, 0);
        await Task.Delay(300);
        async Task Do(string say)
        {
            var t = await b.Run(say);
            Dump(b, t);
            Assert.Equal((TaskState.Completed, true), (t.Status, t.Direct));
        }
        await Do("输入今天 abc 123");
        await Do("按回车");
        await Until.True(() => app.Lines.Contains("search:今天 abc 123"), "输入框收到文字和回车");
        int lines = app.Lines.Count;
        var screen = System.Windows.Forms.Screen.FromPoint(new(box.X, box.Y)).Bounds;
        await Do("鼠标移到中间");
        GetCursorPos(out var middle);
        Assert.InRange(middle.X, screen.X + screen.Width / 2 - 3, screen.X + screen.Width / 2 + 3);
        await Do("鼠标往下一点");
        GetCursorPos(out var lower);
        Assert.InRange(lower.Y - middle.Y, 70, 330); // 80 × 缩放
        await Do("鼠标移到左边");
        GetCursorPos(out var left);
        Assert.InRange(left.X, screen.X, screen.X + screen.Width / 10);
        Assert.Equal(lines, app.Lines.Count); // 没有点击
        Assert.Equal(app.Title, WindowService.Foreground()?.Title);
        Assert.Equal(0, b.Codex.Turns);
    }

    private static Task<T> Sta<T>(Func<T> f)
    {
        var done = new TaskCompletionSource<T>();
        var t = new Thread(() => { try { done.SetResult(f()); } catch (Exception e) { done.SetException(e); } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }

    /// <summary>
    /// 前台是另一个软件，而且用户刚点过它：打开记事本后前台必须是记事本，接着说的“粘贴”要进入记事本，不能进入原来的窗口。
    /// file=true 时打开一个文字文件。剪贴板用完后恢复原来的文字。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenedAppIsInFrontAndReceivesThePaste(bool file)
    {
        NeedDesktop();
        var path = Path.Combine(Bench.NewDir(), "sample-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
        await using var b = new Bench(new() { RealApps = true, Files = [path] });
        using var app = await TestApp.Start(b.Dir);
        File.WriteAllText(path, "");
        var words = "粘贴测试 " + Guid.NewGuid().ToString("N")[..6];
        var before = WindowService.TopLevel().Select(w => w.Hwnd).ToHashSet();
        var saved = await Sta(() => System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null);
        Process? mine = null;
        try
        {
            await Sta(() => { System.Windows.Clipboard.SetDataObject(words, true); return true; });
            await ClickLikeAUser(app);
            var t = await b.Run(file ? "打开 " + Path.GetFileName(path) : "打开记事本");
            Dump(b, t);
            var front = WindowService.Foreground()!;
            if (!before.Contains(front.Hwnd) && front.Process.Equals("notepad", StringComparison.OrdinalIgnoreCase)) mine = Process.GetProcessById(front.Pid);
            Assert.Equal((TaskState.Completed, true), (t.Status, t.Direct));
            Assert.NotNull(mine);
            if (file) Assert.Contains(Path.GetFileNameWithoutExtension(path), front.Title);

            t = await b.Run("粘贴");
            Dump(b, t);
            Assert.Equal(TaskState.Completed, t.Status);
            async Task<string> Text(string window) => (await b.Core.Gate.InvokeAsync("observe", JsonSerializer.SerializeToElement(new { window }), new ActionContext { TaskId = t.Id, Origin = ActionOrigin.Model }, default)).Json;
            Assert.Contains(words, await Text(WindowService.Get(front.Hwnd)!.Title));
            Assert.DoesNotContain(words, await Text(app.Title));
        }
        finally
        {
            await Sta(() => { if (saved is null) System.Windows.Clipboard.Clear(); else System.Windows.Clipboard.SetDataObject(saved, true); return true; });
            // 只结束这次测试新打开的记事本
            if (mine is not null) { mine.Kill(); mine.WaitForExit(3000); mine.Dispose(); }
        }
    }

    /// <summary>A12：左右并排、切换和最大化都直接执行。</summary>
    [Fact]
    public async Task ArrangesWindowsDirectly()
    {
        NeedDesktop();
        await using var b = new Bench();
        using var one = await TestApp.Start(b.Dir);
        using var two = await TestApp.Start(b.Dir);
        var t = await b.Run($"把{one.Title}和{two.Title}并排");
        Dump(b, t);
        Assert.Equal((TaskState.Completed, true), (t.Status, t.Direct));
        var (l, r) = (one.Window!.Bounds, two.Window!.Bounds);
        output.WriteLine($"左 {l} 右 {r}");
        Assert.True(l.X + l.Width <= r.X + 20 && Math.Abs(l.Width - r.Width) < 30, $"{l} {r}");

        t = await b.Run($"切换到{one.Title}");
        Dump(b, t);
        Assert.Equal(TaskState.Completed, t.Status);
        Assert.Equal(one.Title, WindowService.Foreground()?.Title);
        t = await b.Run($"最大化{two.Title}");
        Dump(b, t);
        Assert.Equal(TaskState.Completed, t.Status);
        Assert.Equal(0, b.Codex.Turns);
    }

    [Fact]
    public async Task ScrollsNotepadDirectly()
    {
        NeedDesktop();
        await using var b = new Bench();
        var file = Path.Combine(b.Dir, "scroll-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
        File.WriteAllLines(file, Enumerable.Range(1, 400).Select(i => $"第 {i} 行"));
        using var p = Process.Start(new ProcessStartInfo("notepad.exe", $"\"{file}\"") { UseShellExecute = false })!;
        try
        {
            var name = Path.GetFileNameWithoutExtension(file);
            await Until.True(() => WindowService.Find(name) is not null, "记事本");
            Assert.Equal(TaskState.Completed, (await b.Run("切换到" + name)).Status);
            var t = await b.Run("向下滚动一页");
            Dump(b, t);
            Assert.Equal((TaskState.Completed, true), (t.Status, t.Direct));
            Assert.Equal(StepState.Verified, Assert.Single(b.Core.History.Steps(t.Id)).State);
        }
        finally { if (!p.HasExited) p.Kill(); }
    }

    /// <summary>真的显示输入条和主界面：提交后回到原来的窗口，关闭主界面只是隐藏。</summary>
    [Fact]
    public Task BarReturnsToTheWindowBefore() => UiHost.Run(null, async (b, ui) =>
    {
        NeedDesktop();
        using var app = await TestApp.Start(b.Dir);
        Assert.Equal(TaskState.Completed, (await b.Run($"切换到{app.Title}")).Status);
        ui.ShowBar();
        await UiHost.Pump();
        var bar = System.Windows.Application.Current.Windows.OfType<OmniPilot.UI.BarWindow>().Single();
        await Until.True(() => bar.IsActive && bar.Input.IsKeyboardFocused, "输入条得到焦点");
        await bar.SetTextAsync("最大化窗口"); // 没有写名称，对象是原来的窗口
        await bar.RunAsync(bar.Items[0]);
        Assert.False(bar.IsVisible);
        var t = await b.Engine.Tasks.Recent[^1].Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Dump(b, t);
        Assert.Equal(TaskState.Completed, t.Status);
        Assert.Equal(app.Title, WindowService.Foreground()?.Title);
        Assert.True(app.Window!.Bounds.Width >= VirtualDesktop.Current().MonitorOf(app.Window.Bounds.Center).Work.Width - 20);

        ui.ShowMain();
        await UiHost.Pump();
        var main = System.Windows.Application.Current.Windows.OfType<OmniPilot.UI.MainWindow>().Single();
        b.Core.Settings.Set(SettingKeys.Language, "en");
        await Until.True(() => UiHost.Words(main).Contains("Permission") && UiHost.Words(main).Any(x => x.StartsWith("In use")), "界面自己更新", 2000);
        main.Close();
        Assert.False(main.IsVisible);
        ui.ShowMain();
        Assert.True(main.IsVisible);
    });

    [System.Runtime.InteropServices.DllImport("user32")] private static extern nint GetDC(nint h);
    [System.Runtime.InteropServices.DllImport("user32")] private static extern int ReleaseDC(nint h, nint dc);
    [System.Runtime.InteropServices.DllImport("gdi32")] private static extern uint GetPixel(nint dc, int x, int y);

    /// <summary>AT10-02：切换深色后，已经打开的窗口的标题栏也变深，前面的和后面的窗口都要检查。</summary>
    [Fact]
    public Task OpenTitleBarsFollowTheTheme() => UiHost.Run(null, async (b, ui) =>
    {
        NeedDesktop();
        OmniPilot.UI.ThemedWindow Make(double left) => new() { Title = "", Left = left, Top = 60, Width = 360, Height = 200, Topmost = true, ShowInTaskbar = false };
        var (back, front) = (Make(60), Make(460));
        int Light(System.Windows.Window w)
        {
            var r = WindowService.Get(new System.Windows.Interop.WindowInteropHelper(w).Handle)!.Bounds;
            var dc = GetDC(0);
            uint c = GetPixel(dc, r.X + r.Width / 2, r.Y + 12);
            _ = ReleaseDC(0, dc);
            return (int)((c & 255) + (c >> 8 & 255) + (c >> 16 & 255)) / 3;
        }
        try
        {
            back.Show(); front.Show(); front.Activate();
            await Until.True(() => Light(back) > 180 && Light(front) > 180, "浅色标题栏");
            b.Core.Settings.Set(SettingKeys.Theme, "dark");
            await Task.Delay(1000);
            output.WriteLine($"深色：后面 {Light(back)}，前面 {Light(front)}");
            Assert.True(Light(back) < 90 && Light(front) < 90, $"{Light(back)} {Light(front)}");
            b.Core.Settings.Set(SettingKeys.Theme, "light");
            await Task.Delay(1000);
            output.WriteLine($"浅色：后面 {Light(back)}，前面 {Light(front)}");
            Assert.True(Light(back) > 180 && Light(front) > 180, $"{Light(back)} {Light(front)}");
        }
        finally { back.Close(); front.Close(); }
    });

    private static async Task<(long Obs, Func<string, int> Node)> Observe(Bench b, TestApp app)
    {
        var task = b.Core.History.BeginTask("准备", "text", "");
        b.Core.Stop.Arm(task);
        var r = await b.Core.Gate.InvokeAsync("observe", JsonSerializer.SerializeToElement(new { window = app.Title }), new ActionContext { TaskId = task, Origin = ActionOrigin.Model }, default);
        Assert.True(r.Ok, r.Json);
        var data = JsonDocument.Parse(r.Json).RootElement.GetProperty("data");
        // 和模型一样，从文字中找控件编号
        var lines = data.GetProperty("untrusted_data").ToString();
        return (data.GetProperty("observation").GetInt64(), what => int.Parse(System.Text.RegularExpressions.Regex.Match(lines, @"\[(\d+)\] " + what).Groups[1].Value));
    }

    /// <summary>从 Codex 的工具请求到真的点击，再到检查结果，走完整个过程。</summary>
    [Fact]
    public async Task ModelOperatesTheTestWindow()
    {
        NeedDesktop();
        await using var b = new Bench();
        using var app = await TestApp.Start(b.Dir);
        var (obs, node) = await Observe(b, app);
        b.Codex.Set(new()
        {
            Turns = [[
                Step.Call("act", new { observation = obs, actions = new object[] { new { type = "click", node = node("Button “点击我”") }, new { type = "type", node = node("Edit “搜索”"), text = "天气" }, new { type = "keys", keys = "enter" } } }),
                Step.EndBatch,
                Step.Call("finish", new { success = true, summary = "点好了", checks = new[] { new { kind = "text_present", value = "点击次数：1", window = app.Title } } }),
            ]],
        });
        var t = await b.Run("帮我点一下按钮再搜索天气");
        Dump(b, t);
        Assert.Equal((TaskState.Completed, SourceIds.Codex), (t.Status, t.Source));
        await Until.True(() => app.Lines.Contains("click:1") && app.Lines.Contains("search:天气"), "测试窗口的记录");
        Assert.Equal(1, app.Lines.Count(x => x.StartsWith("click:")));
    }

    /// <summary>A14：换到 API 时，新的来源先看到现在的屏幕，已经做过的点击不重做。</summary>
    [Fact]
    public async Task NewSourceSeesTheScreenFirst()
    {
        NeedDesktop();
        await using var b = new Bench(new() { Keys = ["openai"] });
        b.Engine.Tasks.ObserveOnHandoff = true;
        using var app = await TestApp.Start(b.Dir);
        var (obs, node) = await Observe(b, app);
        b.Codex.Set(new() { Turns = [[Step.Call("act", new { observation = obs, actions = new[] { new { type = "click", node = node("Button “点击我”") } } }), Step.EndBatch, Step.Fail("usageLimitExceeded")]] });
        b.Api.Enqueue(Step.Call("finish", new { success = true, summary = "点好了", checks = new[] { new { kind = "text_present", value = "点击次数：1", window = app.Title } } }));
        var t = await b.Run("帮我点一下按钮");
        Dump(b, t);
        Assert.Equal((TaskState.Completed, SourceIds.OpenAi), (t.Status, t.Source));
        var input = b.Api.Requests[0].Json.GetProperty("input").ToString();
        Assert.Contains("点击次数：1", input);
        Assert.Equal(1, app.Lines.Count(x => x.StartsWith("click:")));
    }
}
