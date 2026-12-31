using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Engine;
using OmniPilot.Engine.Tasks;

namespace OmniPilot.UI;

/// <summary>组装界面。在界面线程创建，要先有 Application。</summary>
public sealed class UiServices : INotifier, IDisposable
{
    /// <summary>全局快捷键，默认 Ctrl+Alt+Space。</summary>
    public const string HotkeySetting = "ui.hotkey", DefaultHotkey = "Ctrl+Alt+Space";
    /// <summary>入口的 Id 以它开头时，显示为输入条和输入框下面的快捷按钮，其他显示在主界面左侧。</summary>
    public const string QuickPrefix = "bar.";
    /// <summary>Order 不小于它的入口（例如“设置”）放在左侧最下面。</summary>
    public const int BottomOrder = 1000;
    /// <summary>“教我点哪里”入口的 Id；登记后，“没有进展”的提示卡会显示这个按钮。</summary>
    public const string GuideEntry = "bar.guide";

    internal static ThemeManager? Theme { get; private set; }
    internal static bool IsQuick(UiEntry e) => e.Id.StartsWith(QuickPrefix, StringComparison.Ordinal);

    private readonly EngineServices _engine;
    private readonly Application _app;
    private readonly Hotkey _hotkey;
    private readonly HashSet<long> _told = [], _paused = [];
    private MainWindow? _main;
    private BarWindow? _bar;
    private HistoryWindow? _history;
    private NoticeWindow? _notices;
    private bool _exiting;

    public UiServices(EngineServices engine)
    {
        (_engine, _app) = (engine, Application.Current);
        var core = engine.Core;
        core.Text.AddDictionary("zh", UiText.Zh);
        core.Text.AddDictionary("en", UiText.En);
        Texts.Current.Use(core.Text, _app.Dispatcher);
        Theme = new(_app, core.Settings);
        core.Ui.Add(new("history", "ui.history", Icons.History, 600, ShowHistory));
        core.Notifier.Target = this;
        Reading.Opener = url => engine.Launcher.Url(url);
        if (core.Floater is { } floater) floater.Command += OnFloater;
        engine.Tasks.Changed += OnTask;
        _hotkey = new(ShowBar);
        if (!SetHotkey(core.Settings.Get(HotkeySetting, DefaultHotkey)))
            Show(new(NoticeKind.Warning, core.Text["ui.hotkey.title"], core.Text.Format("ui.hotkey.text", core.Settings.Get(HotkeySetting, DefaultHotkey)), [], []));
        if (core.CorruptBackup is { } file) Show(new(NoticeKind.Warning, core.Text["ui.notice.corrupt"], core.Text.Format("ui.notice.corrupt_text", file), [], []));
    }

    private void OnFloater(FloaterCommand c, long task)
    {
        if (c == FloaterCommand.More) _app.Dispatcher.BeginInvoke(ShowBar);
        else if (c == FloaterCommand.OpenResult) _app.Dispatcher.BeginInvoke(() => ShowMain(task));
    }

    // ---------- 窗口 ----------

    public void ShowBar() => (_bar ??= new(_engine)).Open();

    /// <summary>用户关闭了主界面（只是隐藏）。提交要求后自动隐藏时不触发。</summary>
    public event Action? MainClosed;

    public void ShowMain(long taskId = 0)
    {
        if (_main is null)
        {
            _main = Keep(new MainWindow(_engine));
            _main.Closing += (_, _) => { if (!_exiting) MainClosed?.Invoke(); };
        }
        Front(_main);
        if (taskId > 0) _app.Dispatcher.BeginInvoke(() => _main.Reveal(taskId));
        else _main.FocusInput();
    }

    public void ShowHistory() => Front(_history ??= Keep(new HistoryWindow(_engine)));

    /// <summary>关闭窗口只是隐藏，正在做的任务不受影响；退出由托盘处理。</summary>
    private T Keep<T>(T w) where T : Window
    {
        w.Closing += (_, e) => { if (_exiting) return; e.Cancel = true; w.Hide(); };
        return w;
    }

