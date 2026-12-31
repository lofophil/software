using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using OmniPilot.Assist.Guide;
using OmniPilot.Assist.Screen;
using OmniPilot.Assist.Search;
using OmniPilot.Assist.Solve;
using OmniPilot.Assist.Todos;
using OmniPilot.Assist.Translate;
using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Engine;
using OmniPilot.Engine.Api;
using OmniPilot.Engine.Direct;
using OmniPilot.UI;

namespace OmniPilot.Assist;

/// <summary>本模块的设置键。设置窗口直接读写，改动立即生效。</summary>
public static class AssistKeys
{
    /// <summary>随软件启动监听，默认 true。关闭后麦克风关闭，重新启动后仍然关闭。</summary>
    public const string Listen = "assist.voice.listen";
    /// <summary>codex（默认，订阅额度）、api（OpenAI API，会产生费用）或 text（只用文字）。</summary>
    public const string VoiceSource = "assist.voice.source";
    /// <summary>可以叫它的名字，用顿号、逗号或换行分开，默认 CallName.Default。</summary>
    public const string Names = "assist.voice.names";
    /// <summary>只有叫名字才响应，默认 false。打开后，待命时一律由这台电脑识别，叫了名字才执行、才连接语音服务。</summary>
    public const string NameOnly = "assist.voice.name_only";
    /// <summary>用语音回答，默认 true。没有对话时由 Windows 朗读。</summary>
    public const string SpeakAnswers = "assist.voice.answers";
    /// <summary>已经说明过“不能朗读”。能朗读以后清除。</summary>
    internal const string ToldNoSound = "assist.voice.no_sound_told";
    /// <summary>已经说明过“只能由这台电脑识别语音”。语音服务能用以后清除。</summary>
    internal const string ToldLocal = "assist.voice.local_told";
    /// <summary>按住说话的快捷键；空白表示不用。</summary>
    public const string TalkHotkey = "assist.voice.hotkey";
    /// <summary>翻译选中文字的快捷键；空白表示不用。</summary>
    public const string TranslateHotkey = "assist.translate.hotkey";
    public const string DefaultTalkHotkey = "Ctrl+Alt+V", DefaultTranslateHotkey = "Ctrl+Alt+T";
}

/// <summary>测试用的替身。正式使用时全部不填。</summary>
public sealed record AssistOptions
{
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public IVoicePage? Page { get; init; }
    public ISpeaker? Speaker { get; init; }
    /// <summary>没有语音服务时的本机识别。Page 是替身、这里又不填时，不使用 Windows 的识别；VoiceStandIn 可以自己代替，见它的 LocalRecognizer。</summary>
    public ILocalRecognizer? Recognizer { get; init; }
    /// <summary>代替 OpenAI 的网络请求。不做成设置，避免密钥发到别处。</summary>
    public HttpMessageHandler? Http { get; init; }
    /// <summary>本机的模拟 API 地址，只由测试替身使用。</summary>
    public Uri? ApiBase { get; init; }
    /// <summary>模拟锁屏和解锁，见 CoreOptions.Sessions。</summary>
    public OmniPilot.Core.SessionFeed? Sessions { get; init; }
    public bool Hotkeys { get; init; } = true;
}

/// <summary>组装语音、检索、翻译、解题、指导和任务清单。在界面线程创建，在 UiServices 之后创建，在它之前释放。</summary>
public sealed class AssistServices : IDisposable
{
    private readonly HttpClient _http;
    private readonly HoldHotkeys? _hotkeys;
    private readonly Dictionary<Type, Window> _windows = [];
    private bool _exiting;

    public EngineServices Engine { get; }
    public UiServices? Ui { get; }
    public VoiceController Voice { get; }
    public ScreenText Screen { get; }
    public GuideController Guide { get; }
    public TodoService Todos { get; }
    public Solver Solver { get; }

    private ITextCatalog T => Engine.Core.Text;

