using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Overlay;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using OmniPilot.Core.Tools;
using OmniPilot.Core.Verify;

namespace OmniPilot.Core;

public sealed record CoreOptions
{
    /// <summary>不填时按 DataLocation 决定（安装版或便携版）。</summary>
    public string? DataDir { get; init; }
    /// <summary>显示浮标、边框和确认卡。测试可以关闭；关闭后没有 ConfirmPrompt 就一律拒绝。</summary>
    public bool ShowOverlay { get; init; } = true;
    public bool InstallHooks { get; init; } = true;
    /// <summary>测试用的替身。</summary>
    public IConfirmPrompt? ConfirmPrompt { get; init; }
    /// <summary>测试用的替身，代替真实的浮标。</summary>
    public IFloater? Floater { get; init; }
    /// <summary>测试用：模拟锁屏、断开和解锁。真实的锁屏仍然有效。</summary>
    public SessionFeed? Sessions { get; init; }
    /// <summary>测试用：代替真实的鼠标键盘。</summary>
    internal InputSender? Input { get; init; }
}

/// <summary>模拟的锁屏、远程断开和解锁事件。</summary>
public sealed class SessionFeed
{
    public event Action<Microsoft.Win32.SessionSwitchReason>? Switched;
    public void Raise(Microsoft.Win32.SessionSwitchReason reason) => Switched?.Invoke(reason);
}

/// <summary>
/// 组装 Core。启动程序最先创建一个，其他模块只使用这里公开的接口：
/// Tools 注册工具，Ui 注册入口，Gate 执行工具，Settings、Text、History、Db、Notifier、SensingState、Stop、VoiceConfirm。
/// </summary>
public sealed class CoreServices : IDisposable
{
    private readonly ToolRegistry _tools = new();
    private readonly object _seeingLock = new();
    private int _seeing;

    public IDatabase Db { get; }
    /// <summary>数据库损坏并重建时，坏文件的新位置；界面据此提示用户。</summary>
    public string? CorruptBackup { get; }
    public ISettings Settings { get; }
    public ITextCatalog Text { get; }
    public IHistory History => HistoryStore;
    public IUiRegistry Ui { get; } = new UiRegistry();
    public IToolRegistry Tools => _tools;
    public IActionGate Gate { get; }
    public IStopSignal Stop => StopControl;
    public ISensing Sensing { get; } = new Sensing();
    /// <summary>界面准备好后设置 Notifier.Target。</summary>
    public RelayNotifier Notifier { get; } = new();
    public IConfirmPrompt Confirm { get; }
    /// <summary>语音模块把说完的话先交给它；替身没有实现 IVoiceConfirm 时为 null。</summary>
    public IVoiceConfirm? VoiceConfirm { get; }
    public IInjectionGuard Injection { get; }
    public IAppRules AppRules => Rules;
    /// <summary>不显示浮标的测试中为 null。</summary>
    public IFloater? Floater { get; }
    /// <summary>不显示浮标的测试中为 null。</summary>
    public IAnnotator? Annotator => OverlayUi;
    public OverlayHost? OverlayUi { get; }
    public ProgressTracker Progress { get; } = new();
    public ScreenLease Lease { get; } = new();

    public StopController StopControl { get; }
    internal InputSender Input { get; }
    internal InputMonitor? Monitor { get; }
    internal History HistoryStore { get; }
    internal AppRules Rules { get; }
    internal Observer Observer { get; }
    internal Verifier Verifier { get; }
    internal ActTool Act { get; }
    internal CoreTools CoreTools { get; }
    internal IOverlay? Overlay => OverlayUi;

