using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Interop;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;

// 操作真实桌面的测试不能同时运行
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace OmniPilot.Core.Tests;

internal static class Startup
{
    [ModuleInitializer]
    internal static void Init() => Dpi.EnsureProcess();
}

internal static class TempData
{
    /// <summary>测试数据只写在测试输出文件夹中。</summary>
    public static string New()
    {
        var d = Path.Combine(AppContext.BaseDirectory, "testdata", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(d);
        return d;
    }

    public static void Delete(string dir)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>代替真实鼠标键盘，记录收到的输入。</summary>
internal sealed class FakeDevice : IInputDevice
{
    public readonly List<Native.INPUT[]> Batches = [];
    public PixelPoint Position;
    public VirtualDesktop Desktop = Screens.One;
    public bool Refuse;
    public PixelPoint Cursor => Position;

    public void Send(Native.INPUT[] batch)
    {
        if (Refuse) throw new InvalidOperationException("锁屏");
        lock (Batches) Batches.Add(batch);
        foreach (var i in batch)
            if (i.type == Native.INPUT_MOUSE && (i.u.mi.dwFlags & Native.MOUSEEVENTF_ABSOLUTE) != 0) Position = Desktop.FromAbsolute(i.u.mi.dx, i.u.mi.dy);
    }

    public IEnumerable<Native.INPUT> All { get { lock (Batches) return Batches.SelectMany(b => b).ToList(); } }
}

internal static class Screens
{
    public static MonitorArea Area(int x, int y, int w, int h, double scale, bool primary = false) =>
        new(new(x, y, w, h), new(x, y, w, h - (int)(48 * scale)), scale, primary);

    public static readonly VirtualDesktop One = new([Area(0, 0, 1920, 1080, 1, true)]);
    /// <summary>左、中、右三块屏幕，高低不齐，缩放 100%、125%（主屏）和 200%。</summary>
    public static readonly VirtualDesktop Three = new([Area(0, 0, 2560, 1440, 1.25, true), Area(-1920, 200, 1920, 1080, 1), Area(2560, -300, 3840, 2160, 2)]);
}

/// <summary>代替用户回答确认，并记录问过什么。</summary>
internal sealed class FakePrompt : IConfirmPrompt
{
    public readonly ConcurrentQueue<ConfirmRequest> Asked = new();
    public Func<ConfirmRequest, ConfirmAnswer> Answer = _ => ConfirmAnswer.Denied;
    /// <summary>设置后由它回答，例如真正的确认中心。</summary>
    public Func<ConfirmRequest, CancellationToken, Task<ConfirmResult>>? Reply;
    public async Task<ConfirmResult> AskAsync(ConfirmRequest r, CancellationToken ct)
    {
        Asked.Enqueue(r);
        if (Reply is { } reply) return await reply(r, ct);
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        return new(Answer(r), ConfirmBy.Mouse);
    }
}

internal sealed class FakeNotifier : INotifier
{
    public readonly ConcurrentQueue<Notice> Shown = new();
    public void Show(Notice n) => Shown.Enqueue(n);
}

/// <summary>一套完整的 Core，用替身回答确认。</summary>
internal sealed class Bench : IDisposable
{
    public readonly string Dir = TempData.New();
    public readonly FakePrompt Prompt = new();
    public readonly FakeNotifier Notices = new();
    public readonly CoreServices Core;
    public long Task { get; private set; }

    /// <param name="screen">预先允许使用屏幕；测试第一次询问时填 false。</param>
    /// <param name="device">代替真实的鼠标键盘。</param>
    public Bench(bool desktop = false, bool overlay = false, bool realPrompt = false, bool screen = true, FakeDevice? device = null)
    {
        Core = new(new CoreOptions
        {
            DataDir = Dir, ShowOverlay = overlay, InstallHooks = desktop, ConfirmPrompt = realPrompt ? null : Prompt,
            Input = device is null ? null : new InputSender(device, () => device.Desktop),
        });
        if (screen) Core.Settings.Set(SettingKeys.Screen, "allow"); // 只设这一项，不改变“每步确认”
        Core.Notifier.Target = Notices;
        NewTask();
    }

    public long NewTask(string origin = "text")
    {
        Task = Core.History.BeginTask("测试任务", origin, "");
        Core.Stop.Arm(Task);
        return Task;
    }

    public ActionContext Ctx(ActionOrigin origin = ActionOrigin.Model, long observation = 0) => new() { TaskId = Task, Origin = origin, ObservationId = observation };

    public Task<ToolResult> Call(string tool, object args, ActionContext? c = null) =>
        Core.Gate.InvokeAsync(tool, JsonSerializer.SerializeToElement(args), c ?? Ctx(), CancellationToken.None);

    public void Dispose()
    {
        Core.Dispose();
        TempData.Delete(Dir);
    }
}

/// <summary>没有本软件标记的输入，等同于用户自己动鼠标或按键。</summary>
internal static unsafe class RealHand
{
    public static void MoveBy(int dx, int dy)
    {
        var i = new Native.INPUT { type = Native.INPUT_MOUSE, u = { mi = new() { dx = dx, dy = dy, dwFlags = Native.MOUSEEVENTF_MOVE } } };
        Native.SendInput(1, &i, sizeof(Native.INPUT));
    }

    [System.Runtime.InteropServices.DllImport("user32")] private static extern int SetCursorPos(int x, int y);
    /// <summary>由程序直接改变光标位置，不产生普通的鼠标移动事件。</summary>
    public static void Jump(int dx) { Native.GetCursorPos(out var p); Assert.NotEqual(0, SetCursorPos(p.X + dx, p.Y)); }

    public static void Press(ushort vk, params ushort[] mods)
    {
        void Key(ushort k, bool up)
        {
            var i = new Native.INPUT { type = Native.INPUT_KEYBOARD, u = { ki = new() { wVk = k, dwFlags = up ? Native.KEYEVENTF_KEYUP : 0 } } };
            Native.SendInput(1, &i, sizeof(Native.INPUT));
        }
        foreach (var m in mods) Key(m, false);
        Key(vk, false);
        Key(vk, true);
        foreach (var m in mods) Key(m, true);
    }

    public static bool AnyKeyHeld() => new[] { 0x01, 0x02, 0x10, 0x11, 0x12, 0x5B, 0x0D }.Any(vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0);
}

/// <summary>启动自制测试窗口，用记录文件核对真正发生了什么。只结束自己启动的进程。</summary>
internal sealed class TestApp : IDisposable
{
    private readonly Process _p;
    private readonly string _log;
    public readonly string Title;
    public WindowRef Window { get; private set; }

    public int Pid => _p.Id;

    public TestApp(string? title = null, string? inject = null, int x = 80, int y = 40, int w = 960, int h = 700, params string[] more)
    {
        Title = title ?? "测试窗口 " + Guid.NewGuid().ToString("N")[..6];
        _log = Path.Combine(AppContext.BaseDirectory, "testdata", Guid.NewGuid().ToString("N")[..12] + ".log");
        Directory.CreateDirectory(Path.GetDirectoryName(_log)!);
        var si = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "OmniPilot.TestWindow.exe")) { UseShellExecute = false };
        foreach (var a in new[] { "--title", Title, "--log", _log, "--x", x.ToString(), "--y", y.ToString(), "--w", w.ToString(), "--h", h.ToString() }) si.ArgumentList.Add(a);
        if (inject is not null) { si.ArgumentList.Add("--inject"); si.ArgumentList.Add(inject); }
        foreach (var a in more) si.ArgumentList.Add(a);
        _p = Process.Start(si)!;
        Wait.Until(() => Lines.Contains("ready"), "测试窗口没有启动");
        Wait.Until(() => WindowService.TopLevel().Any(t => t.Pid == _p.Id && t.Title == Title), "找不到测试窗口");
        Window = WindowService.TopLevel().First(t => t.Pid == _p.Id && t.Title == Title);
        Thread.Sleep(150);
    }

    public IReadOnlyList<string> Lines
    {
        get
        {
            if (!File.Exists(_log)) return [];
            using var f = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return new StreamReader(f).ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        }
    }

    public void Expect(string line) => Wait.Until(() => Lines.Contains(line), $"没有记录“{line}”，实际：{string.Join(" / ", Lines)}");
    public bool Has(string prefix) => Lines.Any(l => l.StartsWith(prefix, StringComparison.Ordinal));

    public void Close() { if (!_p.HasExited) { _p.Kill(); _p.WaitForExit(3000); } }

    public void Dispose()
    {
        Close();
        _p.Dispose();
        File.Delete(_log);
    }
}

internal static class Wait
{
    public static void Until(Func<bool> f, string message, int ms = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!f())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(message);
            Thread.Sleep(30);
        }
    }
}
