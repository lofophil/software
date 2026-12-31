using System.Threading.Channels;
using Microsoft.Win32;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Store;
using OmniPilot.Engine;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;
using OmniPilot.UI;

namespace OmniPilot.Assist.Voice;

/// <summary>Off：麦克风关闭；Standby：只在本机判断有没有人说话，不上传；Live：正在对话；Blocked：不能使用，等用户选择。</summary>
public enum VoiceState { Off, Standby, Connecting, Live, Blocked }

/// <summary>Who：you、talking（还没说完）、me、cut（被打断的回答）、note。</summary>
public sealed record VoiceLine(string Who, string Text, string Note = "");

/// <summary>CanChoose：可以选“只用文字”或“改用 API 语音”；没有麦克风时换来源没有用，所以为 false。</summary>
/// <param name="Basic">仍然可以说话，由这台电脑识别。</param>
public sealed record VoiceProblem(string Message, bool CanChoose, string Link = "", bool NoMicrophone = false, bool Basic = false);

/// <summary>
/// 语音的全部判断。对方只负责听和说；说完的整句话先回答确认卡，再判断是不是对软件说的，最后交给引擎执行。
/// 内部状态只在一个队列中修改，页面、网络和计时器的消息都排队处理。
/// </summary>
public sealed partial class VoiceController : IVoiceEntry, IDisposable
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HoldLinger = TimeSpan.FromSeconds(8), TickEvery = TimeSpan.FromMilliseconds(250), ConnectLimit = TimeSpan.FromSeconds(40);

    /// <summary>Passive：监听时听到声音自动开始；Talk：连续对话；Hold：按住说话。</summary>
    private enum Kind { Passive, Talk, Hold }

    private readonly EngineServices _engine;
    private readonly IVoicePage _page;
    private readonly Func<string, Action<string>, IVoiceLink> _links;
    private readonly ISpeaker _speaker;
    private readonly TimeProvider _time;
    private readonly Channel<Action> _queue = Channel.CreateUnbounded<Action>(new() { SingleReader = true });
    /// <summary>_soon：说完以后不等下一次 _timer，马上看能不能执行。</summary>
    private readonly ITimer _timer, _soon;
    private readonly object _lines = new();
    private readonly List<VoiceLine> _shown = [];
    private readonly Dictionary<long, string?> _tracked = [];
    private readonly HashSet<string> _asked = [];

    // 以下只在队列中修改
    private readonly Utterance _say;
    private Kind _kind;
    private bool _mic, _micWanted, _locked, _holding, _speaking, _playing, _engaged, _muted, _capturing, _replyOpen, _disposed;
    private int _id;
    private IVoiceLink? _link;
    private CancellationTokenSource _linkCts = new();
    private VoiceMeter? _meter;
    private DateTimeOffset _lastSound, _lastPlay, _since, _releasedAt;
    private DateTimeOffset? _barge;
    private string _recent = "", _lastText = "";
    /// <summary>最近处理过的几句话，旧的在前。</summary>
    private readonly List<Sentence> _past = [];
    /// <summary>归到旧句子、但内容不像的转交：也许是正在说的这句话的，先记下。</summary>
    private (string Text, string Id, DateTimeOffset At)? _loose;
    /// <summary>已经出声再问过一次的确认卡。</summary>
    private string _askedCard = "";
    private TaskCompletionSource<string?>? _dictate;

    // 没有对话时由 Windows 朗读。_later：正在连接时先等一下，接通后由对话说出来
    private readonly Queue<(long Task, string Text)> _speeches = [], _later = [];
    private readonly Dictionary<long, int> _requests = [];
    private CancellationTokenSource? _speech;
    private long _speechTask;
    private DateTimeOffset _speechEnded = DateTimeOffset.MinValue;
    /// <summary>监听引起的对话平时不出声；要说出别处提出的要求的结果时，临时出声。</summary>
    private bool _aloud;
    /// <summary>对话播放的声音和 Windows 朗读的声音，分开记。_loud：页面现在会不会出声。</summary>
    private readonly OwnVoice _ownPage = new(), _ownSpeech = new();
    private bool _loud = true;
    /// <summary>只收到文字、没有听到开口的话，实际说话的时间按早这么多计算。</summary>
    private static readonly TimeSpan TextDelay = TimeSpan.FromSeconds(2);
    /// <summary>还不能确定是不是对软件说的话：确定以前不出声，也不显示。</summary>
    private readonly Dictionary<long, string> _quiet = [];

    internal VoiceController(EngineServices engine, IVoicePage page, Func<string, Action<string>, IVoiceLink> links, ISpeaker speaker, TimeProvider time, ILocalRecognizer? local = null)
    {
        (_engine, _page, _links, _speaker, _time, _local) = (engine, page, links, speaker, time, local);
        _say = new() { Harmless = Harmless };
        _soon = time.CreateTimer(_ => Post(Tick), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _page.Received += e => Post(() => OnPage(e));
        engine.Core.Stop.Stopped += OnStopped;
        engine.Core.Settings.Changed += OnSetting;
        engine.Tasks.Changed += OnTask;
        engine.Router.Changed += OnRouter;
        SystemEvents.SessionSwitch += OnSession;
        _timer = time.CreateTimer(_ => Post(Tick), null, TickEvery, TickEvery);
        _ = Task.Run(async () =>
        {
            await foreach (var work in _queue.Reader.ReadAllAsync())
                try { work(); }
                catch (Exception e) { CoreLog.Error("语音处理出错", e); }
        });
    }

    // ---------- 对外 ----------

    public VoiceState State { get; private set; }
    public VoiceProblem? Problem { get; private set; }
    /// <summary>正在使用的来源。</summary>
    public string Source { get; private set; } = "";
    public bool Uploading => !_basic && (State is VoiceState.Connecting or VoiceState.Live && _capturing);
    public bool Muted => _muted;
    public bool Holding => _holding;
    /// <summary>对话窗口中的方式：true 为按住说话。</summary>
    public bool HoldMode { get; private set; }
    public double Level { get; private set; }
    public IReadOnlyList<VoiceLine> Lines { get { lock (_lines) return [.. _shown]; } }

    public bool Available => true;
    /// <summary>状态、文字或音量有变化，可能在任意线程触发。</summary>
    public event Action? Changed;
    /// <summary>需要用户看到：不能使用语音，或只能由这台电脑识别（Basic）。</summary>
    public event Action<VoiceProblem>? Blocked;

    private ISettings Settings => _engine.Core.Settings;
    private ITextCatalog T => _engine.Core.Text;
    private string Choice => Settings.Get(AssistKeys.VoiceSource, "codex") switch { "api" => "api", "text" => "text", _ => "codex" };
    private bool Listening => Settings.Get(AssistKeys.Listen, true) && Choice != "text";
    private DateTimeOffset Now => _time.GetUtcNow();
    private bool InSession => State is VoiceState.Connecting or VoiceState.Live;

    /// <summary>随软件启动。默认打开监听；声音只在本机判断，有人说话才连接。</summary>
    public void Start() => Post(() => { _started = true; Rest(); });

    /// <summary>按住说话。</summary>
    public void Press() => Post(() =>
    {
        if (_holding) return;
        (_holding, _kind, _engaged, _opened) = (true, Kind.Hold, true, !InSession);
        if (_playing) Silence();
        _heardAt = Now;
        // 刚才在朗读：丢掉录到的自己的声音，这次说的话从余音之后算起
        if (_basic && _speech is not null) { _heardAt += TimeSpan.FromMilliseconds(350); Capture(false, true); }
        Hush();
        if (State == VoiceState.Live) { if (_basic) Local(true, true); Capture(true); Report(); }
        else Begin(Kind.Hold);
    });

    /// <summary>松开后，新的声音不再上传。</summary>
    public void Release() => Post(() =>
    {
        if (!_holding) return;
        (_holding, _releasedAt) = (false, Now);
        Capture(false);
        Report();
    });

    public void StartConversation() => Post(() => { _engaged = true; _opened = !InSession; HoldMode = false; if (InSession) { _kind = Kind.Talk; if (_basic) Local(true); Capture(!_muted); Play(true); Report(); } else Begin(Kind.Talk); });
    public void EndConversation() => Post(() => { _awake = false; if (InSession) End(); else if (NameOnly) Rest(); });

    /// <summary>点一下浮标：没有对话就开始，正在对话就结束。监听引起、还没有确定是对软件说的对话，算没有对话。</summary>
    public void Toggle() => Post(() => { if (InSession && (_kind != Kind.Passive || _engaged)) { _awake = false; End(); } else StartConversation(); });

    /// <summary>在对话窗口中切换方式。</summary>
    public void SetHoldMode(bool hold) => Post(() =>
    {
        HoldMode = hold;
        if (InSession) { _kind = hold ? Kind.Hold : Kind.Talk; _releasedAt = Now; if (_basic) Local(true, hold); Capture(hold ? _holding : !_muted); }
        Report();
    });

    public void Mute(bool on) => Post(() => { _muted = on; if (InSession) Capture(!on && (_kind != Kind.Hold || _holding)); Report(); });

    public void UseTextOnly() => Post(() => { Choose("text"); Problem = Limited = null; End(); });

    /// <summary>用户看过费用说明后才调用。</summary>
    public void UseApi() => Post(() => { Choose("api"); Reconnect(); });

    /// <summary>重新使用语音服务。之前没有找到或没有登录 Codex 时，先重新检查。</summary>
    public void Retry() => Post(() =>
    {
        if (Choice == "text") Choose("codex");
        if (CodexDown is null) { Reconnect(); return; }
        Add(new("note", T["assist.voice.local.checking"]));
        _ = Task.Run(async () =>
        {
            try { await _engine.Router.CheckAsync(SourceIds.Codex, CancellationToken.None, byUser: true).ConfigureAwait(false); }
            catch (Exception e) { CoreLog.Error("重新检查 Codex 出错", e); }
            Post(Reconnect);
        });
    });

    private void Choose(string source) { _applied = source; Settings.Set(AssistKeys.VoiceSource, source); }

    private void Reconnect()
    {
        if (_disposed) return;
        Problem = Limited = null;
        if (InSession) End();
        _engaged = true;
        Begin(Kind.Talk);
    }

    /// <summary>把下一句话作为文字返回，不当作要求执行。对话结束或不能使用时返回 null。</summary>
    public async Task<string?> DictateAsync(CancellationToken ct)
    {
        var t = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            _dictate?.TrySetResult(null);
            _dictate = t;
            _engaged = true;
            if (InSession) { _kind = Kind.Talk; if (_basic) Local(true); Capture(true); } else Begin(Kind.Talk);
            if (Problem is not null || _locked) t.TrySetResult(null);
        });
        using var _ = ct.Register(() => t.TrySetResult(null));
        return await t.Task.ConfigureAwait(false);
    }

    private void Post(Action a) => _queue.Writer.TryWrite(a);

    /// <summary>等到目前为止的消息处理完，测试使用。</summary>
    internal Task Settled() { var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Post(t.SetResult); return t.Task; }

    // ---------- 状态 ----------

    private void Report()
    {
        _engine.Core.Sensing.SetHearing(_mic, _mic && Uploading);
        _engine.Core.Floater?.SetMicrophone(Problem is { NoMicrophone: true });
        _engine.Core.Floater?.SetSpeaking(_speech is not null || _playing && Audible);
        _engine.Core.Floater?.SetLocalVoice(LocalState);
        Changed?.Invoke();
    }

    private void Set(VoiceState s) { State = s; Report(); }

    private void Play(bool on)
    {
        _page.Play(_loud = on);
        if (!on) _ownPage.End(Now, true); else if (_playing) _ownPage.Begin(Now);
    }

    private void Capture(bool on, bool drop = false) { _capturing = on; _page.Capture(on, drop); }

    /// <summary>没有对话时的状态：监听打开就待命，否则关闭麦克风。</summary>
    private void Rest()
    {
        if (_disposed) return;
        if (Listening && !_locked && Problem is null && !NameBlocked)
        {
            // 只有叫名字才响应：待命时由这台电脑听名字，不连接也不上传
            bool local = Asleep || UseLocal();
            if (local && _basic && _mic && State == VoiceState.Standby) { Report(); return; } // 不要打断正在听的一句话
            Local(local);
            Capture(local, true);
            // 由这台电脑识别时没有连接要避免，灵敏一些，“静音”这样短的指令才不会漏掉
            _page.Standby(!local);
            if (!_micWanted) { _micWanted = true; _page.Microphone(true); }
            Set(_mic ? VoiceState.Standby : VoiceState.Off);
            return;
        }
        Local(false);
        if (_micWanted) { _micWanted = false; _page.Microphone(false); }
        _mic = _speaking = false;
        Level = 0;
        Set(Problem is null ? VoiceState.Off : VoiceState.Blocked);
    }

    /// <param name="passing">断网、超时等会自己恢复的原因。</param>
    private void Fail(string message, bool choose, string link = "", bool noMicrophone = false, bool passing = false)
    {
        if (choose && CanBeLocal)
        {
            // 语音服务不能用：不停用语音，改由这台电脑识别。用户自己打开的，接着听
            var (kind, holding, dictate) = (_kind, _holding, _dictate);
            _dictate = null;
            Limit(message, passing && CodexDown is null);
            // 连接时说的话还没有送出：留给本机识别，不能丢
            var said = _since;
            _page.Keep();
            bool on = kind != Kind.Passive || dictate is not null;
            End(on);
            _heardAt = said;
            if (!on) return;
            (_dictate, _engaged, _holding, _keptFrom) = (dictate, true, holding, said);
            Begin(kind);
            if (!InSession) Rest();
            return;
        }
        if (choose && _local is not null) message = T.Format("assist.voice.local.none", message);
        Problem = new(message, choose, link, noMicrophone);
        End();
        CoreLog.Warn("不能使用语音：" + message);
        Blocked?.Invoke(Problem);
    }

    private void Begin(Kind kind)
    {
        if (_locked || _disposed) return;
        if (InSession) return;
        Hush();
        _kind = kind;
        if (Choice == "text")
        {
            Problem = new(T["assist.voice.text_only"], true);
            End();
            Blocked?.Invoke(Problem);
            return;
        }
        Problem = null;
        if (!_mic)
        {
            // 麦克风打开后再连接，见 OnPage 的 mic
            State = VoiceState.Connecting;
            _since = _lastSound = Now;
            Capture(kind != Kind.Hold || _holding);
            if (!_micWanted) { _micWanted = true; _page.Microphone(true); }
            Report();
            return;
        }
        Connect();
    }

    private void Connect()
    {
        bool opened = _opened;
        _opened = false;
        // 上次是断网或超时：用户打开对话时再连接一次
        if (opened && Limited is not null && _passing) Again();
        if (UseLocal()) { StartLocal(); return; }
        Local(false);
        Source = Choice == "api" ? SourceIds.OpenAi : SourceIds.Codex;
        if (Choice == "api")
        {
            _meter = VoiceMeter.TryStart(_engine, T["assist.voice.session"], _time, out var over);
            if (_meter is null) { _replay = false; Fail(T.Format("assist.voice.fail.budget", T["assist.voice.over." + over]), true); return; }
        }
        _say.Reset();
        _since = _lastSound = Now;
        Forget();
        (_barge, _recent, _replyOpen) = (null, "", false);
        _page.Standby(false);
        Capture(_kind == Kind.Hold ? _holding : !_muted);
        Play(_kind != Kind.Passive || _engaged);
        if (_replay) { _replay = false; _named = true; _say.Begin(_heardAt); _page.Replay(); }
        _page.Connect(++_id);
        Set(VoiceState.Connecting);
    }

    /// <summary>结束对话：关闭连接后立即安静，也不再上传。</summary>
    /// <param name="again">马上由本机接着听，麦克风不用关。</param>
    private void End(bool again = false)
    {
        _id++;
        _ownPage.End(Now, true);
        _page.Hang();
        _linkCts.Cancel();
        if (_link is { } l) { _link = null; _ = Task.Run(async () => { try { await l.DisposeAsync(); } catch (Exception e) { CoreLog.Error("关闭语音连接出错", e); } }); }
        _meter?.Stop();
        _meter = null;
        _say.Reset();
        Forget();
        (_barge, _engaged, _playing, _holding, _muted, _aloud, _kind) = (null, false, false, false, false, false, Kind.Passive);
        CloseReply();
        RemoveTalking();
        _dictate?.TrySetResult(null);
        _dictate = null;
        State = VoiceState.Off;
        _named = false;
        if (_awake && !again && Now - _lastSound >= IdleLimit) _awake = false;
        if (!again) Rest();
        // 没有接通：原来要由对话说的，改由 Windows 朗读
        while (_later.TryDequeue(out var x)) Speak(x.Task, x.Text);
    }

    private void OnStopped(StopReason r) => Post(() =>
    {
        // 移动鼠标只停止屏幕操作，不影响朗读
        if (r != StopReason.UserMouse) Hush();
        if (r is StopReason.SessionLocked or StopReason.SessionDisconnected or StopReason.AppExit) { _locked = true; End(); }
        else if (r is StopReason.StopButton or StopReason.EscTwice && _playing) Silence();
    });

    private void OnSession(object? s, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.RemoteConnect or SessionSwitchReason.ConsoleConnect) Unlocked();
    }

    internal void Unlocked() => Post(() => { if (!_locked) return; _locked = false; Rest(); });

    private void OnSetting(string key)
    {
        if (key is AssistKeys.Names or AssistKeys.NameOnly) Post(() =>
        {
            // 刚打开“只有叫名字才响应”：监听引起的对话马上结束，重新待命
            _awake = false;
            if (InSession && _kind == Kind.Passive) End(); else if (!InSession) Rest();
        });
        if (key is AssistKeys.Listen or AssistKeys.VoiceSource) Post(() =>
        {
            if (key == AssistKeys.VoiceSource && Choice != _applied)
            {
                _applied = Choice;
                Problem = Limited = null;
                if (InSession && _basic) End();
            }
            // 关闭监听时，监听引起的对话也马上结束；用户自己打开的对话不受影响
            if (InSession && (_kind == Kind.Passive && !Listening || Choice == "text")) End();
            else if (!InSession) Rest();
        });
    }

    // ---------- 页面 ----------

    private void OnPage(PageEvent e)
    {
        switch (e.Type)
        {
            case "mic" when e.On:
                _mic = true;
                if (!_micWanted) { _page.Microphone(false); break; }
                if (State == VoiceState.Connecting) Connect(); else Rest();
                break;
            case "mic" when e.Error.Length > 0:
                (_mic, _micWanted) = (false, false);
                Fail(T[e.Error switch
                {
                    "NotAllowedError" or "SecurityError" => "assist.voice.fail.mic_denied", "NoWebView2" => "assist.voice.fail.webview", "PageCrashed" or "PageFailed" => "assist.voice.fail.page",
                    "NotReadableError" or "AbortError" => "assist.voice.fail.mic_busy", _ => "assist.voice.fail.mic",
                }], false, e.Error == "NoWebView2" ? "https://developer.microsoft.com/microsoft-edge/webview2/" : "", e.Error is not ("NoWebView2" or "PageCrashed" or "PageFailed" or "NotAllowedError" or "SecurityError" or "NotReadableError" or "AbortError"));
                break;
            case "mic": if (_micWanted) break; _mic = false; Report(); break;
            case "speech":
                _speaking = e.On;
                if (_basic)
                {
                    if (_capturing) _lastSound = Now;
                    if (e.On && !_holding) _heardAt = Now;
                    Report();
                    break;
                }
                // 自己朗读的声音被麦克风听到，不能引起连接，更不能当作要求或“确认”
                if (e.On && State == VoiceState.Standby && Listening && !HearingItself) { (_kind, _engaged) = (Kind.Passive, _awake); Capture(true); Connect(); }
                if (!InSession || !_capturing) break;
                _lastSound = Now;
                if (e.On && _say.Empty) _say.Begin(Now); else _say.Sound(Now);
                if (!e.On) Soon();
                break;
            case "take" when e.Same: OnSame(); break;
            case "take": OnTake(e.Data); break;
            case "early": OnEarly(e.Data); break;
            case "pause": if (_early is { } early) { early.Paused = true; Quicken(early); } break;
            case "resume": _early?.Stop(); _early = null; break;
            case "level":
                Level = e.Level;
                Changed?.Invoke();
                break;
            case "playing":
                (_playing, _lastPlay, _lastSound) = (e.On, Now, Now);
                if (!e.On) _ownPage.End(Now, false); else if (_loud) _ownPage.Begin(Now);
                if (!e.On && _aloud) { _aloud = false; if (!Audible) Play(false); }
                Report();
                break;
            case "barge": if (InSession) { Cut(); _barge = Now; _loud = false; _ownPage.End(Now, true); } break; // 页面已经自己停止出声
            case "offer" when e.Id == _id && State == VoiceState.Connecting: StartLink(e.Data, e.Id); break;
            case "link" when e.Id == _id:
                if (e.On)
                {
                    _lastSound = Now;
                    (_trying, _waits) = (false, 0);
                    if (Settings.Get(AssistKeys.ToldLocal, false)) Settings.Set(AssistKeys.ToldLocal, false);
                    Set(VoiceState.Live);
                    while (_later.TryDequeue(out var x)) Say(x.Text, null);
                }
                else if (State == VoiceState.Connecting) Fail(T["assist.voice.fail.webrtc"], true, passing: true);
                else if (State == VoiceState.Live) { End(); Add(new("note", T["assist.voice.lost"])); }
                break;
            case "event" when e.Id == _id: _link?.OnPageEvent(e.Data); break;
        }
    }

    private void StartLink(string offer, int id)
    {
        var link = _link = _links(Choice == "api" ? "api" : "codex", _page.SendEvent);
        link.Received += ev => Post(() => { if (ReferenceEquals(link, _link)) OnLink(ev); });
        var cts = _linkCts = new();
        _ = Task.Run(async () =>
        {
            try
            {
                var answer = await link.StartAsync(offer, cts.Token).ConfigureAwait(false);
                Post(() => { if (id != _id) return; _meter?.Connected(); _page.Answer(id, answer); });
            }
            catch (VoiceUnavailableException e) { Post(() => { if (id == _id) Fail(e.Message, true, passing: e.Passing); }); }
            catch (OperationCanceledException) { }
            catch (Exception e) { CoreLog.Error("建立语音连接出错", e); Post(() => { if (id == _id) Fail(T["assist.voice.fail.webrtc"], true); }); }
        });
    }

    // ---------- 计时 ----------

    private void Tick()
    {
        // 由这台电脑监听时没有对话要结束；一段时间没人说话，再听到的话就不当作接着刚才说的
        if (!InSession)
        {
            // 软件自己说话时不算安静
            if (_awake && _speech is not null) _lastSound = Now;
            if (_awake && Now - _lastSound >= IdleLimit) { (_awake, _engaged) = (false, false); Rest(); }
            else if (_basic && _engaged && Now - _lastSound >= IdleLimit) _engaged = false;
            Probe();
            return;
        }
        var now = Now;
        // 刚才还连不上的，不让用户再等那么久
        if (State == VoiceState.Connecting) { if (now - _since > (_trying ? TryLimit : ConnectLimit)) Fail(T["assist.voice.fail.timeout"], true, passing: true); return; }
        // 叫过名字以后，周围一直有声音但没有一句是对它说的：重新待命
        if (NameOnly && _kind == Kind.Passive && _say.Empty && !_playing && _tracked.Count == 0 && now - _usedAt >= NoiseLimit) { _awake = false; End(); return; }
        if (_meter is { } m && !m.Tick()) { Fail(T.Format("assist.voice.fail.budget", T["assist.voice.over." + m.Over]), true); return; }

        // 转写比声音晚到。背景一直有声音时，也不能永远等下去
        if (!_say.Empty && !_holding)
        {
            bool released = _kind == Kind.Hold && now - _say.LastAt >= Utterance.Normal;
            if (released || _say.IsOver(now) && (!_speaking || now - _say.LastAt >= _say.Hold() + TimeSpan.FromSeconds(2))) Complete();
        }
        // 误把杂音当成插话：没有听到话就继续播放
        if (_barge is { } b && !_speaking && _say.Empty && now - b > TimeSpan.FromSeconds(1.5)) { _barge = null; Play(Audible); }

        if (_holding || _playing || !_say.Empty || _basic && (_speech is not null || _recognizing > 0)) return;
        if (_kind == Kind.Hold)
        {
            // 松开后没有声音上传，不用看周围有没有声音
            bool busy = _tracked.Count > 0;
            var quiet = now - (_lastPlay > _releasedAt ? _lastPlay : _releasedAt);
            if (quiet >= (busy || HoldMode ? IdleLimit : HoldLinger)) End();
        }
        else if (!_speaking && now - _lastSound >= IdleLimit) End();
        // 对方没有听出任何话，说明只是噪声：监听时不要一直占用连接
        else if (_kind == Kind.Passive && !_engaged && _speaking && _lastText.Length == 0 && now - _since >= TimeSpan.FromMinutes(1)) End();
    }

    private void Soon() { if (!_say.Empty) _soon.Change(_say.Hold(), Timeout.InfiniteTimeSpan); }

    private bool Audible => _kind != Kind.Passive || _engaged || _aloud;

    // ---------- 对方的消息 ----------

    private void OnLink(LinkEvent e)
    {
        switch (e.Kind)
        {
            case "user_delta" when e.Text.Length > 0: _say.Delta(e.Text, Now); _lastSound = Now; Talking(); break;
            case "user_done": _lastSound = Now; Final(e.Text); Soon(); break;
            case "reply_delta": Reply(e.Text); break;
            case "reply_done": if (!_replyOpen) Reply(e.Text); CloseReply(); break;
            case "delegate": Delegate(e.Text, e.Id); break;
            case "seconds": _meter?.Report(e.Seconds); break;
            case "error": CoreLog.Warn("语音服务报告错误：" + e.Text); if (Audible) Add(new("note", T.Format("assist.voice.error", e.Text))); break;
            case "closed": if (e.Seconds > 0) _meter?.Report(e.Seconds); End(); Add(new("note", T["assist.voice.lost"])); break;
        }
    }

    // 对方按说话的先后发来定稿和转交，但会晚到几秒，那时这句话往往已经执行了。
    // 归到原来那句话的，只作记录；真的再说一遍时，会有新的开口和片段。
    private static readonly TimeSpan LateLimit = TimeSpan.FromSeconds(30), LateNear = TimeSpan.FromSeconds(10);
    private const double Similar = 0.5, Same = 0.6;

    private void Forget() { _past.Clear(); _loose = null; }
    private bool Recent(Sentence s, TimeSpan within) => Now - s.DoneAt <= within;

    /// <summary>最像的一句，至少要有 least 这么像；一样像时是最早的，因为对方按先后发来。</summary>
    private static Sentence? Closest(IEnumerable<Sentence> from, string text, double least) =>
        from.Select(s => (Sentence: s, Like: Utterance.Alike(s.Text, text))).Where(x => x.Like >= least).OrderByDescending(x => x.Like).Select(x => x.Sentence).FirstOrDefault();

    /// <summary>一段话的定稿。</summary>
    private void Final(string text)
    {
        var waiting = _past.Where(s => s.Pending && Recent(s, LateLimit)).ToList();
        Sentence? old;
        if (_say.Empty)
            old = Closest(waiting, text, Similar)
                // 之后没有听到开口，或刚过去几秒、新的一句还没有任何文字：仍是原来那句
                ?? waiting.FirstOrDefault(s => !_say.Heard || Recent(s, LateNear))
                ?? (_say.Heard ? null : Closest(_past.Where(s => Recent(s, LateNear)), text, 0.9));
        else old = Closest(waiting, text, Math.Max(Similar, Utterance.Alike(_say.Text, text)));
        if (old is null) { _say.Done(text, Now); Talking(); }
        else Late(old, text);
    }

    private void Late(Sentence s, string text)
    {
        s.Pending = false;
        var whole = text.Trim().Length == 0 ? s.Text : Utterance.Whole(s, text);
        if (s.Used || Utterance.Plain(whole) == Utterance.Plain(s.Text)) { CoreLog.Info("迟到的定稿归到已经处理过的话 " + Redactor.Length(text)); return; }
        // 按片段没有当作要求，定稿不一样：按定稿再判断一次，仍是同一句
        lock (_lines) if (_shown.FindLastIndex(l => l.Who == "you" && l.Text == s.Text) is >= 0 and var i) _shown.RemoveAt(i);
        (s.Text, s.Open) = (whole, false);
        Judge(s);
    }

    /// <summary>对方认为这句话要由软件处理。text 可能是它改写过的，也可能是空的。</summary>
    private void Delegate(string text, string id)
    {
        var free = _past.Where(s => s.Delegation is null && Recent(s, LateLimit)).ToList();
        Sentence? old;
        if (!_say.Empty)
        {
            double mine = Utterance.Alike(_say.Text, text);
            old = Closest(free, text, Math.Max(Similar, mine));
            // 看不出是哪一句：还在说的话不会已经转交，所以是上一句的
            if (old is null && mine < Similar && _speaking) old = free.LastOrDefault(s => s.Submitted && Recent(s, LateNear));
            if (old is null) { _say.Delegation = id; return; }
        }
        else
        {
            old = Closest(free, text, Similar) ?? free.LastOrDefault(s => s.Open) ?? free.LastOrDefault(s => !_say.Heard || Recent(s, LateNear));
            // 同一句又转交一次。没有听到新的开口时，不会有新的指令
            if (old is null && !_say.Heard && _past.LastOrDefault() is { } last && Recent(last, LateLimit)
                && (text.Trim().Length == 0 || Utterance.Alike(last.Text, text) >= Same || last.Submitted && IntentRules.Classify(text, true) == Intent.Command)) old = last;
            if (old is null)
            {
                // 这句话的转写没有收到，用对方听到的内容
                if (text.Trim().Length > 0) { _say.Guess(text, id, Now); Talking(); }
                return;
            }
        }
        if (text.Trim().Length > 0 && Utterance.Alike(old.Text, text) < Similar) _loose = (text, id, Now);
        old.Delegation = id;
        if (old.Task > 0 && _tracked.ContainsKey(old.Task)) _tracked[old.Task] = id;
        if (!old.Open) return;
        old.Open = false;
        bool quiet = !Audible && IntentRules.Classify(old.Text, true) == Intent.Unsure;
        if (!quiet) Engage();
        Submit(old, shown: quiet || _kind != Kind.Passive, quiet);
    }

    /// <summary>确定是在和软件说话，之后的回答可以出声。</summary>
    private void Engage() { if (_engaged) return; _engaged = true; Play(true); }

    // ---------- 一句话说完 ----------

    private void Complete()
    {
        var s = _say.Take();
        _barge = null;
        RemoveTalking();
        if (Utterance.Plain(s.Text).Length == 0) { Play(Audible); return; }
        // 上一句是按转交的内容处理的，这是它晚到的转写
        if (!s.Heard && _past.LastOrDefault() is { Guess: true, Pending: true } p && Recent(p, LateNear) && Utterance.Alike(p.Text, s.Text) >= Same) { p.Pending = false; return; }
        if (s.Delegation is null && _loose is { } l && Now - l.At <= LateNear && Utterance.Alike(l.Text, s.Text) >= Same) s.Delegation = l.Id;
        _loose = null;
        _past.Add(s);
        if (_past.Count > 8) _past.RemoveAt(0);
        Judge(s);
    }

    /// <summary>判断一句话要做什么。迟到的定稿改变了文字时，会对同一句再判断一次。</summary>
    private void Judge(Sentence s)
    {
        var (text, started, last) = (s.Text, s.StartedAt, s.LastAt);
        s.DoneAt = Now;
        // 名字只是用来叫它的，不是要求的一部分，也不能写进记事本
        bool called = CallName.Called(text, Names, out var rest);
        if (!called && _named) (rest, called) = (CallName.Strip(text, Names, x => _engine.Direct.Match(x) is not null || IntentRules.Classify(x, true) == Intent.Command), true);
        if (called) text = rest;
        (_named, s.Order) = (false, text);
        bool stop = IntentRules.IsStop(text);
        // 扬声器里自己的话又被麦克风听到
        if (!stop && Utterance.Plain(text).Length >= 2 && started - _lastPlay < TimeSpan.FromMilliseconds(700) && (_playing || _lastPlay > started - TimeSpan.FromSeconds(1)) && Utterance.Plain(_recent).Contains(Utterance.Plain(text)))
        {
            CoreLog.Info("忽略扬声器的回声 " + Redactor.Length(text));
            s.Used = true;
            return;
        }
        _lastText = text;
        // 自己出声期间和刚读完时听到的话，可能是自己的声音，一律不能回答确认卡。“停止”照常有效
        var from = s.Heard ? started : started - TextDelay;
        bool own = _ownPage.Covers(from, last) || _ownSpeech.Covers(from, last);
        if (own && !stop && _engine.Core.VoiceConfirm is { Waiting: true })
        {
            CoreLog.Info("朗读时听到的回答不算确认");
            s.Used = true;
            if (ConfirmWords.IsAnswer(text)) Add(new("note", T["assist.voice.not_counted"]));
            Play(Audible);
            return;
        }
        switch (_engine.Core.VoiceConfirm?.Offer(new(text, from.ToLocalTime(), true, !own)) ?? VoiceOffer.NotForCard)
        {
            case VoiceOffer.Answered: s.Used = true; _usedAt = Now; Add(new("you", text, T["assist.voice.answered"])); return;
            case VoiceOffer.Unclear: s.Used = true; AskAgain(text); return;
        }
        if (_dictate is { } d) { (_dictate, s.Used) = (null, true); Add(new("you", text)); d.TrySetResult(text); return; }

        if (called)
        {
            WakeUp();
            if (Utterance.Plain(text).Length == 0) { s.Used = true; Engage(); Add(new("you", s.Text)); Here(); return; }
        }
        var intent = IntentRules.Classify(text, true);
        bool command = stop || intent == Intent.Command || _engine.Direct.Match(text) is not null;
        // 已经在对话中时，新的话是对正在做的事的补充
        bool more = _engaged && intent != Intent.Chatter && _engine.Tasks.Foreground is not null;
        // 说出了软件的名称，或按住按键说的，就是对软件说的
        // 由这台电脑识别时，没有语音服务替它判断和回答：用户自己打开的对话交给模型
        // 叫过名字以后连续说的话也是
        bool addressed = called && intent != Intent.Chatter || text.Contains("omnipilot", StringComparison.OrdinalIgnoreCase) || (_basic ? (_kind != Kind.Passive || NameOnly && _awake) && _engine.Router.Usable : _kind == Kind.Hold && intent == Intent.Unsure);
        if (command || more || intent != Intent.Chatter && (s.Delegation is not null || addressed))
        {
            // 对方认为是对软件说的，但规则没有把握：先由模型判断，判断完以前不出声
            bool quiet = !Audible && !command && !more && !addressed && intent == Intent.Unsure;
            if (!quiet) { Engage(); Play(!stop); }
            Submit(s, shown: quiet, quiet);
            return;
        }
        // 不是要求：不操作。监听时也不出声、不显示；对话中由对方直接回答
        s.Open = intent != Intent.Chatter;
        if (_kind != Kind.Passive || _engaged) Add(new("you", text));
        if (_basic && (_kind != Kind.Passive || called) && intent != Intent.Chatter) Hint();
        Play(Audible);
    }

    /// <summary>确认卡在等回答，但这句话不是明确的同意或取消：不执行，卡片留着。每张卡片只出声再问一次。</summary>
    private void AskAgain(string text)
    {
        if (!Audible) return; // 监听时旁人的谈话：卡片上会提示，不出声
        Add(new("you", text));
        var ask = T["assist.voice.ask_again"];
        Add(new("me", ask));
        if (_engine.Core.VoiceConfirm is not { Card: { Length: > 0 } card } || card == _askedCard) return;
        _askedCard = card;
        Tell(0, ask, null, true);
    }

    private void Submit(Sentence s, bool shown, bool quiet = false)
    {
        (s.Used, s.Submitted) = (true, true);
        _usedAt = Now;
        long cost = _meter?.TaskId ?? 0;
        var (id, text) = (s.Id, s.Order ?? s.Text);
        if (!shown) Add(new("you", text));
        _ = Task.Run(async () =>
        {
            var t = await _engine.Tasks.SubmitAsync(new(text) { Channel = InputChannel.Voice, UtteranceId = id, CostWith = cost }).ConfigureAwait(false);
            if (t is null) return;
            Post(() =>
            {
                s.Task = t.Id;
                var delegation = s.Delegation; // 可能在提交以后才收到
                if (quiet) _quiet[t.Id] = text;
                if (!_tracked.TryAdd(t.Id, delegation)) { _tracked[t.Id] = delegation ?? _tracked[t.Id]; Add(new("note", T["assist.voice.more"])); return; }
                _ = t.Completion.ContinueWith(_ => Post(() => Finished(t)), TaskScheduler.Default);
            });
        });
    }

    /// <summary>模型已经确定这句话是对软件说的：补上刚才没有显示的话，之后可以出声。</summary>
    private void Reveal(long id)
    {
        if (!_quiet.Remove(id, out var text)) return;
        if (InSession) Engage();
        Add(new("you", text));
    }

    private void OnTask(EngineTask t)
    {
        // 翻译、解题、检索窗口和任务清单自己的请求不朗读；模型从对话转到后台的任务要朗读
        if (t.Request.Standalone || t.Request.Background && !t.Delegated) return;
        var (q, ended, more) = (t.Question, t.Ended, t.More.Count);
        bool asking = q.Length > 0 && !ended;
        var options = asking && t.Options.Count > 0 ? string.Join(T.Language == "en" ? ", " : "、", t.Options.Select(o => o.Text)) : "";
        Post(() =>
        {
            bool fresh = !ended && !t.Delegated && (!_requests.TryGetValue(t.Id, out var seen) || more > seen);
            if (_requests.Count > 500) _requests.Clear();
            _requests[t.Id] = more;
            // 有新的要求，或刚读的问题已经回答：不再读原来的
            if (fresh || !ended && !asking && _speechTask == t.Id) Hush();
            if (asking)
            {
                if (!_asked.Add(t.Id + q)) return;
                if (_basic || NameOnly) (_engaged, _lastSound) = (true, Now); // 接下来说的是回答
                if (NameOnly && !_awake) { WakeUp(); if (!InSession) Rest(); }
                Reveal(t.Id);
                var text = options.Length > 0 ? $"{q} {options}" : q;
                if (_tracked.TryGetValue(t.Id, out var delegation)) { Add(new("me", options.Length > 0 ? $"{q}\n{options}" : q)); Tell(t.Id, text, delegation, true); }
                else Tell(t.Id, text, null, false);
            }
            // 从语音提出的要求由 Finished 处理，每个结果只说一次
            else if (ended && t.Request.UtteranceId.Length == 0 && _asked.Add("end " + t.Id)) Announce(t);
        });
    }

    /// <summary>不是从语音提出的要求结束了：给用户看的结果和没有完成的原因要读出来，单纯的操作不读。</summary>
    private void Announce(EngineTask t)
    {
        if (t.Status == TaskState.Completed && t.HasAnswer) Tell(t.Id, t.Answer, null, false);
        else if (t.AnswerOnly) Tell(t.Id, t.Answer, null, false, t.Note);
        else if (t.Status == TaskState.Unfinished && !t.Ignored) Tell(t.Id, T.Format("assist.voice.unfinished", t.Note.Length > 0 ? t.Note : T["assist.voice.not_done"]), null, false);
    }

    private void Finished(EngineTask t)
    {
        if (!_tracked.Remove(t.Id, out var delegation)) return;
        // 不是对软件说的话：不出声，不显示
        if (t.Ignored) { _quiet.Remove(t.Id); return; }
        Reveal(t.Id);
        if (t.Status == TaskState.Stopped) { Add(new("note", T["assist.voice.stopped"])); return; }
        bool ok = t.Status == TaskState.Completed;
        var answer = t.AnswerOnly ? t.Answer : ok ? t.Answer.Length > 0 ? t.Answer : T["assist.voice.done"] : t.Note.Length > 0 ? t.Note : T["assist.voice.not_done"];
        var steps = _engine.Core.History.Steps(t.Id);
        var ms = steps.Sum(s => s.MsAct + s.MsVerify);
        Add(new("me", t.AnswerOnly ? answer + "\n\n" + t.Note : answer, t.Direct && ok ? T.Format("assist.voice.direct", Math.Max(0.1, ms / 1000.0).ToString("0.0")) : ""));
        if (ok && !t.HasAnswer && (State != VoiceState.Live || _basic)) return; // 对话已经结束，单纯的操作只在浮标上显示
        Tell(t.Id, answer, delegation, true, t.AnswerOnly ? t.Note : "");
    }

    // ---------- 出声 ----------

    /// <summary>
    /// 正在对话时由对话说出来，否则由 Windows 朗读；不会为了朗读打开对话或改用 API。
    /// fromVoice：这个要求是从对话中提出的，对话中一直会回答，不受“用语音回答”影响。
    /// after：回答再长也要说完的最后一句。
    /// </summary>
    private void Tell(long task, string text, string? delegation, bool fromVoice, string after = "")
    {
        bool on = Settings.Get(AssistKeys.SpeakAnswers, true);
        if (_locked || _disposed || !on && !(fromVoice && State == VoiceState.Live && !_basic)) return;
        var s = Speakable(text, T["assist.voice.rest"]);
        if (after.Length > 0) s += (s.Length == 0 || char.IsPunctuation(s[^1]) ? "" : WindowsSpeaker.IsChinese(s) ? "。" : ".") + (T.Language == "en" ? " " : "") + after;
        if (s.Length == 0) return;
        if (State == VoiceState.Live && !_basic)
        {
            if (!Audible) { _aloud = true; Play(true); }
            Say(s, delegation);
        }
        else if (State == VoiceState.Connecting) _later.Enqueue((task, s));
        else Speak(task, s);
    }

    private void Say(string s, string? delegation)
    {
        if (State != VoiceState.Live || _link is not { } l) return;
        _recent = Tail(_recent + s);
        _lastSound = Now;
        _ = l.SayAsync(s, delegation, _linkCts.Token);
    }

    /// <summary>自己正在朗读，或刚刚读完，扬声器的声音还没有消失。</summary>
    private bool HearingItself => _speech is not null || Now - _speechEnded < TimeSpan.FromSeconds(1);

    private void Speak(long task, string text)
    {
        if (_locked || _disposed) return;
        if (_speech is not null) { _speeches.Enqueue((task, text)); return; }
        var cts = _speech = new();
        _speechTask = task;
        _ownSpeech.Begin(Now);
        _read = Tail(_read + text);
        Report();
        _ = Task.Run(async () =>
        {
            SpeakEnd end;
            try { end = await _speaker.SpeakAsync(text, cts.Token).ConfigureAwait(false); }
            catch (Exception e) { CoreLog.Error("朗读出错", e); end = SpeakEnd.NoDevice; }
            Post(() => Spoken(cts, end, text));
        });
    }

    private void Spoken(CancellationTokenSource cts, SpeakEnd end, string text)
    {
        if (_speech != cts) return; // 已经被停止
        cts.Dispose();
        _ownSpeech.End(Now, false);
        (_speech, _speechTask, _speechEnded) = (null, 0, Now);
        if (State == VoiceState.Standby && !_basic) Capture(false, true); // 刚才录到的是自己的声音，不能带进下一次对话
        if (_basic && InSession || _awake) _lastSound = Now;
        // 不能朗读时只说明一次，文字一直都有
        if (end is SpeakEnd.NoVoice or SpeakEnd.NoDevice)
        {
            _speeches.Clear();
            if (!Settings.Get(AssistKeys.ToldNoSound, false))
            {
                Settings.Set(AssistKeys.ToldNoSound, true);
                _engine.Core.Notifier.Show(new(NoticeKind.Info, T["assist.voice.no_sound"], T[end == SpeakEnd.NoDevice ? "assist.voice.no_device" : WindowsSpeaker.IsChinese(text) ? "assist.voice.no_chinese" : "assist.voice.no_english"], [], []));
            }
        }
        else if (Settings.Get(AssistKeys.ToldNoSound, false)) Settings.Set(AssistKeys.ToldNoSound, false);
        if (_speeches.TryDequeue(out var next)) Speak(next.Task, next.Text);
        else Report();
    }

    /// <summary>马上安静，还没有读的也不读了。</summary>
    private void Hush()
    {
        _speeches.Clear();
        _later.Clear();
        if (_speech is not { } s) return;
        _ownSpeech.End(Now, true);
        (_speech, _speechTask, _speechEnded) = (null, 0, Now);
        s.Cancel();
        if (State == VoiceState.Standby && !_basic) Capture(false, true);
        Report();
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\bhttps?://[^\s，。；、（）()<>]+")] private static partial System.Text.RegularExpressions.Regex Urls();
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=[\p{L}\p{N}])[ \t]*\n+")] private static partial System.Text.RegularExpressions.Regex LineEnds();

    /// <summary>去掉 Markdown 符号、网址和代码。太长的只说开头，rest 说明全文在哪里。</summary>
    internal static string Speakable(string text, string rest = "")
    {
        var s = Urls().Replace(MarkdownText.ToPlain(text, true), "").Trim();
        // 标题和列表的每一行读成一句，中间有停顿
        s = LineEnds().Replace(s, WindowsSpeaker.IsChinese(s) ? "。" : ". ").Replace('\n', ' ');
        if (s.Length == 0) return text.Trim().Length > 0 ? rest : "";
        if (s.Length <= 300) return s;
        int cut = s.LastIndexOfAny(['。', '！', '？', '.', '!', '?'], 299);
        return s[..(cut > 80 ? cut + 1 : 300)] + rest;
    }

    // ---------- 显示的文字 ----------

    private static string Tail(string s) => s.Length > 1500 ? s[^1500..] : s;

    private void Add(VoiceLine line)
    {
        CloseReply();
        lock (_lines) { _shown.Add(line); if (_shown.Count > 200) _shown.RemoveAt(0); }
        Changed?.Invoke();
    }

    private void Talking()
    {
        if (!Audible) return; // 监听时，还不确定是不是对软件说的话，不显示
        lock (_lines)
        {
            var line = new VoiceLine("talking", _say.Text, _engine.Tasks.Foreground is null ? "" : T["assist.voice.wait"]);
            if (_shown.Count > 0 && _shown[^1].Who == "talking") _shown[^1] = line; else _shown.Add(line);
        }
        _replyOpen = false;
        Changed?.Invoke();
    }

    private void RemoveTalking() { lock (_lines) _shown.RemoveAll(l => l.Who == "talking"); }

    private void Reply(string text)
    {
        if (text.Length == 0) return;
        _recent = Tail(_recent + text);
        if (!Audible) return;
        lock (_lines)
        {
            if (_replyOpen && _shown.Count > 0 && _shown[^1].Who == "me") _shown[^1] = _shown[^1] with { Text = _shown[^1].Text + text };
            else _shown.Add(new("me", text));
        }
        _replyOpen = true;
        Changed?.Invoke();
    }

    private void CloseReply() => _replyOpen = false;

    private void Cut()
    {
        lock (_lines) if (_shown.FindLastIndex(l => l.Who == "me") is >= 0 and var i && i >= _shown.Count - 2) _shown[i] = _shown[i] with { Who = "cut" };
        CloseReply();
        Changed?.Invoke();
    }

    private void Silence() { Play(false); Cut(); }

    public void Dispose()
    {
        _engine.Core.Stop.Stopped -= OnStopped;
        _engine.Core.Settings.Changed -= OnSetting;
        _engine.Tasks.Changed -= OnTask;
        _engine.Router.Changed -= OnRouter;
        SystemEvents.SessionSwitch -= OnSession;
        _timer.Dispose();
        _soon.Dispose();
        Post(() => { _disposed = true; Hush(); Problem = null; End(); });
        Settled().Wait(2000);
        _queue.Writer.TryComplete();
        _speaker.Dispose();
        _local?.Dispose();
        _engine.Core.Floater?.SetLocalVoice(LocalVoice.None);
        _engine.Core.Sensing.SetHearing(false, false);
        _page.Dispose();
    }
}

