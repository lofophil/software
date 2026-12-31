using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;

namespace OmniPilot.Assist.Voice;

/// <summary>
/// 没有语音服务可用时（没有安装或登录 Codex、连接被拒绝、没有密钥、到了费用上限），改由这台电脑识别。
/// 声音不离开电脑，不产生费用；听到的话和其他来源走同样的判断、确认和执行。
/// </summary>
public sealed partial class VoiceController
{
    /// <summary>Source 的值：由这台电脑识别。</summary>
    public const string LocalSource = "local";
    /// <summary>词表里的话有这么大的把握，才能同意确认卡。</summary>
    private const double SureAnswer = 0.8;
    private static readonly string[] StopWords = ["停", "停下", "停止", "停下来", "停止操作", "stop", "stop it"];

    private readonly ILocalRecognizer? _local;
    private bool _basic, _codexReady, _started;
    /// <summary>已经处理过的来源选择，用来分辨是不是在设置中改的。</summary>
    private string _applied = "";
    private int _recognizing;
    /// <summary>这句话开始的时间。</summary>
    private DateTimeOffset _heardAt, _hinted = DateTimeOffset.MinValue;
    /// <summary>最近朗读的内容。</summary>
    private string _read = "";

    /// <summary>现在由这台电脑识别语音，只能做基本操作。只是在等用户叫名字时不算，见 Waiting。</summary>
    public bool Basic => _basic && !Waiting;
    /// <summary>不能用语音服务的原因。不为空时改由这台电脑识别，用户仍然可以选择其他方式。</summary>
    public VoiceProblem? Limited { get; private set; }

    private bool CanBeLocal => _local is { Available: true };

    /// <summary>已经知道不能用 Codex，不用再连接一次。断网等会自己恢复的情况不算。</summary>
    private SourceHealth? CodexDown => Choice == "codex" && _engine.Router.Health(SourceIds.Codex) is { Ready: false, Problem: FailKind.NotFound or FailKind.LoginExpired or FailKind.Incompatible or FailKind.Crashed } h ? h : null;

    /// <summary>已经知道不能用 Codex，这台电脑可以识别语音：没有打开监听时，基本操作也可以用语音做。</summary>
    public bool LocalReady => CanBeLocal && (Limited is not null || CodexDown is not null) && Problem is null or { Basic: true };

    /// <summary>现在是不是应该由这台电脑识别。</summary>
    private bool UseLocal()
    {
        if (!CanBeLocal || Choice == "text") return false;
        if (Limited is null && CodexDown is { } h) Limit(h.Message.Length > 0 ? h.Message : T["assist.voice.fail.codex"]);
        return Limited is not null;
    }

    // ---------- 断网、超时以后再连接 ----------

    /// <summary>第一次过这么久再检查；一直不行时间隔加倍，最长一小时。</summary>
    internal static readonly TimeSpan TryAgain = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TryLimit = TimeSpan.FromSeconds(8);
    /// <summary>_passing：Limited 的原因会自己恢复；_trying：刚才还连不上，这次只等 TryLimit；_opened：对话是用户刚打开的。</summary>
    private bool _passing, _trying, _probing, _opened;
    private int _waits;
    private DateTimeOffset _againAt, _keptFrom;

    /// <summary>不再用本机识别，下一次连接语音服务。</summary>
    private void Again()
    {
        CoreLog.Info("语音服务刚才连不上，再连接一次");
        (Limited, _passing, _trying) = (null, false, true);
    }

    /// <summary>过了一段时间：没有人说话时在后台看看能不能用了，能用才改回去，用户不用等。</summary>
    private void Probe()
    {
        if (!_passing || _probing || Limited is null || Now < _againAt || _speaking || _recognizing > 0 || _locked) return;
        if (Choice == "api") { Again(); Rest(); return; }
        _probing = true;
        _ = Task.Run(async () =>
        {
            bool ready = false;
            try { ready = (await _engine.Router.CheckAsync(SourceIds.Codex, CancellationToken.None).ConfigureAwait(false)).Ready; }
            catch (Exception e) { CoreLog.Error("再次检查 Codex 出错", e); }
            Post(() =>
            {
                _probing = false;
                if (_disposed || !_passing || Limited is null) return;
                if (CodexDown is { } h) Limit(h.Message.Length > 0 ? h.Message : T["assist.voice.fail.codex"]); // 已经退出登录等，不再自动连接
                else if (!ready || InSession || _speaking || _recognizing > 0) Later();
                else { Again(); Rest(); }
            });
        });
    }