    public CoreServices(CoreOptions? options = null)
    {
        options ??= new();
        var dir = options.DataDir ?? DataLocation.Resolve();
        Directory.CreateDirectory(dir);
        CoreLog.Start(dir);
        var db = new Database(dir);
        (Db, CorruptBackup) = (db, db.CorruptBackup);
        Settings = new Settings(Db);
        Text = new TextCatalog { Language = Settings.Get(SettingKeys.Language, "zh") == "en" ? "en" : "zh" };
        Settings.Changed += k => { if (k == SettingKeys.Language) Text.Language = Settings.Get(k, "zh") == "en" ? "en" : "zh"; };
        HistoryStore = new History(Db);
        Rules = new AppRules(Db, Settings);
        Injection = new InjectionGuard(Notifier, Text);
        Input = options.Input ?? new();
        StopControl = new StopController(Input);
        if (options.Sessions is { } sessions) sessions.Switched += StopControl.OnSession;
        if (options.InstallHooks) Monitor = new InputMonitor(Input, StopControl);
        Observer = new Observer(new UiaWorker(), Rules) { Allowed = () => ScreenAccess == ScreenAccess.Allowed };
        Verifier = new Verifier(Observer);
        if (options.ShowOverlay) OverlayUi = new OverlayHost(Text, Settings, Sensing, StopControl, Observer);
        Floater = options.Floater ?? OverlayUi;
        if (options.ConfirmPrompt is not null) (Confirm, VoiceConfirm) = (options.ConfirmPrompt, options.ConfirmPrompt as IVoiceConfirm);
        else
        {
            var center = new ConfirmCenter(OverlayUi, StopControl, Monitor);
            (Confirm, VoiceConfirm) = (center, center);
        }
        Act = new ActTool(this);
        CoreTools = new CoreTools(this);
        CoreTools.Register(_tools);
        Gate = new ActionGate(this, _tools);
        StopControl.Stopped += _ => EndSeeing();
    }

    /// <summary>三种权限。没有设置过时为“每步确认”。</summary>
    public PermissionMode Permission
    {
        get => Settings.Get(SettingKeys.Permission, PermissionMode.AskEach) is var m && Enum.IsDefined(m) ? m : PermissionMode.AskEach;
        set { Settings.Set(ScreenRaised, false); Settings.Set(SettingKeys.Permission, value); }
    }

    // ---------- 屏幕权限 ----------

    /// <summary>“每步确认”是因为允许看屏幕才改成“自动执行”的；关闭屏幕权限时改回来。用户自己选过以后不再算。</summary>
    private const string ScreenRaised = "core.screen_raised";
    private readonly SemaphoreSlim _askScreen = new(1, 1);

    public ScreenAccess ScreenAccess => Settings.Get(SettingKeys.Screen, "") switch { "allow" => ScreenAccess.Allowed, "off" => ScreenAccess.Off, _ => ScreenAccess.NotAsked };

    /// <summary>
    /// 允许后，看屏幕和普通操作不再逐步确认（“每步确认”改成“自动执行”）；删除、发送、关机等仍要确认，“只看不动”不变。
    /// 关闭后马上停止正在进行的屏幕操作，不再截图和读取窗口。只改软件自己的设置。
    /// </summary>
    public void SetScreenAccess(bool allow)
    {
        Settings.Set(SettingKeys.Screen, allow ? "allow" : "off");
        if (allow)
        {
            if (Permission != PermissionMode.AskEach) return;
            Permission = PermissionMode.Auto;
            Settings.Set(ScreenRaised, true);
            return;
        }
        if (Settings.Get(ScreenRaised, false) && Permission == PermissionMode.Auto) Permission = PermissionMode.AskEach;
        if (StopControl.Operating) StopControl.Stop(StopReason.StopButton);
    }

