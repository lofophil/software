using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using OmniPilot.Assist.Guide;
using OmniPilot.Assist.Screen;
using OmniPilot.Assist.Translate;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Mocks;
using Xunit.Abstractions;

namespace OmniPilot.Assist.Tests;

/// <summary>代替用户的鼠标和键盘。只用在自制测试窗口、记事本和本软件的窗口上。</summary>
internal static class Hand
{
    [DllImport("user32")] private static extern int SetCursorPos(int x, int y);
    [DllImport("user32")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, nuint extra);
    [DllImport("user32")] private static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);
    [DllImport("user32")] public static extern int SetWindowPos(nint h, nint after, int x, int y, int w, int height, uint flags);

    public static void Move(PixelPoint p) => _ = SetCursorPos(p.X, p.Y);
    public static void Down() => mouse_event(2, 0, 0, 0, 0);
    public static void Up() => mouse_event(4, 0, 0, 0, 0);
    public static async Task Click(PixelPoint p) { Move(p); await Task.Delay(60); Down(); await Task.Delay(60); Up(); }
    /// <summary>End、Home 和方向键要带扩展键标志，否则会当成小键盘的键，Shift 不起作用。</summary>
    public static void Key(byte vk, bool down) => keybd_event(vk, 0, (down ? 0u : 2u) | (vk is >= 0x21 and <= 0x28 ? 1u : 0u), 0);
    public static async Task Chord(params byte[] keys)
    {
        foreach (var k in keys) Key(k, true);
        await Task.Delay(40);
        foreach (var k in keys.Reverse()) Key(k, false);
    }
}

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

    public static async Task<TestApp> Start(Bench b)
    {
        var a = new TestApp(b.Dir);
        await Until.True(() => a.Lines.Contains("ready") && a.Window is not null, "测试窗口");
        await Desk.Activate(b, a.Title);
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

    public System.Windows.Rect Control(string id) => AutomationElement.FromHandle(Window!.Hwnd).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id)).Current.BoundingRectangle;

    public void Dispose()
    {
        if (!_p.HasExited) { _p.Kill(); _p.WaitForExit(3000); }
        _p.Dispose();
    }
}

internal static class Desk
{
    private static JsonElement Json(object o) => JsonSerializer.SerializeToElement(o);

    public static async Task Activate(Bench b, string title)
    {
        var r = await b.Core.Gate.InvokeAsync("window", Json(new { action = "activate", window = title }), new ActionContext { TaskId = b.Core.History.BeginTask("准备", "direct", ""), Origin = ActionOrigin.Direct }, default);
        Assert.True(r.Ok, r.Json);
        await Task.Delay(150);
    }

    /// <summary>和模型一样看一次窗口，从返回的文字中找控件编号。</summary>
    public static async Task<(long Id, Func<string, int> Node)> Observe(Bench b, string title)
    {
        var task = b.Core.History.BeginTask("准备", "text", "");
        b.Core.Stop.Arm(task);
        var r = await b.Core.Gate.InvokeAsync("observe", Json(new { window = title }), new ActionContext { TaskId = task, Origin = ActionOrigin.Model }, default);
        Assert.True(r.Ok, r.Json);
        var data = JsonDocument.Parse(r.Json).RootElement.GetProperty("data");
        var lines = data.GetProperty("untrusted_data").ToString();
        return (data.GetProperty("observation").GetInt64(), what => int.Parse(Regex.Match(lines, @"\[(\d+)\] " + what).Groups[1].Value));
    }
}

/// <summary>需要已解锁的桌面，不能和其他桌面测试同时运行。</summary>
[Trait("Kind", "Desktop")]
public class DesktopTests(ITestOutputHelper output)
{
    private const byte Ctrl = 0x11, Shift = 0x10, Alt = 0x12, Home = 0x24, End = 0x23, DownKey = 0x28, F9 = 0x78;

    private static void NeedDesktop() => Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");

