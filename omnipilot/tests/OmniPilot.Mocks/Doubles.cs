using System.Collections.Concurrent;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Engine.Direct;
using OmniPilot.Engine.Secrets;

namespace OmniPilot.Mocks;

/// <summary>由测试推动的时间，计时器在 Advance 中触发。时区固定为 UTC。</summary>
public sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private sealed class Timer(ManualTime owner, TimerCallback run, object? state) : ITimer
    {
        public DateTimeOffset? Due;
        public TimeSpan Period;
        public void Run() => run(state);
        public bool Change(TimeSpan due, TimeSpan period)
        {
            lock (owner._timers)
            {
                (Due, Period) = (due == Timeout.InfiniteTimeSpan ? null : owner._now + due, period);
                if (!owner._timers.Contains(this)) owner._timers.Add(this);
            }
            return true;
        }
        public void Dispose() { lock (owner._timers) owner._timers.Remove(this); }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    private readonly List<Timer> _timers = [];
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() { lock (_timers) return _now; }
    /// <summary>软件读取时区时调用，测试用它查看软件做到一半时的情况。</summary>
    public Action? ZoneRead;
    public override TimeZoneInfo LocalTimeZone { get { ZoneRead?.Invoke(); return TimeZoneInfo.Utc; } }
    public override long GetTimestamp() => GetUtcNow().UtcTicks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var t = new Timer(this, callback, state);
        t.Change(dueTime, period);
        return t;
    }

    public void Advance(TimeSpan by)
    {
        var end = GetUtcNow() + by;
        while (true)
        {
            Timer? next;
            lock (_timers)
            {
                next = _timers.Where(t => t.Due <= end).MinBy(t => t.Due);
                if (next is null) { _now = end; return; }
                if (next.Due > _now) _now = next.Due.Value;
                next.Due = next.Period > TimeSpan.Zero ? _now + next.Period : null;
            }
            next.Run();
        }
    }
}

/// <summary>只在内存中的密钥，不写入 Windows 凭据管理器。</summary>
public sealed class MemoryVault : IKeyVault
{
    /// <summary>假密钥，格式和真的一样。分开写，公开源代码的密钥扫描就不会误报；测试中的其他假密钥和假路径也这样写。</summary>
    public const string Sample = "sk" + "-test-0000000000000000";
    private readonly ConcurrentDictionary<string, string> _keys = new();
    public MemoryVault(params string[] providers) { foreach (var p in providers) _keys[p] = Sample; }
    public event Action? Changed;
    public bool Has(string provider) => _keys.ContainsKey(provider);
    public string? Read(string provider) => _keys.GetValueOrDefault(provider);
    public void Save(string provider, string key) { _keys[provider] = key; Changed?.Invoke(); }
    public void Delete(string provider) { _keys.TryRemove(provider, out _); Changed?.Invoke(); }
}

/// <summary>代替浮标：记录软件要它显示什么；Send 代替用户点它。</summary>
public sealed class FakeFloater : IFloater
{
    public readonly ConcurrentQueue<(string Title, string Text, long Task)> Results = new();
    public readonly ConcurrentQueue<string?> Works = new();
    public string? Work { get; private set; }
    public bool Speaking { get; private set; }
    public bool NoMicrophone { get; private set; }
    public void SetWork(string? text) { if (Work == text) return; Works.Enqueue(Work = text); }
    public void SetSpeaking(bool on) => Speaking = on;
    public void SetMicrophone(bool missing) => NoMicrophone = missing;
    public void ShowResult(string title, string text, long taskId) => Results.Enqueue((title, text, taskId));
    /// <summary>“没有完成”等几秒后消失的小提示。</summary>
    public readonly ConcurrentQueue<(string Title, string Text, long Task)> Problems = new();
    public void ShowProblem(string title, string text, long taskId) => Problems.Enqueue((title, text, taskId));
    /// <summary>忙的时候也要显示的提示，例如改用了 API。</summary>
    public readonly ConcurrentQueue<(string Title, string Text)> Hints = new();
    public void ShowHint(string title, string text) => Hints.Enqueue((title, text));
    public OmniPilot.Core.Screen.PixelRect Bounds { get; set; }
    public event Action? Moved;
    public event Action<FloaterCommand, long>? Command;
    public void Move(OmniPilot.Core.Screen.PixelRect to) { Bounds = to; Moved?.Invoke(); }
    public void Send(FloaterCommand c, long task = 0) => Command?.Invoke(c, task);
}

public sealed class FakePower : IPowerControl
{
    public readonly ConcurrentQueue<string> Calls = new();
    public void ShutDown() => Calls.Enqueue("shutdown");
    public void Restart() => Calls.Enqueue("restart");
}

public sealed class FakeVolume : IVolume
{
    public int Level { get; set; } = 40;
    public bool Muted { get; set; }
}

/// <summary>只记录要打开什么；需要真的打开时设置 Run。</summary>
public sealed class FakeLauncher : ILauncher
{
    public readonly ConcurrentQueue<string> Opened = new();
    public Action<string>? Run { get; set; }
    /// <summary>启动的进程编号。</summary>
    public int Pid;
    private int Note(string s) { Opened.Enqueue(s); Run?.Invoke(s); return Pid; }
    public int App(AppEntry app) => Note(app.Target);
    public int File(string path) => Note(path);
    public int Url(string url) => Note(url);
}