    private void Later() => _againAt = Now + TimeSpan.FromMinutes(Math.Min(60, TryAgain.TotalMinutes * (1 << Math.Min(_waits++, 4))));

    private void Limit(string reason, bool passing = false)
    {
        Limited = new(reason, true, Basic: true);
        (_passing, _trying) = (passing, false);
        if (passing) Later();
        CoreLog.Info("语音改由这台电脑识别：" + reason);
        // 每次启动都说一遍没有用；语音服务能用以后，再出现时重新说明
        if (Settings.Get(AssistKeys.ToldLocal, false)) return;
        Settings.Set(AssistKeys.ToldLocal, true);
        Blocked?.Invoke(Limited);
    }

    /// <summary>来源的状态有变化：Codex 装好或登录后改回语音服务，不能用时改由这台电脑识别。</summary>
    private void OnRouter() => Post(() =>
    {
        bool ready = _engine.Router.Health(SourceIds.Codex) is { Ready: true }, recovered = ready && !_codexReady;
        _codexReady = ready;
        if (_disposed || Choice != "codex") return;
        bool changed = false;
        if (recovered)
        {
            changed = Limited is not null || Problem is { CanChoose: true };
            (Limited, _passing) = (null, false);
            if (Problem is { CanChoose: true }) Problem = null;
        }
        if (InSession || _locked || !_started) return;
        if (changed || Listening && Problem is null && (Asleep || UseLocal()) != _basic) Rest();
    });

    /// <summary>接上本机识别。whole：按住说话时，松开才算说完。</summary>
    private void Local(bool on, bool whole = false)
    {
        if (on || _basic) _page.Local(on, whole);
        if (!on) { _early?.Stop(); _early = null; }
        else if (!_basic) _local?.Warm();
        _basic = on;
    }

    /// <summary>用户自己打开的对话，由这台电脑听。</summary>
    private void StartLocal()
    {
        Source = LocalSource;
        _say.Reset();
        _since = _lastSound = _heardAt = Now;
        // 连接时说的话留下来了，实际说的时间更早，不能回答之后才出现的确认卡
        if (_keptFrom != default) (_heardAt, _keptFrom) = (_keptFrom, default);
        Forget();
        (_barge, _recent, _replyOpen) = (null, "", false);
        _page.Standby(false);
        Local(true, _kind == Kind.Hold);
        Capture(_kind == Kind.Hold ? _holding : !_muted);
        Set(VoiceState.Live);
    }

    private LocalVoice LocalState => !_basic || !_mic ? LocalVoice.None : Waiting ? LocalVoice.Named : _speaking && _capturing || _holding || _recognizing > 0 ? LocalVoice.Hearing : LocalVoice.Ready;

    // ---------- 只有叫名字才响应 ----------

    /// <summary>听写的话以名字开头时，至少有这么大的把握才算叫了它。名字后面停顿过的，不容易是别的词，可以低一些。</summary>
    internal const double SureName = 0.6, SurePaused = 0.25;

    /// <summary>
    /// 本机听到的话是不是在叫它。名字后面是听写的话时，要有停顿（“小言，明天会下雨吗”），或者后面明显是要求（“小言帮我写一封信”）；
    /// 否则可能只是同音的词，例如“消炎药放在哪里”。
    /// </summary>
    internal static bool IsCall(LocalText r, IReadOnlyList<string> names, out string rest) =>
        CallName.Called(r.Text.Trim(), names, out rest) && (r.Listed || r.Name >= (r.Paused ? SurePaused : SureName) && (r.Paused || Utterance.Plain(rest).Length == 0 || CallName.IsAsking(rest) || IntentRules.Classify(rest, true) == Intent.Command));

    /// <summary>叫过名字以后，这么久没有一句是对它说的，就算周围一直有声音也重新待命。</summary>
    private static readonly TimeSpan NoiseLimit = TimeSpan.FromMinutes(2);
    /// <summary>_awake：叫过名字，可以连续说；_named：这段声音里有名字，已经由本机听出来；_replay：连接后把刚才那句话交给语音服务。</summary>
    private bool _awake, _named, _replay;
    private DateTimeOffset _usedAt;

    private IReadOnlyList<string> Names => AssistServices.Names(Settings);
    /// <summary>没有名字时不能打开，否则怎么说都不响应。</summary>
    private bool NameOnly => Settings.Get(AssistKeys.NameOnly, false) && Names.Count > 0;
    private bool Asleep => NameOnly && !_awake && !InSession;
    /// <summary>要听名字，这台电脑又没有语音识别：不能为了听名字而上传，所以不监听。</summary>
    public bool NameBlocked => Asleep && !CanBeLocal;
    /// <summary>正在等用户叫名字。</summary>
    public bool Waiting => _basic && Asleep;