    private static TextPattern Notepad(Process p)
    {
        var root = AutomationElement.FromHandle(WindowService.TopLevel().First(w => w.Pid == p.Id).Hwnd);
        var edit = root.FindFirst(TreeScope.Descendants, new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)));
        return (TextPattern)edit.GetCurrentPattern(TextPattern.Pattern);
    }

    private static string NotepadText(Process p) => Notepad(p).DocumentRange.GetText(-1).ReplaceLineEndings("\n").TrimEnd('\n');
    private static string NotepadSelected(Process p) => string.Concat(Notepad(p).GetSelection().Select(r => r.GetText(-1)));

    /// <summary>AT9-03：在记事本中用真实的快捷键翻译选中的一行，剪贴板不变，确认后只替换这一行。</summary>
    [Fact]
    public Task TranslatesTheSelectionInNotepad() => UiHost.Run(new()
    {
        Permission = PermissionMode.AskEach, Codex = new() { Turns = [[Step.Say("The meeting is on Friday.")], [Step.Say("会议在周五。")]] },
    }, async (b, a) =>
    {
        NeedDesktop();
        Assert.Empty(b.Notices.Shown.Select(n => n.Text)); // 快捷键登记成功
        var restore = ClipText.Keep();
        var file = Path.Combine(b.Dir, "t-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
        File.WriteAllText(file, "第一行保持不变\r\n会议在星期五。\r\n第三行也不变", new System.Text.UTF8Encoding(true));
        using var p = Process.Start(new ProcessStartInfo("notepad.exe", $"\"{file}\"") { UseShellExecute = false })!;
        try
        {
            var title = Path.GetFileNameWithoutExtension(file);
            await Until.True(() => WindowService.Find(title) is not null, "记事本");
            async Task SelectLine2(string line)
            {
                await Desk.Activate(b, title);
                await Hand.Chord(Ctrl, Home); await Hand.Chord(DownKey); await Hand.Chord(Shift, End);
                await Task.Delay(150);
                Assert.Equal(line, NotepadSelected(p)); // 先确认测试自己选对了
            }
            var w = a.Window<TranslateWindow>();
            b.Prompt.Answer = ConfirmAnswer.Approved;

            await SelectLine2("会议在星期五。");
            Assert.True(ClipText.SetText("原剪贴板内容"));
            await Hand.Chord(Ctrl, Alt, (byte)'T');
            await Until.True(() => w.Result.Text == "The meeting is on Friday." && w.CopyButton.IsEnabled, "译文");
            Assert.Equal(("会议在星期五。", "中文 → 英文"), (w.Original.Text, w.Direction.Content));
            Assert.True(w.IsVisible);
            Assert.Equal("原剪贴板内容", ClipText.GetText());
            UiHost.Click(w.CopyButton);
            Assert.Equal("The meeting is on Friday.", ClipText.GetText());

            Assert.Empty(b.Prompt.Asked);
            Assert.Equal("", await w.WriteBackAsync());
            Assert.Single(b.Prompt.Asked);
            await Until.True(() => NotepadText(p) == "第一行保持不变\nThe meeting is on Friday.\n第三行也不变", "写回，现在是：" + NotepadText(p));

            // 英译中，这次不同意写回
            await SelectLine2("The meeting is on Friday.");
            await Hand.Chord(Ctrl, Alt, (byte)'T');
            await Until.True(() => w.Result.Text == "会议在周五。" && w.BackButton.IsEnabled, "第二次译文");
            Assert.Equal("英文 → 中文", w.Direction.Content);
            b.Prompt.Answer = ConfirmAnswer.Denied;
            Assert.Contains("没有得到确认", await w.WriteBackAsync());
            Assert.Contains("The meeting is on Friday.", NotepadText(p));

            // 软件不支持控件接口时用复制，剪贴板仍然还原
            await SelectLine2("The meeting is on Friday.");
            Assert.True(ClipText.SetText("原剪贴板内容"));
            Assert.Equal("The meeting is on Friday.", await a.Screen.FromCopyAsync(default));
            Assert.Equal("原剪贴板内容", ClipText.GetText());

            // 没有选中文字
            await Hand.Chord(End);
            await Hand.Chord(Ctrl, Alt, (byte)'T');
            await Until.True(() => w.From.Text.StartsWith("没有选中文字"), "提示");
            Assert.Equal(2, b.Codex.Turns);
        }
        catch (TimeoutException) { var w = a.Window<TranslateWindow>(); output.WriteLine($"提示“{w.From.Text}” 原文“{w.Original.Text}” 译文“{w.Result.Text}” 前面的窗口“{WindowService.Foreground()?.Title}”"); throw; }
        finally { if (!p.HasExited) p.Kill(); restore(); }
    }, new() { Page = new FakePage(), Hotkeys = true });

    /// <summary>AT8-01：真的按住快捷键时才收声音，松开后停止。</summary>
    [Fact]
    public async Task HoldHotkeyRecordsOnlyWhileHeld()
    {
        NeedDesktop();
        var page = new FakePage();
        await UiHost.Run(new() { Realtime = true }, async (b, a) =>
        {
            Assert.Empty(b.Notices.Shown.Select(n => n.Text)); // 快捷键登记成功
            using var app = await TestApp.Start(b);
            File.AppendAllText(b.RtNotes, RealtimeProxy.Note("thread/realtime/sdp", new { threadId = "{thread}", sdp = "x" }) + "\n");
            foreach (var k in new[] { Ctrl, Alt, Shift, F9 }) Hand.Key(k, true);
            try
            {
                await Until.True(() => a.Voice.Holding && page.Sending, "按住时收声音");
                await Task.Delay(400);
                Assert.True(a.Voice.Holding);
            }
            finally { foreach (var k in new[] { F9, Shift, Alt, Ctrl }) Hand.Key(k, false); }
            await Until.True(() => !a.Voice.Holding && !page.Sending, "松开后停止", 1000);
        }, new() { Page = page, Hotkeys = true });
    }

    /// <summary>拖出一个区域，得到这个区域的截图。</summary>
    [Fact]
    public Task PicksAScreenArea() => UiHost.Run(null, async (b, a) =>
    {
        NeedDesktop();
        using var app = await TestApp.Start(b);
        var r = app.Window!.Bounds;
        var pick = a.Screen.PickRegionAsync(default);
        await Task.Delay(700);
        Hand.Move(new(r.X + 60, r.Y + 80));
        await Task.Delay(80);
        Hand.Down();
        for (int i = 1; i <= 6; i++) { Hand.Move(new(r.X + 60 + i * 50, r.Y + 80 + i * 30)); await Task.Delay(30); }
        Hand.Up();
        var got = await pick.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("", got.Error);
        var img = System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(got.Value!));
        output.WriteLine($"截图 {img.PixelWidth}×{img.PixelHeight}");
        Assert.InRange(img.PixelWidth, 296, 304);
        Assert.InRange(img.PixelHeight, 176, 184);
        var px = new int[img.PixelWidth * img.PixelHeight];
        new System.Windows.Media.Imaging.FormatConvertedBitmap(img, System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(px, img.PixelWidth * 4, 0);
        Assert.InRange(px.Distinct().Count(), 10, int.MaxValue); // 不是遮罩，也不是空白

        pick = a.Screen.PickRegionAsync(default);
        await Task.Delay(700);
        await Hand.Chord(0x1B); // Esc 取消
        got = await pick.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((null, ""), (got.Value, got.Error));
    });

    /// <summary>AT9-01：标出整个控件，跟着窗口重新标出，用户点过后自动到下一步；软件自己没有任何操作。</summary>
    [Fact]
    public async Task GuidesWithoutTouchingAnything()
    {
        NeedDesktop();
        await using var b = new Bench(new() { Overlay = true });
        using var app = await TestApp.Start(b);
        var (obs, node) = await Desk.Observe(b, app.Title);
        MockStep Point(string what, string text, int step) => Step.Call("point_at", new { observation = obs, node = node(what), text, step, total = 2 });
        MockStep[] first = [Step.Call("observe", new { window = app.Title }), Step.EndBatch, Point("Button “点击我”", "点这个按钮", 1), Step.EndBatch, Step.Call("act", new { observation = obs, actions = new[] { new { type = "click", node = node("Button “点击我”") } } }), Step.EndBatch, Step.Say("先点这里。")];
        b.Codex.Set(new() { Turns = [first] });
        using var g = new GuideController(b.Engine);
        await g.StartAsync("怎样完成这两步");
        Assert.Equal((GuideState.Waiting, "点这个按钮", 1, 2), (g.State, g.Text, g.Step, g.Total));

        void Covers(string id)
        {
            var r = app.Control(id);
            var m = Assert.Single(b.Core.Annotator!.Current).Rect;
            output.WriteLine($"{id}：控件 {r}，标注 {m}");
            Assert.True(m.X <= r.X + 1 && m.Y <= r.Y + 1 && m.X + m.Width >= r.Right - 1 && m.Y + m.Height >= r.Bottom - 1, "没有框住整个控件");
            Assert.True(r.Contains(m.Center.X, m.Center.Y));
            Assert.True(m.Width < r.Width + 40 && m.Height < r.Height + 40, "框得太大");
        }
        Covers("Click");
        var w = app.Window!;
        _ = Hand.SetWindowPos(w.Hwnd, 0, w.Bounds.X + 150, w.Bounds.Y + 60, 0, 0, 0x0001 | 0x0004 | 0x0010);
        await Task.Delay(300);
        await g.ReMarkAsync();
        Covers("Click");
        Assert.Equal(1, b.Codex.Turns); // 只是移动，不用再问模型

        // 第二步按移动以后的窗口标出
        (obs, node) = await Desk.Observe(b, app.Title);
        b.Codex.Set(new() { Turns = [first, [Point("Button “没有反应”", "再点这个", 2), Step.EndBatch, Step.Say("然后点这里。")]] });

        Assert.Empty(app.Lines.Where(l => l != "ready").ToList()); // 模型请求点击也没有执行
        await Hand.Click(b.Core.Annotator!.Current[0].Rect.Center); // 标注不挡住点击
        await Until.True(() => g is { State: GuideState.Waiting, Step: 2 }, "第二步");
        Assert.Equal(["ready", "click:1"], app.Lines);
        Covers("Dead");
        g.End();
        await Until.True(() => b.Core.Annotator.Current.Count == 0, "标注消失");
        Assert.Equal(GuideState.Idle, g.State);
        var used = b.Tasks.SelectMany(t => b.Core.History.Steps(t.Id)).Where(s => s.State == StepState.Verified).Select(s => s.Tool).Distinct();
        Assert.All(used, t => Assert.Contains(t, GuideController.Allowed));
    }

    /// <summary>AT4-04（D2=C）：确认卡出现后用语音确认；含糊的话、提前说的和软件自己说的都不算。</summary>
    [Fact]
    public async Task DangerousActionsCanBeConfirmedByVoice()
    {
        NeedDesktop();
        MockStep[] erase = [Step.Call("erase", new { }), Step.EndBatch, Step.Call("finish", new { success = true, summary = "清理好了", checks = new[] { new { kind = "file_exists", value = MockProgram.Exe } } })];
        await using var v = new VoiceBench(new() { Overlay = true, Codex = new() { Turns = [erase, erase, erase] } }, real: true);
        async Task<OmniPilot.Engine.Tasks.EngineTask> Ask()
        {
            var t = (await v.B.Engine.Tasks.SubmitAsync(new("帮我清理测试数据")))!;
            await Until.True(() => v.B.Core.VoiceConfirm!.Waiting, "确认卡");
            return t;
        }
        async Task Speak(string s) { await v.Hear(s); await v.Advance(1.3); }
        v.Voice.StartConversation();
        await v.Live();
        await Speak("确认"); // 提前说的
        var one = await Ask();
        await Speak("改成别的数据"); // 带新要求：不执行，确认卡还在
        Assert.True(v.B.Core.VoiceConfirm!.Waiting);
        Assert.Equal(0, v.B.Erased);
        await Speak("确认");
        await one.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, v.B.Erased);

        var two = await Ask();
        v.Link.Raise("reply_delta", "请说确认或者取消"); // 软件自己的声音又被听到
        v.Page.Raise(new("playing") { On = true });
        await v.Hear("确认");
        v.Page.Raise(new("playing") { On = false });
        await v.Advance(1.3);
        Assert.True(v.B.Core.VoiceConfirm.Waiting);
        await Speak("不要");
        await two.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, v.B.Erased);

        var three = await Ask();
        await Speak("先别确认"); // 1.1.1 第 7 条：先看否定，算取消
        await three.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, v.B.Erased);
    }
}