    /// <summary>
    /// 截图或读取窗口之前调用。没有问过时用小提示条问一次，并记住回答；没有回答时不记住，下次用到时再问。
    /// 返回 null 表示可以看，否则返回失败的原因。
    /// </summary>
    public async Task<ToolResult?> CheckScreenAsync(long taskId, CancellationToken ct)
    {
        if (ScreenAccess == ScreenAccess.NotAsked)
        {
            await _askScreen.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (ScreenAccess == ScreenAccess.NotAsked)
                {
                    var r = await AskUserAsync(new(Guid.NewGuid().ToString("N"), taskId, false, Text["core.screen.ask"], "",
                        [new(Text["core.screen.allow"], Text["core.screen.what"]), new(Text["core.screen.still"], Text["core.screen.dangerous"])], Text["core.screen.where"], Text["core.confirm.yes"], Text["core.confirm.no"])
                        { Brief = new(Text["core.screen.brief"], "", "", Text["core.screen.dangerous"]) }, ct).ConfigureAwait(false);
                    if (r.Answer == ConfirmAnswer.StopTask) return ToolResult.Fail(ResultCode.Stopped, "已停止，没有继续执行");
                    if (r.Answer == ConfirmAnswer.TimedOut) return ToolResult.Fail(ResultCode.Timeout, "60 秒没有回答，没有执行");
                    // 没有界面可以问时也是 Denied，但不是用户的回答
                    if (r.Answer == ConfirmAnswer.Denied && r.By == ConfirmBy.None) return ToolResult.Fail(ResultCode.Denied, "没有得到屏幕权限，没有执行");
                    SetScreenAccess(r.Answer == ConfirmAnswer.Approved);
                }
            }
            finally { _askScreen.Release(); }
        }
        return ScreenAccess == ScreenAccess.Allowed ? null : ToolResult.Fail(ResultCode.ScreenOff, Text["core.screen.off"]);
    }

    /// <summary>浏览器窗口当前的网址，用来检查网址名单；不是浏览器或读不到时为 null。</summary>
    public Task<string?> BrowserUrlAsync(WindowRef w, CancellationToken ct) => Observer.UrlAsync(w, ct);

    /// <summary>把窗口切换到前面。前台就是它或它的对话框时返回 true。</summary>
    public bool BringToFront(WindowRef w, CancellationToken ct) => Act.Activate(w, ct);

    // ---------- 刚才操作的窗口 ----------

    private static readonly TimeSpan KeepWindow = TimeSpan.FromMinutes(10);
    private readonly object _windowLock = new();
    private WindowRef? _last, _notes;
    private long _lastAt;
    private readonly List<(long Task, WindowRef Window)> _touched = [];

    /// <summary>记住软件刚才打开或操作过的窗口，没有指明窗口的要求优先用它。</summary>
    public void NoteWindow(WindowRef w)
    {
        if (w.IsOwn) return;
        lock (_windowLock)
        {
            (_last, _lastAt) = (w, Environment.TickCount64);
            if (IsNotes(w)) _notes = w;
        }
    }

    /// <summary>10 分钟内打开或操作过、现在还开着的窗口。</summary>
    public WindowRef? LastWindow
    {
        get
        {
            WindowRef? w;
            lock (_windowLock) w = Environment.TickCount64 - _lastAt < KeepWindow.TotalMilliseconds ? _last : null;
            return w is not null && WindowService.IsOpen(w) ? WindowService.Get(w.Hwnd) : null;
        }
    }

    /// <summary>
    /// 没有指明窗口时用哪个：刚才操作的窗口。之后用户按过键或点过鼠标、换到了别的窗口，就用用户换过去的那个。
    /// </summary>
    public WindowRef? CurrentWindow()
    {
        var now = WindowService.UserWindow();
        if (LastWindow is not { Minimized: false } last || now is not null && (now.Hwnd == last.Hwnd || WindowService.IsPopupOf(now, last))) return now;
        long at;
        lock (_windowLock) at = _lastAt;
        return now is not null && Monitor is { } m && m.LastPress > at ? now : last;
    }

    /// <summary>
    /// 可以直接写字的记事本：正在用的，或者软件最近打开、操作过而且还开着的那个。之后又打开了计算器等别的软件，它仍然是“刚才的记事本”。没有时为 null。
    /// </summary>
    public WindowRef? NotesWindow()
    {
        if (CurrentWindow() is { } now && IsNotes(now)) return now;
        WindowRef? pad;
        lock (_windowLock) pad = _notes;
        return pad is not null && WindowService.IsOpen(pad) ? WindowService.Get(pad.Hwnd) : null;
    }

    /// <summary>系统自带的记事本，新旧两种都算。</summary>
    internal static bool IsNotes(WindowRef w) => w.Process.Equals("notepad", StringComparison.OrdinalIgnoreCase);

    /// <summary>记下任务看过或操作过的窗口，任务结束时用来核对“窗口已经关闭”。</summary>
    internal void Touched(long task, WindowRef w)
    {
        lock (_windowLock)
        {
            if (_touched.Any(t => t.Task == task && t.Window.SameWindow(w) && t.Window.Title == w.Title)) return;
            _touched.Add((task, w));
            if (_touched.Count > 200) _touched.RemoveAt(0);
        }
    }

    /// <summary>
    /// 任务操作过的、名称相符的窗口是不是都已经关闭。标题里碰巧有相同文字的其他窗口不影响结果：
    /// 关闭“报告”文件夹以后，“报告.docx”的窗口还开着，也是关闭成功。
    /// </summary>
    internal bool ClosedBy(long task, string name)
    {
        bool Named(WindowRef w) => w.Process.Equals(name, StringComparison.OrdinalIgnoreCase) || w.Title.Contains(name, StringComparison.OrdinalIgnoreCase)
            || w.Title.Length > 1 && name.Contains(w.Title, StringComparison.OrdinalIgnoreCase);
        List<WindowRef> mine;
        lock (_windowLock) mine = [.. _touched.Where(t => t.Task == task && Named(t.Window)).Select(t => t.Window)];
        return mine.Count > 0 && !mine.Any(WindowService.IsOpen);
    }

    // ---------- 标签页（Windows 11 的资源管理器和记事本） ----------

    /// <summary>Windows 11 的资源管理器和记事本把几个文件夹、几个文件放在一个窗口里。更早的系统没有标签页。</summary>
    internal static bool CanHaveTabs(WindowRef w) => Environment.OSVersion.Version.Build >= 22000 && (w.ClassName == "CabinetWClass" || IsNotes(w));

    private Task<T> OnTabsAsync<T>(WindowRef w, Func<FlaUI.Core.AutomationElements.AutomationElement[], T> f, T fallback, CancellationToken ct) =>
        CanHaveTabs(w) && ScreenAccess == ScreenAccess.Allowed ? RunOnTabsAsync(w, f, fallback, ct) : Task.FromResult(fallback);

    private async Task<T> RunOnTabsAsync<T>(WindowRef w, Func<FlaUI.Core.AutomationElements.AutomationElement[], T> f, T fallback, CancellationToken ct)
    {
        try
        {
            return await Observer.Uia.RunAsync(a => f(a.FromHandle(w.Hwnd).FindAllDescendants(c => c.ByControlType(FlaUI.Core.Definitions.ControlType.TabItem))), Observer.ReadTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException && UiReader.IsGone(e)) { return fallback; }
    }

    /// <summary>这个窗口有几个标签页；没有标签页时为 0。</summary>
    internal Task<int> TabCountAsync(WindowRef w, CancellationToken ct) => OnTabsAsync(w, t => t.Length, 0, ct);

    /// <summary>切换到名称相同的标签页。没有这样的标签页时返回 false。</summary>
    public Task<bool> SelectTabAsync(WindowRef w, IReadOnlyList<string> names, CancellationToken ct) => OnTabsAsync(w, tabs =>
    {
        foreach (var t in tabs)
        {
            var name = t.Name.TrimStart('*').Trim();
            if (!names.Any(n => n.Length > 0 && (name.Equals(n, StringComparison.OrdinalIgnoreCase) || name.StartsWith(n + ".", StringComparison.OrdinalIgnoreCase)))) continue;
            if (t.Patterns.SelectionItem.PatternOrDefault is not { } p) continue;
            p.Select();
            return true;
        }
        return false;
    }, false, ct);

    /// <summary>这个窗口是否在禁止名单中；url 是浏览器窗口的网址。</summary>
    public bool IsForbidden(WindowRef w, string? url) => Rules.IsForbidden(w, url);

    internal async Task<ConfirmResult> AskUserAsync(ConfirmRequest r, CancellationToken ct)
    {
        if (r.TaskId > 0) HistoryStore.SetStatus(r.TaskId, TaskState.WaitingConfirm);
        try
        {
            var a = await Confirm.AskAsync(r, ct).ConfigureAwait(false);
            if (a.Answer == ConfirmAnswer.StopTask) StopControl.Stop(StopReason.StopButton);
            return a;
        }
        finally { if (r.TaskId > 0) HistoryStore.SetStatus(r.TaskId, TaskState.Running); }
    }

    /// <summary>显示“正在看屏幕”。结束后保留 1.2 秒，两次操作之间不闪烁。</summary>
    internal IDisposable BeginSeeing(WindowRef w)
    {
        lock (_seeingLock) _seeing++;
        Overlay?.SetTarget(w);
        Sensing.SetSeeing(true, w.Title);
        return new Seeing(this);
    }

    private void EndSeeing()
    {
        Sensing.SetSeeing(false, null);
        Overlay?.SetTarget(null);
    }

    private sealed class Seeing(CoreServices s) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            lock (s._seeingLock) s._seeing--;
            _ = Task.Run(async () =>
            {
                // 整轮任务还在进行（等模型回答）时继续显示
                do await Task.Delay(1200).ConfigureAwait(false);
                while (s.StopControl.Operating && !s.StopControl.ScreenToken.IsCancellationRequested);
                bool idle;
                lock (s._seeingLock) idle = s._seeing == 0;
                if (idle) s.EndSeeing();
            });
        }
    }

    public void Dispose()
    {
        StopControl.Dispose();
        Monitor?.Dispose();
        OverlayUi?.Dispose();
        Observer.Dispose();
    }
}