    /// <summary>正在识别听到的话，测试使用。</summary>
    internal bool Recognizing => _recognizing > 0;

    private void WakeUp()
    {
        if (!NameOnly) return;
        if (!_awake) CoreLog.Info("听到名字，开始响应");
        (_awake, _engaged, _lastSound, _usedAt) = (true, true, Now, Now);
    }

    /// <summary>只叫了名字：告诉用户可以说了。</summary>
    private void Here()
    {
        Add(new("me", T["assist.voice.called"]));
        _engine.Core.Floater?.ShowHint(T["assist.voice.called"], NameOnly ? T["assist.voice.called_text"] : "");
    }

    /// <summary>等用户叫名字时听到的一句话。返回 false 表示不用再处理。</summary>
    private bool Answers(LocalText r, bool own, bool stop, ref string text)
    {
        // 要确认的事在等回答，或软件正在操作时说“停止”：不用叫名字
        bool answer = _engine.Core.VoiceConfirm is { Waiting: true } && ConfirmWords.Classify(text, null) != ConfirmReply.Unclear;
        if (!IsCall(r, Names, out var rest) || own)
        {
            if (answer || stop && _engine.Tasks.Active.Count > 0) return true;
            CoreLog.Info("没有叫名字，不处理 " + Redactor.Length(text));
            return false;
        }
        WakeUp();
        // 要由语音服务回答的话：连接后把这一段声音交给它，只处理一次
        if (Utterance.Plain(rest).Length > 0 && !IntentRules.IsStop(rest) && _engine.Direct.Match(rest) is null && _engine.Core.VoiceConfirm is not { Waiting: true } && !UseLocal())
        {
            (_kind, _replay) = (Kind.Passive, true);
            Connect();
            return false;
        }
        text = rest.Length > 0 ? rest : text;
        return true;
    }

    // ---------- 先识别，再确定说完 ----------

    /// <summary>页面在安静约 0.2 秒时先交出的一句。之后又开口就作废；一直安静，结果就是这一句的。</summary>
    private sealed class Early(string take, IReadOnlyList<string> words, DateTimeOffset from)
    {
        public readonly CancellationTokenSource Cts = new();
        public string Take => take;
        public IReadOnlyList<string> Words => words;
        public DateTimeOffset From => from;
        public Task<LocalText> Result = Task.FromResult(LocalText.Nothing);
        public LocalText? Text;
        /// <summary>Paused：安静了约 0.32 秒；Done：已经执行，不能再执行一次。</summary>
        public bool Paused, Done;
        public void Stop() => Cts.Cancel();
    }
    private Early? _early;

    private List<string> Words()
    {
        var words = StopWords.ToList();
        if (_engine.Core.VoiceConfirm is { Waiting: true }) words.AddRange(ConfirmWords.Spoken);
        if (_engine.Tasks.Foreground is { Question.Length: > 0 } t) words.AddRange(t.Options.Select(o => o.Text));
        return words;
    }

    private void OnEarly(string take)
    {
        if (!_basic || _locked || _kind == Kind.Hold || _local is not { } ear) return;
        _early?.Stop();
        var e = _early = new(take, Words(), _heardAt);
        e.Result = Task.Run(async () =>
        {
            try { return await ear.HearAsync(take, e.Words, e.Cts.Token).ConfigureAwait(false); }
            catch (Exception x) { CoreLog.Error("本机语音识别出错", x); return LocalText.Nothing; }
        });
        _ = e.Result.ContinueWith(r => Post(() => { e.Text = r.Result; Quicken(e); }), TaskScheduler.Default);
    }

    /// <summary>
    /// 听到的是词表里一句完整的、没有危险的操作（打开、音量、滚动、移动鼠标），不用等到确定说完就执行。
    /// 其他的话，特别是确认、删除、发送、关机，和以前一样等。
    /// </summary>
    private void Quicken(Early e)
    {
        if (e != _early || e.Done || !e.Paused || e.Text is not { Listed: true, Confidence: >= SureAnswer } r || !_basic || _locked) return;
        if (_dictate is not null || _engine.Core.VoiceConfirm is { Waiting: true } || _engine.Tasks.Foreground is not null) return;
        var text = CallName.Called(r.Text, Names, out var rest) ? rest : r.Text;
        if (!Utterance.EndsLikeCommand(text) || !Harmless(text)) return;
        e.Done = true;
        _page.Cut(); // 接着说的话是新的一句，不带上这一句
        OnHeard(r, e.From, Now);
    }