    private static void Front(Window w)
    {
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    // ---------- 快捷键 ----------

    /// <summary>换成新的快捷键并保存。格式不对或已被占用时返回 false，原来的继续有效。</summary>
    public bool SetHotkey(string keys)
    {
        if (!KeyChord.TryParse(keys, out var k) || k.NoModifiers || !_hotkey.Register(k)) return false;
        if (_engine.Core.Settings.Get(HotkeySetting, DefaultHotkey) != keys) _engine.Core.Settings.Set(HotkeySetting, keys);
        return true;
    }

    /// <summary>打开输入条的快捷键现在能不能用。被其他软件占用时为 false。</summary>
    public bool HotkeyReady => _hotkey.Registered;

    // ---------- 提示 ----------

    public void Show(Notice n) => _app.Dispatcher.BeginInvoke(() =>
    {
        if (_exiting) return;
        // Core 的“没有进展”提示只有“再试一次”，这里补上另外两个按钮
        if (n.TaskId > 0 && n.Actions is [{ Id: "retry" } retry])
        {
            var more = new List<NoticeAction> { new("more", _engine.Core.Text["core.more"], ShowBar, true), retry with { Primary = false } };
            if (_engine.Core.Ui.Entries.FirstOrDefault(e => e.Id == GuideEntry) is { } guide) more.Add(new("guide", _engine.Core.Text["ui.notice.guide"], guide.Open));
            n = n with { Actions = more };
        }
        // 不用用户决定的提示只在浮标上显示几秒钟，不弹出卡片。和任务无关的警告（例如快捷键被占用）没有别的地方可以看，仍然显示
        if (_engine.Core.Floater is { } floater && n.Actions.Count == 0 && n.Kind != NoticeKind.Danger && (n.Kind == NoticeKind.Info || n.TaskId > 0))
        {
            var text = Brief(n.Text, 160);
            // 和任务无关的事（例如改用了收费的 API）正在操作时也要看得到，全部内容都写在详情里
            if (n is { Kind: NoticeKind.Info, TaskId: 0 }) floater.ShowHint(n.Title, Brief(n.Text, 320));
            else if (n.Kind == NoticeKind.Info) floater.ShowResult(n.Title, text, n.TaskId);
            else floater.ShowProblem(n.Title, text, n.TaskId);
            return;
        }
        (_notices ??= new(_engine.Core.Floater)).Add(n);
    });

    /// <summary>测试用：正在显示的提示。</summary>
    internal IReadOnlyList<Notice> Notices => _notices?.Shown ?? [];

    /// <summary>浮标显示正在做的要求。后台任务和其他窗口自己的请求不占用浮标。</summary>
    private void ShowWork()
    {
        var now = _engine.Tasks.Active.LastOrDefault(t => !t.Background && !t.Request.Standalone && t.Status is TaskState.Running or TaskState.WaitingConfirm);
        _engine.Core.Floater?.SetWork(now is null ? null : Brief(now.More.LastOrDefault() ?? now.Text, 60));
    }

    private static string Brief(string s, int max) => s.ReplaceLineEndings(" ") is var x && x.Length > max ? x[..max] + "…" : x;

    internal void OnTask(EngineTask t)
    {
        ShowWork();
        // 不是对软件说的话：不提示
        if (t.Ignored) { _app.Dispatcher.BeginInvoke(() => _notices?.CloseTask(t.Id)); return; }
        bool asking = t.Question.Length > 0 && !t.Ended;
        if (!t.Ended && !asking)
        {
            // 只在暂停后又继续时关闭提示。“没有进展”等提示出现时任务还是进行中，不能马上关掉
            bool resumed;
            lock (_told)
            {
                _told.Remove(t.Id);
                if (t.Status == TaskState.Paused) _paused.Add(t.Id);
                resumed = t.Status == TaskState.Running && _paused.Remove(t.Id);
            }
            if (resumed) _app.Dispatcher.BeginInvoke(() => _notices?.CloseTask(t.Id));
            return;
        }
        // 每个问题和每次结束只提示一次
        lock (_told)
        {
            if (!_told.Add(t.Id)) return;
            if (asking) _paused.Add(t.Id); else _paused.Remove(t.Id);
        }
        // 普通的“已完成”只在浮标上显示几秒钟；其他模块自己显示结果
        if (t.Status == TaskState.Completed && !t.Request.Standalone)
            _engine.Core.Floater?.ShowResult(_engine.Core.Text.Format("ui.notice.done", Brief(t.Text, 24)), t.Direct ? "" : Brief(MarkdownText.ToPlain(t.Answer), 160), t.Id);
        else if (t.AnswerOnly && !t.Request.Standalone)
            _engine.Core.Floater?.ShowResult(_engine.Core.Text.Format("ui.notice.answered", Brief(t.Text, 24)), Brief(MarkdownText.ToPlain(t.Answer), 130) + "\n" + t.Note, t.Id);
        // 付款、密码等要用户自己做的：直接说请你自己操作，不只写“没有完成”
        else if (t is { Status: TaskState.Unfinished, ForUser: true } && !t.Request.Standalone)
            _engine.Core.Floater?.ShowProblem(_engine.Core.Text.Format("ui.notice.yourself", Brief(t.Text, 24)), Brief(MarkdownText.ToPlain(t.Note), 160), t.Id);
        // “没有完成”是约 5 秒后消失的小提示，完整内容在历史中。用户自己取消确认的，不用再提示
        else if (t.Status == TaskState.Unfinished && !t.Request.Standalone && !t.Declined)
            _engine.Core.Floater?.ShowProblem(_engine.Core.Text.Format("ui.notice.failed", Brief(t.Text, 24)), Brief(MarkdownText.ToPlain(t.Note), 160), t.Id);
        _app.Dispatcher.BeginInvoke(() =>
        {
            _notices?.CloseTask(t.Id);
            // 只有要用户回答时才弹出卡片；主界面中已经看得到
            if (!asking || _main is { IsActive: true } || t.Request.Standalone) return;
            var text = _engine.Core.Text;
            var view = new NoticeAction("view", text["ui.view"], () => ShowMain(t.Id));
            Show(new(NoticeKind.Info, text["ui.notice.question"], MarkdownText.ToPlain(t.Question), [], [.. t.Options.Select(o => new NoticeAction("option", o.Text, o.Choose)), view], t.Id));
        });
    }

    public void Dispose()
    {
        _exiting = true;
        _engine.Tasks.Changed -= OnTask;
        _engine.Core.Notifier.Target = null;
        if (_engine.Core.Floater is { } floater) floater.Command -= OnFloater;
        _hotkey.Dispose();
        foreach (var w in new Window?[] { _main, _bar, _history, _notices }) w?.Close();
        Theme?.Dispose();
    }
}

/// <summary>全局快捷键。新的注册成功后才取消旧的。</summary>
internal sealed class Hotkey : IDisposable
{
    [DllImport("user32", SetLastError = true)] private static extern int RegisterHotKey(nint h, int id, uint modifiers, uint key);
    [DllImport("user32")] private static extern int UnregisterHotKey(nint h, int id);
    private const int Message = 0x0312, NoRepeat = 0x4000;