/// <summary>假的窗口列表，第一个在最上层。不读取也不切换这台电脑上真实的窗口。</summary>
public sealed class FakeDesk : IWindowDesk
{
    private readonly List<WindowRef> _all = [];
    public readonly ConcurrentQueue<string> Activated = new();
    public readonly ConcurrentDictionary<nint, string> Urls = new();
    public readonly ConcurrentDictionary<int, int> Parents = new();
    public readonly ConcurrentDictionary<int, string> AppIds = new();
    public readonly ConcurrentDictionary<int, bool> Alive = new();
    /// <summary>系统不让切换。</summary>
    public bool Stubborn;
    public string Forbidden = "";
    public nint Top;
    private int _next = 100;

    public WindowRef Add(string process, string title, bool front = false, int pid = 0, string cls = "", bool minimized = false)
    {
        lock (_all)
        {
            int id = ++_next;
            var w = new WindowRef(id, pid > 0 ? pid : id * 10, 1, process, title, cls, new(0, 0, 100, 100), minimized);
            if (front) { _all.Insert(0, w); Top = w.Hwnd; } else _all.Add(w);
            return w;
        }
    }
    public void Rename(WindowRef w, string title) { lock (_all) _all[_all.FindIndex(x => x.Hwnd == w.Hwnd)] = w with { Title = title }; }
    public void Remove(WindowRef w) { lock (_all) _all.RemoveAll(x => x.Hwnd == w.Hwnd); if (Top == w.Hwnd) Top = 0; }

    public bool Available => true;
    public IReadOnlyList<WindowRef> All() { lock (_all) return [.. _all]; }
    public WindowRef? Foreground() => All().FirstOrDefault(w => w.Hwnd == Top);
    public bool Activate(WindowRef w, CancellationToken ct) { Activated.Enqueue(w.Title); if (!Stubborn && All().Any(x => x.Hwnd == w.Hwnd)) Top = w.Hwnd; return Top == w.Hwnd; }
    public bool InFront(WindowRef w) => Top == w.Hwnd;
    public Task<string?> UrlAsync(WindowRef w, CancellationToken ct) => Task.FromResult(Urls.GetValueOrDefault(w.Hwnd));
    public bool IsForbidden(WindowRef w, string? url) => Forbidden.Length > 0 && w.Title.Contains(Forbidden);
    public bool StartedBy(int pid, int root) => pid == root || Parents.TryGetValue(pid, out var up) && StartedBy(up, root);
    public bool Running(int pid) => Alive.GetValueOrDefault(pid);
    public string? AppId(int pid) => AppIds.GetValueOrDefault(pid);

    /// <summary>刚才打开或操作的窗口；关闭以后，用前台的窗口。</summary>
    public WindowRef? Last;
    public readonly ConcurrentDictionary<nint, string[]> Paths = new();
    /// <summary>窗口里没有显示出来的标签页。</summary>
    public readonly ConcurrentDictionary<nint, string[]> Tabs = new();
    public WindowRef? Current() => All().FirstOrDefault(w => w.SameWindow(Last)) ?? Foreground();
    /// <summary>刚才用过、现在不在前面的记事本。</summary>
    public WindowRef? Pad;
    public WindowRef? Notes() => new[] { Pad, Current(), All().FirstOrDefault(w => w.SameWindow(Last)) }.FirstOrDefault(w => w is { Process: var p } && p.Equals("notepad", StringComparison.OrdinalIgnoreCase));
    public void Note(WindowRef w) { Last = w; if (w.Process.Equals("notepad", StringComparison.OrdinalIgnoreCase)) Pad = w; }
    public IReadOnlyList<string> Folders(WindowRef w) => Paths.GetValueOrDefault(w.Hwnd) ?? [];
    public Task<bool> SelectTabAsync(WindowRef w, IReadOnlyList<string> names, CancellationToken ct)
    {
        if (Tabs.GetValueOrDefault(w.Hwnd)?.FirstOrDefault(t => names.Contains(t, StringComparer.OrdinalIgnoreCase)) is not { } tab) return Task.FromResult(false);
        Rename(w, tab);
        return Task.FromResult(true);
    }
}

public sealed class FakeApps(params string[] names) : IAppIndex
{
    public IReadOnlyList<AppEntry> Find(string name, out bool exact)
    {
        var same = names.Where(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        exact = same.Count > 0;
        return [.. (exact ? same : names.Where(n => n.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList()).Select(n => new AppEntry(n, Targets.GetValueOrDefault(n) ?? "app:" + n))];
    }
    /// <summary>名称对应的真实入口，例如“我的电脑”是 shell:MyComputerFolder。</summary>
    public Dictionary<string, string> Targets { get; init; } = [];
    public IReadOnlyList<AppEntry> StartingWith(string text, int max) => [.. names.Where(n => n.StartsWith(text, StringComparison.OrdinalIgnoreCase)).Take(max).Select(n => new AppEntry(n, "app:" + n))];
    public IReadOnlyList<string> Names(string name) => [name];
    public IReadOnlyList<string> All => names;
}

public sealed class FakeFiles(params string[] paths) : IFileIndex
{
    public IReadOnlyList<string> Find(string name, out bool exact)
    {
        var same = paths.Where(p => Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(p).Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        exact = same.Count > 0;
        return exact ? same : [.. paths.Where(p => Path.GetFileName(p).Contains(name, StringComparison.OrdinalIgnoreCase))];
    }
    public string? Folder(string name) => null;
    /// <summary>不用这台电脑真实的盘符，除非设为 null。</summary>
    public IReadOnlyList<char> Drives { get; init; } = [.. DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0]))];
}