/// <summary>API 语音的费用：每次预留 60 秒，快用完时先记下已用部分再预留；超过上限就结束对话。</summary>
internal sealed class VoiceMeter
{
    private const double Slice = 60;
    private readonly EngineServices _engine;
    private readonly TimeProvider _time;
    private readonly long _task;
    private Budget.Reservation? _hold;
    private DateTimeOffset? _start;
    private double _reported, _paid;

    public string Over { get; private set; } = "";
    public long TaskId => _task;

    private VoiceMeter(EngineServices engine, TimeProvider time, long task, Budget.Reservation hold) => (_engine, _time, _task, _hold) = (engine, time, task, hold);

    /// <summary>超过上限时返回 null，不建立连接。</summary>
    public static VoiceMeter? TryStart(EngineServices engine, string title, TimeProvider time, out string over)
    {
        long task = engine.Core.History.BeginTask(title, "voice", SourceIds.OpenAi);
        engine.Budget.Live = task;
        if (engine.Budget.TryReserve(task, Slice * ApiVoiceLink.UsdPerSecond, out over) is { } r) return new(engine, time, task, r);
        engine.Budget.Live = 0;
        engine.Core.History.EndTask(task, TaskState.Unfinished, engine.Core.Text.Format("assist.voice.fail.budget", engine.Core.Text["assist.voice.over." + over]));
        return null;
    }