    // 只接收消息。默认的样式带“可见”，建立时会把键盘焦点从用户正在用的软件抢走
    private readonly HwndSource _window = new(new HwndSourceParameters("OmniPilot hotkey") { ParentWindow = -3, WindowStyle = 0 });
    private readonly Action _pressed;
    private KeyChord? _now;
    private int _id;

    public Hotkey(Action pressed) { _pressed = pressed; _window.AddHook(Hook); }

    private nint Hook(nint h, int m, nint w, nint l, ref bool handled)
    {
        if (m == Message && w == _id) { handled = true; _pressed(); }
        return 0;
    }

    public bool Registered => _now is not null;

    public bool Register(KeyChord k)
    {
        if (_now is not null && _now.ToString() == k.ToString()) return true;
        uint mods = (uint)k.Modifiers.Sum(m => m switch { KeyChord.Alt => 1, KeyChord.Ctrl => 2, KeyChord.Shift => 4, _ => 8 });
        if (RegisterHotKey(_window.Handle, _id + 1, mods | NoRepeat, k.Main) == 0) return false;
        if (_id > 0) _ = UnregisterHotKey(_window.Handle, _id);
        _id++;
        _now = k;
        return true;
    }

    public void Dispose()
    {
        if (_id > 0) _ = UnregisterHotKey(_window.Handle, _id);
        _window.Dispose();
    }
}