    public AssistServices(EngineServices engine, UiServices? ui, AssistOptions? options = null)
    {
        var o = options ?? new();
        (Engine, Ui) = (engine, ui);
        var core = engine.Core;
        var dispatcher = Application.Current.Dispatcher;
        core.Text.AddDictionary("zh", AssistText.Zh);
        core.Text.AddDictionary("en", AssistText.En);

        _http = new(o.Http ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
        var page = o.Page ?? new WebVoicePage(dispatcher, Path.Combine(core.Db.DataDir, "webview"));
        IVoiceLink Api(Action<string> toPage) => new ApiVoiceLink(_http, o.ApiBase ?? ApiSource.Official("openai", core.Settings), engine.Vault, core.Text, toPage, Names(core.Settings));
        Voice = new(engine, page, (source, toPage) => page is VoiceStandIn v ? v.Create(source, core.Text, source == "api" && o.ApiBase is not null ? () => Api(toPage) : null)
            : source == "api" ? Api(toPage) : new CodexVoiceLink(engine.Codex, core.Text, o.Time, Names(core.Settings)), o.Speaker ?? new WindowsSpeaker(), o.Time,
            o.Recognizer ?? (o.Page is null ? new WindowsRecognizer(engine.Direct.Phrases, () => core.Text.Language, () => (Names(core.Settings), core.Settings.Get(AssistKeys.NameOnly, false))) : o.Page as ILocalRecognizer));
        engine.Voice = Voice;
        if (o.Sessions is { } sessions) sessions.Switched += r => { if (r is Microsoft.Win32.SessionSwitchReason.SessionUnlock) Voice.Unlocked(); };
        if (core.Floater is { } floater) floater.Command += OnFloater;
        Screen = new(core, dispatcher);
        Guide = new(engine);
        Todos = new(engine, o.Time);
        Solver = new(engine);

        void Entry(string id, string key, string icon, int order, Action open) => core.Ui.Add(new(id, key, icon, order, open));
        Entry("search", "assist.search", Icons.Search, 100, () => Open<SearchWindow>().FocusInput());
        Entry("translate", "assist.translate", "M3 5h9M7.5 3v2M10 5c-.8 3.5-3 6.2-6.5 8M5 8c1 2 2.8 3.8 5 4.8M9.500 17l3.500-8l3.500 8M10.700 14.500h4.600", 200, () => Open<TranslateWindow>());
        Entry("solve", "assist.solve", "M5 3h7l3 3v11H5zM12 3v3h3M7.500 10h5M7.500 13h5", 300, () => Open<SolveWindow>());
        Entry("todo", "assist.todo", "M3 5l1.500 1.500l2.500-3M3 11l1.500 1.500l2.500-3M9.500 5.500h7.500M9.500 11.500h7.500M9.500 16.500h7.500M4 16.500h2", 400, () => Open<TodoWindow>());
        Entry(UiServices.QuickPrefix + "voice", "assist.voice", Icons.Microphone, 20, OpenVoice);
        Entry(UiServices.QuickPrefix + "shot", "assist.shot", "M3 6h3l1.500-2h5l1.500 2h3v10H3zM10 8.500a2.500 2.500 0 1 0 0 5a2.500 2.500 0 1 0 0-5", 30, () => _ = AskShotAsync());
        Entry(UiServices.GuideEntry, "assist.guide", "M5 3l10 7l-4.500 1l-2 4.500z", 40, OpenGuide);

        Voice.Blocked += OnVoiceBlocked;
        Solver.Answered += OnAnswered;
        if (!o.Hotkeys) return;
        _hotkeys = new();
        SetHotkey(AssistKeys.TalkHotkey, core.Settings.Get(AssistKeys.TalkHotkey, AssistKeys.DefaultTalkHotkey));
        SetHotkey(AssistKeys.TranslateHotkey, core.Settings.Get(AssistKeys.TranslateHotkey, AssistKeys.DefaultTranslateHotkey));
        core.Settings.Changed += OnSetting;
    }

    public static IReadOnlyList<string> Names(ISettings s) => CallName.Parse(s.Get(AssistKeys.Names, CallName.Default));

    /// <summary>界面准备好后调用：开始监听（除非已关闭），并显示错过的提醒。</summary>
    public void Start(bool listen = true)
    {
        if (listen) Voice.Start();
        Todos.Start();
    }

    /// <summary>浮标详情里的“开始或结束对话”，以及按住浮标说话。不打开对话窗口。</summary>
    private void OnFloater(FloaterCommand c, long task)
    {
        if (c == FloaterCommand.Talk) Voice.Toggle();
        else if (c == FloaterCommand.HoldStart) Voice.Press();
        else if (c == FloaterCommand.HoldEnd) Voice.Release();
    }

    // ---------- 快捷键 ----------

    private void OnSetting(string key)
    {
        if (key is AssistKeys.TalkHotkey or AssistKeys.TranslateHotkey) Application.Current.Dispatcher.BeginInvoke(() => SetHotkey(key, Engine.Core.Settings.Get(key, "")));
    }

    /// <summary>翻译选中文字的快捷键；没有设置或已被占用时为空白。</summary>
    internal string TranslateKeys => _hotkeys?.Keys(2) ?? "";

    private void SetHotkey(string key, string keys)
    {
        bool talk = key == AssistKeys.TalkHotkey;
        bool ok = _hotkeys!.Set(talk ? 1 : 2, keys, talk ? Voice.Press : () => _ = Window<TranslateWindow>().SelectionAsync(), talk ? Voice.Release : null);
        if (!ok) Engine.Core.Notifier.Show(new(NoticeKind.Warning, T["assist.hotkey.title"], T.Format("assist.hotkey.text", T[talk ? "assist.voice.hold" : "assist.translate"], keys), [], []));
        if (_windows.GetValueOrDefault(typeof(TranslateWindow)) is TranslateWindow w) w.Draw();
    }

    // ---------- 窗口 ----------

    /// <summary>取得窗口但不显示。关闭窗口只是隐藏。</summary>
    internal TWindow Window<TWindow>() where TWindow : Window
    {
        if (_windows.TryGetValue(typeof(TWindow), out var old)) return (TWindow)old;
        var w = (TWindow)Activator.CreateInstance(typeof(TWindow), this)!;
        w.Closing += (_, e) => { if (_exiting) return; e.Cancel = true; w.Hide(); };
        _windows[typeof(TWindow)] = w;
        return w;
    }

    internal void Show(Window w)
    {
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    public TWindow Open<TWindow>() where TWindow : Window { var w = Window<TWindow>(); Show(w); return w; }

    /// <summary>打开连续对话窗口并开始对话。</summary>
    public void OpenVoice()
    {
        Open<VoiceWindow>();
        Voice.StartConversation();
    }

    private GuideWindow? _guide;
    private void OpenGuide()
    {
        if (_guide is null) { _guide = new(Guide); _guide.Closed += (_, _) => _guide = null; }
        Show(_guide);
    }

    private async Task AskShotAsync()
    {
        var r = await Screen.PickRegionAsync(CancellationToken.None);
        if (r.Error.Length > 0) Engine.Core.Notifier.Show(new(NoticeKind.Warning, T["assist.shot"], r.Error, [], []));
        if (r.Value is { } png) Show(new ShotWindow(this, png));
    }

    // ---------- 通知 ----------

    private void OnVoiceBlocked(VoiceProblem p) => Application.Current.Dispatcher.BeginInvoke(() =>
    {
        if (_exiting || _windows.GetValueOrDefault(typeof(VoiceWindow)) is { IsVisible: true }) return;
        var open = new NoticeAction("choose", T[p.CanChoose ? "assist.voice.choose" : "assist.view"], () => Open<VoiceWindow>().Choose(), true);
        if (p.Basic)
        {
            Engine.Core.Notifier.Show(new(NoticeKind.Info, T["assist.voice.local.title"], $"{T[Engine.Router.Usable ? "assist.voice.local.with_model" : "assist.voice.local.basic"]}\n{T.Format("assist.voice.local.why", p.Message)}", [], [new("ok", T["ui.ok"], () => { }, true), open with { Primary = false }]));
            return;
        }
        Engine.Core.Notifier.Show(new(NoticeKind.Warning, T[p.CanChoose ? "assist.voice.blocked" : "assist.voice.blocked_mic"], $"{p.Message}\n{T["assist.voice.text_works"]}", [],
            p.CanChoose ? [open, new("text", T["assist.voice.choose_text"], Voice.UseTextOnly)] : [open]));
    });

    private void OnAnswered(Problem p, Turn t) => Application.Current.Dispatcher.BeginInvoke(() =>
    {
        if (_exiting || t.State == TaskState.Stopped || _windows.GetValueOrDefault(typeof(SolveWindow)) is SolveWindow w && w.IsShowing(p)) return;
        Engine.Core.Notifier.Show(new(t.Ok ? NoticeKind.Info : NoticeKind.Warning, T.Format(t.Ok ? "assist.solve.notice" : "assist.solve.notice_failed", p.Title), t.Ok ? "" : t.Note, [],
            [new("view", T["assist.view"], () => Open<SolveWindow>().Reveal(p), true)]));
    });

    // ---------- 共用 ----------

    /// <summary>用默认浏览器打开。只接受 http 和 https，并经过引擎记入历史。</summary>
    public void OpenUrl(string url)
    {
        if (!Links.IsWeb(url)) return;
        _ = Engine.Tasks.RunDirectAsync(new(T.Format("assist.open", new Uri(url).Host), [new DirectStep("open_url", new { url })], []));
    }

    public void SearchInBrowser(string words)
    {
        words = words.ReplaceLineEndings(" ").Trim();
        if (words.Length > 100) words = words[..100];
        if (words.Length > 0 && Engine.Direct.Match("用浏览器搜索 " + words) is { } plan) _ = Engine.Tasks.RunDirectAsync(plan);
    }

    /// <summary>例如“快速模型，2.9 秒，Codex 订阅”。</summary>
    internal string Meta(Turn t, bool strong) => T.Format("assist.meta", T[strong ? "assist.strong" : "assist.fast"], Duration(t.Took), t.Source.Length > 0 ? Engine.Router.Name(t.Source) : "");

    internal static string Duration(TimeSpan t)
    {
        bool en = Texts.Current.English;
        if (t.TotalSeconds < 60) return t.TotalSeconds.ToString(t.TotalSeconds < 10 ? "0.0" : "0") + (en ? " s" : " 秒");
        return en ? $"{(int)t.TotalMinutes} min {t.Seconds} s" : $"{(int)t.TotalMinutes} 分 {t.Seconds} 秒";
    }

    public void Dispose()
    {
        _exiting = true;
        Engine.Core.Settings.Changed -= OnSetting;
        if (Engine.Core.Floater is { } floater) floater.Command -= OnFloater;
        Engine.Voice = null;
        _hotkeys?.Dispose();
        _guide?.Close();
        foreach (var w in _windows.Values) w.Close();
        Guide.Dispose();
        Voice.Dispose();
        Todos.Dispose();
        Solver.Dispose();
        Screen.Dispose();
        _http.Dispose();
    }
}

/// <summary>全局快捷键。按住说话要知道什么时候松开，所以按下后查询这个键的状态，直到松开。</summary>
internal sealed class HoldHotkeys : IDisposable
{
    [DllImport("user32", SetLastError = true)] private static extern int RegisterHotKey(nint h, int id, uint modifiers, uint key);
    [DllImport("user32")] private static extern int UnregisterHotKey(nint h, int id);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int vk);

    private sealed record Item(int Id, string Keys, ushort Main, Action Down, Action? Up);

    // 只接收消息。默认的样式带“可见”，建立时会把键盘焦点从用户正在用的软件抢走
    private readonly HwndSource _window = new(new HwndSourceParameters("OmniPilot assist hotkeys") { ParentWindow = -3, WindowStyle = 0 });
    private readonly Dictionary<int, Item> _items = [];
    private int _next;

    public HoldHotkeys() => _window.AddHook(Hook);

    /// <summary>已经登记成功的组合。</summary>
    public string Keys(int slot) => _items.GetValueOrDefault(slot)?.Keys ?? "";

    /// <summary>keys 为空白时取消。新的注册成功后才取消旧的。</summary>
    public bool Set(int slot, string keys, Action down, Action? up)
    {
        var old = _items.GetValueOrDefault(slot);
        if (keys.Trim().Length > 0)
        {
            if (!KeyChord.TryParse(keys, out var k) || k.NoModifiers) return false;
            if (old?.Keys == k.ToString()) return true;
            uint mods = (uint)k.Modifiers.Sum(m => m switch { KeyChord.Alt => 1, KeyChord.Ctrl => 2, KeyChord.Shift => 4, _ => 8 });
            if (RegisterHotKey(_window.Handle, ++_next, mods | 0x4000, k.Main) == 0) return false;
            _items[slot] = new(_next, k.ToString(), k.Main, down, up);
        }
        else _items.Remove(slot);
        if (old is not null) _ = UnregisterHotKey(_window.Handle, old.Id);
        return true;
    }

    private nint Hook(nint h, int m, nint w, nint l, ref bool handled)
    {
        if (m != 0x0312 || _items.Values.FirstOrDefault(i => i.Id == w) is not { } hit) return 0;
        handled = true;
        hit.Down();
        if (hit.Up is { } up) _ = Task.Run(async () => { while (GetAsyncKeyState(hit.Main) < 0) await Task.Delay(20); up(); });
        return 0;
    }

    public void Dispose()
    {
        foreach (var i in _items.Values) _ = UnregisterHotKey(_window.Handle, i.Id);
        _window.Dispose();
    }
}