    /// <summary>固定操作，执行后可以很容易改回来，也不需要确认。</summary>
    private bool Harmless(string text)
    {
        if (CallName.Called(text, Names, out var rest)) text = rest;
        return _engine.Direct.Match(text) is { Options.Count: 0, Steps.Count: > 0 } plan
            && plan.Steps.All(s => s.Tool is "open_app" or "open_file" or "volume" || s.Tool == "act" && System.Text.Json.JsonSerializer.SerializeToElement(s.Args).GetProperty("actions").EnumerateArray().All(a => a.GetProperty("type").GetString() is "scroll" or "move"));
    }

    /// <summary>确定说完了，后面只有安静：用先识别的结果。这期间出现了确认卡等，词表不同时再识别一次。</summary>
    private void OnSame()
    {
        if (_early is not { } e) return;
        _early = null;
        if (e.Done || !_basic || _locked) return;
        OnTake(e.Take, e);
    }

    // ---------- 一句话 ----------

    private void OnTake(string take, Early? early = null)
    {
        if (!_basic || _locked || _local is not { } ear) return;
        _early = null;
        var (id, from, to) = (_id, early?.From ?? _heardAt, Now);
        var words = Words();
        _recognizing++;
        Report();
        _ = Task.Run(async () =>
        {
            var r = LocalText.Nothing;
            try { r = await (early is not null && words.SequenceEqual(early.Words) ? early.Result : ear.HearAsync(take, words, CancellationToken.None)).ConfigureAwait(false); }
            catch (Exception e) { CoreLog.Error("本机语音识别出错", e); }
            Post(() =>
            {
                _recognizing--;
                if (id == _id && _basic && !_locked) OnHeard(r, from, to);
                Report();
            });
        });
    }

    private void OnHeard(LocalText r, DateTimeOffset from, DateTimeOffset to)
    {
        var text = r.Text.Trim();
        bool ours = _ownSpeech.Covers(from, to), waited = Waiting;
        if (waited && (Utterance.Plain(text).Length == 0 || !Answers(r, ours, IntentRules.IsStop(text), ref text))) return;
        Judged(r, text, from, to, ours);
        // 叫过名字：接下来按平常的方式听
        if (waited && !InSession) Rest();
    }

    private void Judged(LocalText r, string text, DateTimeOffset from, DateTimeOffset to, bool own)
    {
        var reply = _engine.Core.VoiceConfirm is { Waiting: true } ? ConfirmWords.Classify(text, null) : ConfirmReply.Unclear;
        bool stop = IntentRules.IsStop(text), answer = reply != ConfirmReply.Unclear;
        bool whole = _kind == Kind.Hold;
        if (Utterance.Plain(text).Length == 0) { if (whole && !own) Hint(); }
        // 听写和把握不大的“确认”可能听错，不能算同意；“取消”和“停止”照常
        else if (reply == ConfirmReply.Yes && !stop && r is not { Listed: true, Confidence: >= SureAnswer }) Add(new("note", T["assist.voice.local.again"]));
        // 朗读时和刚读完时，听写到的和刚读过的话是自己的声音；清楚地说出词表里别的话，是用户在插话。对确认卡的回答在 Complete 中说明为什么不算
        else if (own && !stop && !answer && (!r.Listed || Utterance.Plain(_read).Contains(Utterance.Plain(text)))) CoreLog.Info("朗读时听到的话不处理 " + Redactor.Length(text));
        else
        {
            _lastSound = Now;
            _say.Reset();
            _say.Begin(from);
            _say.Done(text, to);
            Complete();
        }
        // 一次按住只说一句，说完就回到原来的状态
        if (whole && !_holding && InSession && _kind == Kind.Hold) End();
    }

    /// <summary>用户自己打开语音说的话没有听懂，或需要模型才能回答：说明现在能做什么。</summary>
    private void Hint()
    {
        var text = T[_engine.Router.Usable ? "assist.voice.local.again" : "assist.voice.local.basic"];
        Add(new("note", text));
        if (_kind != Kind.Hold && Now - _hinted < IdleLimit) return; // 连续对话中可能是旁人在说话，不反复打扰
        _hinted = Now;
        Tell(0, text, null, true);
    }
}