    /// <summary>从对方接受连接时开始计费。</summary>
    public void Connected() => _start ??= _time.GetUtcNow();
    /// <summary>对方报告的累计秒数。</summary>
    public void Report(double seconds) => _reported = Math.Max(_reported, seconds);

    private double Used => _start is { } s ? Math.Max(_reported, (_time.GetUtcNow() - s).TotalSeconds) : 0;

    private void Pay(double until)
    {
        double part = Math.Max(0, until - _paid);
        _paid += part;
        _hold?.Commit(SourceIds.OpenAi, ApiVoiceLink.Model, 0, 0, 0, part * ApiVoiceLink.UsdPerSecond);
        _hold = null;
    }

    /// <summary>返回 false 表示到达上限。</summary>
    public bool Tick()
    {
        if (_start is null || Used - _paid < Slice - 5) return true;
        Pay(Used);
        _hold = _engine.Budget.TryReserve(_task, Slice * ApiVoiceLink.UsdPerSecond, out var over);
        Over = over;
        return _hold is not null;
    }

    public void Stop()
    {
        if (_engine.Budget.Live == _task) _engine.Budget.Live = 0;
        var used = Used;
        if (_start is null) { _hold?.Dispose(); _hold = null; }
        else if (_hold is not null) Pay(Math.Max(ApiVoiceLink.MinSeconds, used));
        _engine.Core.History.EndTask(_task, _start is null ? TaskState.Unfinished : TaskState.Completed, _engine.Core.Text.Format("assist.voice.length", (int)Math.Ceiling(used)));
    }
}
