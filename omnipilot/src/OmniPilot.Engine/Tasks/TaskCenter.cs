using System.Collections.Concurrent;
using System.Text.Json;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Direct;
using OmniPilot.Engine.Quota;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Engine.Tasks;

/// <summary>
/// 任务循环。先匹配固定操作，再判断是不是命令，最后交给模型；切换来源只发生在两个动作之间。
/// </summary>
public sealed class TaskCenter : IDisposable
{
    private static readonly TimeSpan KeepConversation = TimeSpan.FromMinutes(5), KeepQuestion = TimeSpan.FromMinutes(10);

    /// <summary>历史中“改用另一个来源”的记录：Target 是新的来源，ArgsRedacted 是原来的。它不是操作。</summary>
    public const string SourceStep = "source";
    private enum End { None, Finished, NotFinished, Asked, Suspicious, Stuck, Switch, Ignored }

    private readonly CoreServices _core;
    private readonly SourceRouter _router;
    private readonly DirectRules _direct;
    private readonly TimeProvider _time;
    private readonly IReadOnlyList<TimeSpan> _delays;
    private readonly object _lock = new();
    private readonly List<EngineTask> _tasks = [];
    private readonly ConcurrentDictionary<string, EngineTask?> _utterances = new();
    /// <summary>不需要桌面的测试关闭它，避免读取这台电脑上真实的窗口。</summary>
    internal bool ObserveOnHandoff { get; set; } = true;
    internal Budget? Budget { get; init; }
    private string _conversation = "";
    private DateTimeOffset _conversationUsed;

    public TaskCenter(CoreServices core, SourceRouter router, DirectRules direct, TimeProvider time, IReadOnlyList<TimeSpan>? retryDelays = null)
    {
        (_core, _router, _direct, _time) = (core, router, direct, time);
        _delays = retryDelays ?? [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];
        core.Stop.Stopped += OnStopped;
    }

    /// <summary>任务有变化。可能在任意线程触发，回答生成时会很频繁。</summary>
    public event Action<EngineTask>? Changed;
    /// <summary>这次运行中的任务，从旧到新，最多 100 个。</summary>
    public IReadOnlyList<EngineTask> Recent { get { lock (_lock) return [.. _tasks]; } }
    public IReadOnlyList<EngineTask> Active { get { lock (_lock) return [.. _tasks.Where(t => !t.Ended)]; } }
    /// <summary>当前对话中正在进行的任务。新的输入会作为它的补充要求；已经要求停止的任务不算。</summary>
    public EngineTask? Foreground { get { lock (_lock) return _tasks.LastOrDefault(t => !t.Ended && !t.Stopping && !t.Background && !t.Direct && !t.Request.Standalone); } }

    private string T(string key, params object?[] a) => _core.Text.Format("engine." + key, a);
    private void Raise(EngineTask t) => Changed?.Invoke(t);

    private void Set(EngineTask t, TaskState s, string note = "", bool waiting = false)
    {
        t.Enter(s, note, waiting);
        _core.History.SetStatus(t.Id, s);
        Raise(t);
    }

    // ---------- 提交 ----------

    /// <summary>
    /// 处理一次输入。返回 null 表示不需要处理（和电脑无关的话、没说完的话或“停止”）；
    /// 正在进行任务时，新的输入作为补充要求，返回原来的任务。语音中不能确定是不是对软件说的话，先判断再补充。
    /// </summary>
    public Task<EngineTask?> SubmitAsync(UserRequest q) => Task.Run(() => Submit(q));

    /// <summary>执行用户在输入条中选中的一条建议；plan 必须来自 DirectRules.Suggest。</summary>
    public Task<EngineTask> RunDirectAsync(DirectPlan plan) => Task.Run(() => StartDirect(new(plan.Title), plan));

    private async Task<EngineTask?> Submit(UserRequest q)
    {
        if (!q.UtteranceDone || q.Text.Trim().Length == 0 && q.Images.Count == 0) return null;
        if (q.UtteranceId.Length > 0 && !_utterances.TryAdd(q.UtteranceId, null)) return _utterances[q.UtteranceId];
        var t = await RouteAsync(q).ConfigureAwait(false);
        if (q.UtteranceId.Length > 0) _utterances[q.UtteranceId] = t;
        return t;
    }

    private async Task<EngineTask?> RouteAsync(UserRequest q)
    {
        bool plain = !q.Standalone && !q.Background && q.ContinueOf == 0 && q.Conversation is null;
        if (plain && IntentRules.IsStop(q.Text)) { _core.Stop.Stop(StopReason.StopButton); return null; }
        if (plain && !q.ModelOnly && q.Images.Count == 0 && _direct.Match(q.Text) is { } plan) return StartDirect(q, plan);

        var intent = q.Standalone || q.ContinueOf > 0 ? Intent.Command : IntentRules.Classify(q.Text, q.Channel == InputChannel.Voice);
        // 不是对软件说的话：不调用模型，也不记录
        if (q.Channel == InputChannel.Voice && intent == Intent.Chatter) return null;
        if (q.Channel == InputChannel.Text && intent == Intent.Chatter) intent = Intent.Question;

        if (plain && Foreground is { } running)
        {
            var kind = intent == Intent.Unsure ? running.Intent : intent;
            // 麦克风也会听到旁人说话。不能确定是对软件说的，就先判断，判断完之前不影响正在做的事
            if (q.Channel == InputChannel.Voice && intent != Intent.Command && !Addressed(running, q.Text))
            {
                if (await JudgeAsync(running, q.Text).ConfigureAwait(false) is not { } heard) return null;
                kind = heard == Intent.Question ? heard : running.Intent;
            }
            if (!running.Ended && !running.Stopping)
            {
                if (intent == Intent.Command) (running.Intent, running.CommandConfirmed) = (Intent.Command, true);
                Supplement(running, new(q.Text) { Images = q.Images }, kind, q.Channel);
                return running;
            }
            // 判断期间任务已经结束：按新的要求处理
        }
        // 没有模型就判断不了是不是对软件说的。监听会听到旁人的每一句话，不能每次都建立任务和提示
        if (plain && q.Channel == InputChannel.Voice && intent != Intent.Command && !Named(q.Text) && !_router.Usable)
        {
            CoreLog.Info($"没有可用的模型，没有处理听到的一句话 {Redactor.Length(q.Text)}");
            return null;
        }
        var tier = q.Tier ?? (q.Standalone ? ModelTier.Fast : IntentRules.TierFor(q.Text));
        bool background = q.Background || !q.Standalone && q.Tier is null && tier == ModelTier.Strong;
        var t = Begin(q, false, tier, background, intent);
        _ = Task.Run(() => RunAsync(t));
        return t;
    }

    private static string Bare(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static bool Named(string text) => Bare(text).Contains("omnipilot");

    /// <summary>说出了软件的名称，或正好是软件刚才问的选项之一。</summary>
    private static bool Addressed(EngineTask t, string text)
    {
        var said = Bare(text);
        return Named(text) || t.Question.Length > 0 && t.Options.Any(o => Bare(o.Text) == said);
    }

    private static readonly TimeSpan JudgeLimit = TimeSpan.FromSeconds(15);

    /// <summary>
    /// 做事途中听到一句话，用单独的会话判断它是不是对软件说的，不打扰正在进行的回复。
    /// 返回 Command 表示补充要求，Question 表示提问；null 表示不是，或判断不了，这时不处理。
    /// </summary>
    private async Task<Intent?> JudgeAsync(EngineTask t, string text)
    {
        var active = _router.State.Active;
        string why = "没有可用的来源";
        if (active.Length > 0)
        {
            var source = _router.Get(active);
            var session = "judge-" + Guid.NewGuid().ToString("N")[..8];
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(t.Cts.Token);
            cts.CancelAfter(JudgeLimit);
            try
            {
                var said = new System.Text.StringBuilder();
                TurnFailed? failed = null;
                var r = new ModelRequest
                {
                    TaskId = t.Id, Session = session, Tier = ModelTier.Fast, Instructions = Prompts.Judge, Tools = [],
                    Input = new(Prompts.Heard(t.Text, t.More, t.Question, text)), Invoke = (_, _) => Task.FromResult(ToolResult.Fail(ResultCode.UnknownTool, "没有这个工具")),
                };
                await foreach (var e in source.RunAsync(r, cts.Token).ConfigureAwait(false))
                    switch (e)
                    {
                        case TextDelta d: said.Append(d.Text); break;
                        case UsageReported { Recorded: false } u:
                            _core.History.AddUsage(new(t.Id, source.Id, u.Model, u.InTokens, u.CachedTokens, u.OutTokens, 0, 0, _time.GetUtcNow()));
                            break;
                        case TurnFailed f: failed = f; break;
                    }
                if (failed is null)
                {
                    Intent? heard = Bare(said.ToString()) switch { "add" => Intent.Command, "ask" => Intent.Question, _ => null };
                    CoreLog.Info($"任务 {t.Id} 进行时听到一句话 {Redactor.Length(text)}，判断为 {heard?.ToString() ?? "无关"}");
                    return heard;
                }
                why = failed.Kind.ToString();
            }
            catch (OperationCanceledException) when (t.Cts.IsCancellationRequested) { return null; }
            catch (OperationCanceledException) { why = "超时"; }
            catch (Exception e) { CoreLog.Error("判断听到的话时出错", e); why = e.GetType().Name; }
            finally { source.CloseSession(session); }
        }
        CoreLog.Warn($"任务 {t.Id} 进行时听到一句话，判断不了：{why}");
        // 每个任务只提示一次，避免旁人聊天时一直弹出
        if (Interlocked.Exchange(ref t.ToldUnheard, 1) == 0) _core.Notifier.Show(new(NoticeKind.Warning, T("unheard.title"), T("unheard.text"), [], [], t.Id));
        return null;
    }

    private EngineTask Begin(UserRequest q, bool direct, ModelTier tier, bool background, Intent intent)
    {
        var origin = direct ? "direct" : background ? "background" : q.Channel == InputChannel.Voice ? "voice" : "text";
        var t = new EngineTask(_core.History.BeginTask(q.Text, origin, ""), q, direct, tier, background) { Intent = intent, CommandConfirmed = intent == Intent.Command };
        if (q.CostWith > 0) Budget?.Join(t.Id, q.CostWith);
        t.Session = q.Conversation ?? (background || q.Standalone ? "task-" + t.Id : Conversation());
        lock (_lock)
        {
            _tasks.Add(t);
            if (_tasks.Count > 100 && _tasks.FindIndex(x => x.Ended) is >= 0 and var i) _tasks.RemoveAt(i);
        }
        _core.Stop.Arm(t.Id); // 用户刚提出的新要求
        Raise(t);
        return t;
    }

    /// <summary>5 分钟内继续同一个会话，可以接着上一句说。</summary>
    private string Conversation()
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (_conversation.Length == 0 || now - _conversationUsed > KeepConversation)
            {
                if (_conversation.Length > 0) foreach (var s in _router.All) s.CloseSession(_conversation);
                _conversation = "talk-" + Guid.NewGuid().ToString("N")[..8];
            }
            _conversationUsed = now;
            return _conversation;
        }
    }

    /// <summary>结束当前对话，下一次输入从新的会话开始。</summary>
    public void NewConversation() { lock (_lock) _conversationUsed = default; }

    /// <summary>kind 和 channel 是这句话自己的，不填时和原来的要求相同。</summary>
    private void Supplement(EngineTask t, UserInput more, Intent? kind = null, InputChannel? channel = null)
    {
        // 语音页面自己处理对话的任务也只在这里记录
        var from = channel ?? t.Request.Channel;
        var text = more with { Text = Prompts.Request(more.Text, from, kind ?? t.Intent) };
        bool paused = t.Status == TaskState.Paused && !t.WaitingForSource;
        t.Ask(text, more.Text);
        (t.Question, t.Options) = ("", []);
        Raise(t);
        if (paused) t.Resume.TrySetResult();
        else if (t.Source.Length > 0) _ = Task.Run(async () =>
        {
            // 送达后从等待列表中取走；送不到就留到下一轮
            if (t.TakePending() is not { } p) return;
            try { if (await _router.Get(t.Source).SteerAsync(t.Session, p, t.Cts.Token).ConfigureAwait(false)) return; }
            catch (OperationCanceledException) { return; }
            t.Return(p);
            // 刚好在任务结束时提出：作为新的要求处理，不能丢掉
            await Task.Delay(100).ConfigureAwait(false);
            if (t.Ended && !t.Stopping && t.TakePending() is not null) await Submit(t.Request with { Text = more.Text, Images = more.Images, Channel = from, UtteranceId = "", ContinueOf = 0 }).ConfigureAwait(false);
        });
    }

    /// <summary>给一个没有结束的任务补充要求，后台任务也可以。</summary>
    public void Supplement(long id, UserInput more) { if (Find(id) is { Ended: false } t) Supplement(t, more); }

    private EngineTask? Find(long id) { lock (_lock) return _tasks.FirstOrDefault(t => t.Id == id); }

    // ---------- 停止和继续 ----------

    /// <summary>停止一个任务。正在操作屏幕时立即释放按键。</summary>
    public void Stop(long id)
    {
        if (Find(id) is not { Ended: false } t) return;
        if (t.Operation is not null) _core.Stop.Stop(StopReason.StopButton);
        t.Cts.Cancel();
    }

    /// <summary>暂停后继续（“再试一次”“重新检查”）；已经停止或没有完成的任务会新建一个任务接着做。</summary>
    public Task<EngineTask?> ResumeAsync(long id)
    {
        if (Find(id) is { Ended: false } t)
        {
            t.Resume.TrySetResult();
            return Task.FromResult<EngineTask?>(t);
        }
        return _core.History.Get(id) is { } old ? SubmitAsync(new UserRequest(old.Text) { ContinueOf = id }) : Task.FromResult<EngineTask?>(null);
    }

    private void OnStopped(StopReason r)
    {
        foreach (var t in Active)
        {
            // 后台解题不受影响；移动鼠标只停正在操作屏幕的任务
            if (r is not (StopReason.AppExit or StopReason.AppError) && (t.Background || t.Request.Standalone && t.Operation is null)) continue;
            if (r == StopReason.UserMouse && t.Operation is null) continue;
            t.Note = T("stopped." + r.ToString().ToLowerInvariant());
            t.Cts.Cancel();
        }
    }

    /// <summary>forget：不是对软件说的话，不留在历史中。</summary>
    private void Finish(EngineTask t, TaskState state, string note = "", bool forget = false)
    {
        t.Operation?.Dispose();
        t.Operation = null;
        var answer = t.Shown();
        if (t.Citations.Count > 0) answer += "\n\n" + string.Join("\n", t.Citations.Select(c => $"- [{c.Title}]({c.Url})"));
        if (note.Length == 0) note = t.Note;
        // 没有完成的原因也写进历史，不能只留下模型说的话
        string Result() => t.AnswerOnly ? answer + "\n\n" + note : answer.Length == 0 || answer == note ? note : state == TaskState.Unfinished && note.Length > 0 ? note + "\n\n" + answer : answer;
        var ended = _core.History.EndTask(t.Id, state, Result());
        if (ended == TaskState.Unfinished && note.Length == 0)
        {
            (state, note) = (TaskState.Unfinished, T("not_verified"));
            _core.History.EndTask(t.Id, state, Result());
        }
        (t.Question, t.Options) = ("", []);
        t.Ignored = forget;
        t.Enter(ended, note);
        if (forget) _core.History.Delete(t.Id);
        lock (_lock)
        {
            if (!t.Background) _conversationUsed = _time.GetUtcNow();
            if (forget) _tasks.Remove(t);
        }
        Raise(t);
        t.Done.TrySetResult(t);
    }

    /// <summary>
    /// 模型任务结束时都从这里走。只看软件自己记录的事：要求操作电脑，却没有一个操作成功并检查过，就是没有完成；
    /// 不看模型怎么说。finished 表示 finish 的检查已经通过。
    /// </summary>
    private void Conclude(EngineTask t, bool finished)
    {
        bool asked = !t.Request.Standalone && !t.Delegated && CanOperate(t) && (IntentRules.AsksOperation(t.Text) || t.More.Any(IntentRules.AsksOperation));
        t.OnlyOperates = asked && !IntentRules.WantsAnswer(t.Text) && !t.More.Any(IntentRules.WantsAnswer);
        // 提问时模型想操作，被拒绝后给出了回答：回答就是用户要的，不算没有完成。没有回答，或只说“已经做了”，仍然算没有完成
        bool question = t.Intent == Intent.Question;
        bool requested = t.AskedToOperate || t.QuestionRefused && (!question || !ReplyRules.Answers(t.Raw));
        // 没有请求过操作：不只看原话的句式。除了明确只要回答的，还要看模型有没有说“已经做了”
        bool judged = !requested && !t.Request.Standalone && !t.Delegated && !t.Handed && CanOperate(t);
        bool reply = question || !asked && IntentRules.AsksReply(t.Text) && !t.More.Any(IntentRules.MayAskOperation);
        if (judged && (asked || !reply))
        {
            var said = t.Raw;
            bool claims = ReplyRules.Claims(said);
            // 会议纪要、邮件范文里也会有“完成”等词：还写了别的内容，就要给出回答。原话明确要求操作时，说“已经做了”的回答不可信
            bool says = claims ? !asked && ReplyRules.Answers(said) : !ReplyRules.IsEmpty(said);
            bool Operation(string s) => IntentRules.MayAskOperation(s) || claims && IntentRules.MentionsScreen(s);
            t.AnswerOnly = says && (asked || Operation(t.Text) || t.More.Any(Operation));
            asked |= !says || t.AnswerOnly;
        }
        // 要做的事只得到“不能操作”：没有做，不能算完成。只问“你能操作电脑吗”时，“不能”就是回答
        if (!t.Request.Standalone && !t.Delegated && !t.Handed && CanOperate(t) && ReplyRules.OnlyUnable(t.Raw) && (asked || !reply || t.QuestionRefused || IntentRules.MentionsOperation(t.Text)))
            (asked, t.AnswerOnly) = (true, false);
        // 要看图片而模型看不到。工具给过图片、但原话不是必须看画面时，做过操作并通过了检查仍然算完成
        bool done = finished && Operated(t.Id);
        var blind = CannotSee(t, done) ?? (done || t.Unseen.Length == 0 ? null : t.Unseen);
        if (blind is not null) { t.AnswerOnly = false; Finish(t, TaskState.Unfinished, T("unseen", blind)); return; }
        // 最后一步要用户自己做（付款、密码等），前面的步骤成功了也不能说已完成
        if (!finished && t.ForUser) { t.AnswerOnly = false; Finish(t, TaskState.Unfinished, T("code." + t.OperationCode)); return; }
        bool operates = requested || asked;
        if (!operates || Operated(t.Id) || t.Request.ContinueOf > 0 && Operated(t.Request.ContinueOf)) { t.AnswerOnly = false; Finish(t, TaskState.Completed); return; }
        if (t.AnswerOnly) { CoreLog.Info($"任务 {t.Id} 只有回答，没有请求操作"); Finish(t, TaskState.Unfinished, T("answer_only")); return; }
        CoreLog.Info($"任务 {t.Id} 要求操作，但没有成功的操作，最近的原因：{(t.OperationCode.Length > 0 ? t.OperationCode : "没有请求操作")}");
        var known = T("code." + t.OperationCode);
        Finish(t, TaskState.Unfinished, t.OperationCode.Length == 0 && !requested ? T("no_action") : t.OperationCode.Length > 0 && known != "engine.code." + t.OperationCode ? known : T("not_verified"));

        // 看不出变化的动作（例如自绘画面），要靠 finish 的检查来确认
        bool Operated(long id) => _core.History.Steps(id).Any(s => s.Risk > Risk.ReadOnly && s.Tool != "act.wait" && (s.State == StepState.Verified || finished && s.State == StepState.Uncertain));
    }

    /// <summary>
    /// 要求必须看画面，或模型自己说看不到，而它确实不能看图片：返回模型的名称。模型可能没有请求截图就回答，所以不看有没有用过工具。
    /// 转到后台的，由后台任务判断。
    /// </summary>
    private static string? CannotSee(EngineTask t, bool done)
    {
        if (t.Blind.Length == 0 || t.Handed) return null;
        bool needs = t.PictureAsked || !t.Request.Standalone && !t.Delegated && NeedsPicture(t);
        return needs || !done && !IntentRules.AsksAboutSight(t.Text) && ReplyRules.CannotSee(t.Raw + "\n" + t.Summary) ? t.Blind : null;
    }

    private static bool NeedsPicture(EngineTask t) => IntentRules.NeedsPicture(t.Text) || t.More.Any(IntentRules.NeedsPicture);

    /// <summary>这个任务有没有可以操作电脑的工具。整理提醒、检索等只给查看的工具，不用判断原话。</summary>
    private bool CanOperate(EngineTask t) => Tools(t).Any(d => d.MinRisk > Risk.ReadOnly);

    // ---------- 固定操作 ----------

    private EngineTask StartDirect(UserRequest q, DirectPlan plan)
    {
        var t = Begin(q, true, ModelTier.Fast, false, Intent.Command);
        if (plan.Options.Count > 0)
        {
            t.Question = plan.Title;
            t.Options = [.. plan.Options.Select(o => new TaskOption(o.Text, () => { if (t.Resume.TrySetResult()) _ = Task.Run(() => RunDirectAsync(t, [o.Step])); }))];
            Set(t, TaskState.Paused);
            _ = Task.Run(async () =>
            {
                try { await t.Resume.Task.WaitAsync(KeepQuestion, _time, t.Cts.Token).ConfigureAwait(false); }
                catch (TimeoutException) { if (t.Resume.TrySetCanceled()) Finish(t, TaskState.Unfinished, T("no_answer")); }
                catch (OperationCanceledException) { if (t.Resume.TrySetCanceled()) Finish(t, TaskState.Stopped); }
            });
            return t;
        }
        _ = Task.Run(() => RunDirectAsync(t, plan.Steps));
        return t;
    }

    private async Task RunDirectAsync(EngineTask t, IReadOnlyList<DirectStep> steps)
    {
        if (t.Status == TaskState.Paused) { (t.Question, t.Options) = ("", []); Set(t, TaskState.Running); }
        try
        {
            foreach (var s in steps)
            {
                var r = await _core.Gate.InvokeAsync(s.Tool, JsonSerializer.SerializeToElement(s.Args), new ActionContext
                {
                    TaskId = t.Id, Origin = ActionOrigin.Direct, Channel = t.Request.Channel, IsCommand = true, UtteranceId = t.Request.UtteranceId,
                    DecideMs = (int)Math.Max(0, Environment.TickCount64 - t.LastDecision),
                }, t.Cts.Token).ConfigureAwait(false);
                t.Acted |= r.Ok;
                if (r.Ok) continue;
                (t.Declined, t.OperationCode) = (r.Code is ResultCode.Denied or ResultCode.Timeout, r.Code);
                Finish(t, r.Code == ResultCode.Stopped ? TaskState.Stopped : TaskState.Unfinished, t.Note.Length > 0 ? t.Note : Reason(r));
                return;
            }
            Finish(t, TaskState.Completed);
        }
        catch (Exception e) { CoreLog.Error("固定操作出错", e); Finish(t, TaskState.Unfinished, e.GetType().Name); }
    }

    /// <summary>给用户看的失败原因。</summary>
    private string Reason(ToolResult r)
    {
        var key = "code." + r.Code;
        var known = T(key);
        if (known != "engine." + key) return known;
        return JsonDocument.Parse(r.Json).RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : r.Code;
    }

    // ---------- 模型任务 ----------

    private sealed class Round(CancellationTokenSource cts) { public readonly CancellationTokenSource Cts = cts; public End End; public TurnFailed? Failed; public int Calls; }

    private IReadOnlyList<ToolDef> Tools(EngineTask t) => [.. _core.Tools.All.Concat(t.Request.Standalone ? [] : Prompts.Own).Where(t.Request.ToolFilter ?? (_ => true)).OrderBy(d => d.Name, StringComparer.Ordinal)];

    /// <summary>提前建立快速会话用的模板，要和真正请求的内容一致。</summary>
    internal ModelRequest Template() => new()
    {
        TaskId = 0, Session = "warm", Tier = ModelTier.Fast, Instructions = Prompts.Instructions(_core.Text.Language), Input = new(""),
        Tools = [.. _core.Tools.All.Concat(Prompts.Own).OrderBy(d => d.Name, StringComparer.Ordinal)], Invoke = (_, _) => throw new InvalidOperationException(),
    };

    private async Task RunAsync(EngineTask t)
    {
        try { await LoopAsync(t).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            // 等当前动作收尾，历史里才有它的结果
            await Task.WhenAny(t.Chain, Task.Delay(3000)).ConfigureAwait(false);
            Finish(t, TaskState.Stopped, t.Note);
        }
        catch (Exception e)
        {
            CoreLog.Error($"任务 {t.Id} 出错", e);
            Finish(t, TaskState.Unfinished, T("internal_error"));
        }
    }

    /// <summary>同一段对话中刚停止的任务还在收尾时，等它结束再开始，不同时使用一个会话，也不和它的最后一个动作重叠。</summary>
    private async Task WaitStoppingAsync(EngineTask t)
    {
        List<EngineTask> old;
        lock (_lock) old = [.. _tasks.Where(x => x.Id < t.Id && x.Session == t.Session && x.Stopping && !x.Ended)];
        foreach (var x in old) await x.Completion.WaitAsync(t.Cts.Token).ConfigureAwait(false);
    }

    private async Task LoopAsync(EngineTask t)
    {
        await WaitStoppingAsync(t).ConfigureAwait(false);
        UserInput? next = new UserInput(t.Request.Standalone ? t.Text : Prompts.Request(t.Text, t.Request.Channel, t.Intent)) { Images = t.Request.Images };
        string last = "";
        int retries = 0, restarts = 0;
        bool nudged = false, handoff = t.Request.ContinueOf > 0, shrunk = false;
        while (true)
        {
            t.Cts.Token.ThrowIfCancellationRequested();
            var active = _router.State.Active;
            if (active.Length == 0) { await WaitSourceAsync(t).ConfigureAwait(false); handoff |= last.Length > 0; continue; }
            var source = _router.Get(active);
            if (last.Length > 0 && (last != active || !source.HasSession(t.Session))) handoff = true;
            // 别的来源建立的对话，新的来源不知道前面说过什么
            var before = last.Length == 0 && !handoff && !t.Request.Standalone && !t.Background && !source.HasSession(t.Session) ? Earlier(t) : "";
            if (last.Length > 0 && last != active)
            {
                // 换了来源：在步骤之间记一条，历史中能看出从哪里开始换的
                _core.History.Step(new(t.Id, SourceStep, active, last, Risk.ReadOnly, "", StepState.Verified));
                t.Unseen = t.Blind = "";
            }
            last = active;
            t.Source = active;
            _core.History.SetSource(t.Id, active);

            var input = next ?? new UserInput("");
            if (t.TakePending() is { } p) input = new(input.Text + "\n" + p.Text) { Images = [.. input.Images, .. p.Images] };
            if (handoff) input = await HandoffAsync(t, input).ConfigureAwait(false);
            else if (before.Length > 0) input = input with { Text = before + input.Text };
            handoff = false;
            if (t.Status != TaskState.Running || t.Note.Length > 0) Set(t, TaskState.Running);

            var round = await OneRoundAsync(t, source, input).ConfigureAwait(false);
            t.Cts.Token.ThrowIfCancellationRequested();
            if (round.Failed is null)
            {
                (retries, restarts) = (0, 0);
                // 用 finish 结束的一轮也说明来源可用，之前的登录失效等提示要清除
                _router.NoteWorking(active);
            }

            switch (round.End)
            {
                case End.Finished: Conclude(t, true); return;
                case End.NotFinished: Finish(t, TaskState.Unfinished, CannotSee(t, false) is { } blind ? T("unseen", blind) : t.Summary); return;
                case End.Ignored:
                    Finish(t, TaskState.Unfinished, forget: true);
                    return;
                case End.Switch: (next, handoff) = (null, true); continue;
                case End.Suspicious:
                    Set(t, TaskState.Paused, T("suspicious"));
                    if (!await _core.Injection.WaitDecisionAsync(t.Id, t.Cts.Token).ConfigureAwait(false)) { Finish(t, TaskState.Stopped); return; }
                    next = new("用户看过那段可疑文字，决定不理会它。请按原来的要求继续，先重新 observe。");
                    continue;
                case End.Asked:
                    if (!await PauseAsync(t, "", KeepQuestion).ConfigureAwait(false)) { Finish(t, TaskState.Unfinished, T("no_answer")); return; }
                    next = null;
                    continue;
                case End.Stuck:
                    await PauseAsync(t, T("stuck"), null).ConfigureAwait(false);
                    next = new("前面连续几次操作没有效果。换一种方法再试，先重新 observe。");
                    continue;
            }

            if (round.Failed is { } f)
            {
                next = round.Calls > 0 ? new("连接中断过，请从断的地方继续；先看最新的结果，不要重复已经做过的操作。") : input;
                t.Operation?.Dispose(); // 出故障时停止操作屏幕
                t.Operation = null;
                switch (f.Kind)
                {
                    case FailKind.QuotaExhausted: _router.Exhausted(active, f.ResetsAt); (next, handoff) = (round.Calls > 0 || t.Acted ? null : input, round.Calls > 0 || t.Acted); continue;
                    case FailKind.RateLimited or FailKind.Offline or FailKind.ServerError when retries < _delays.Count:
                        Set(t, TaskState.Running, T("retrying", retries + 1, _delays.Count));
                        await Task.Delay(_delays[retries++], _time, t.Cts.Token).ConfigureAwait(false);
                        if (round.Calls == 0) t.ClearText();
                        continue;
                    case FailKind.Crashed when restarts++ == 0:
                        CoreLog.Warn(active + " 退出，重新启动一次");
                        (next, handoff) = (round.Calls > 0 || t.Acted ? null : input, round.Calls > 0 || t.Acted);
                        continue;
                    case FailKind.ContextTooLong when !shrunk:
                        source.CloseSession(t.Session);
                        (next, handoff, shrunk) = (null, true, true);
                        continue;
                }
                if (f.Kind is not (FailKind.Budget or FailKind.NoVision or FailKind.BadRequest or FailKind.ContextTooLong)) _router.NoteProblem(active, f.Kind, f.Message);
                // 用语音提出的、还没有开始做的要求，遇到不会自己恢复的故障就直接结束并说明。留着暂停的任务，会把后面的话都当成补充要求
                if (t.Request is { Channel: InputChannel.Voice, Standalone: false } && !t.Background && !t.Acted && SourceRouter.IsLasting(f.Kind))
                {
                    Finish(t, TaskState.Unfinished, T("no_model", FaultText(active, f)), forget: !t.CommandConfirmed && !Named(t.Text));
                    return;
                }
                await FaultAsync(t, active, f).ConfigureAwait(false);
                (retries, restarts) = (0, 0);
                continue;
            }

            next = null;
            if (t.TakePending() is { } more) { next = more; continue; }
            if (t.Acted && !t.ForUser)
            {
                // 做过操作但没有检查结果：提醒一次，仍然没有就算没有完成
                if (nudged) { Finish(t, TaskState.Unfinished, CannotSee(t, false) is { } unable ? T("unseen", unable) : T("not_verified")); return; }
                nudged = true;
                next = new("你做过操作，还没有调用 finish。请写明可以检查的结果并调用 finish；没有做到就把 success 填 false。");
                continue;
            }
            Conclude(t, false);
            return;
        }
    }

    private async Task<Round> OneRoundAsync(EngineTask t, IModelSource source, UserInput input)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(t.Cts.Token);
        var round = new Round(cts);
        t.FailedBatch = null;
        t.LastDecision = Environment.TickCount64;
        var req = new ModelRequest
        {
            TaskId = t.Id, Session = t.Session, Tier = t.Tier, Instructions = t.Request.Instructions ?? Prompts.Instructions(_core.Text.Language),
            Tools = Tools(t), Input = input, WebSearch = t.Request.WebSearch, Invoke = (c, ct) => Enqueue(t, source, round, c, ct),
        };
        try
        {
            await foreach (var e in source.RunAsync(req, cts.Token).ConfigureAwait(false))
                switch (e)
                {
                    case TextDelta d: t.Append(d.Message, d.Text); Raise(t); break;
                    case CitationFound c: t.Cite(c.Title, c.Url); Raise(t); break;
                    case UsageReported { Recorded: false } u:
                        _core.History.AddUsage(new(t.Id, source.Id, u.Model, u.InTokens, u.CachedTokens, u.OutTokens, 0, 0, _time.GetUtcNow()));
                        break;
                    case ModelUsed m: t.Blind = m.Vision ? "" : m.Model; break;
                    case PictureGiven p: t.Unseen = p.Seen ? "" : p.Model; break;
                    case TurnFailed f: round.Failed = f; break;
                }
        }
        catch (OperationCanceledException) when (!t.Cts.IsCancellationRequested) { } // 自己结束的这一轮
        // 最后一个动作可能还在执行，做完再决定下一步
        await t.Chain.WaitAsync(t.Cts.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (round.Failed is not null) CoreLog.Warn($"任务 {t.Id}：{source.Id} {round.Failed.Kind} {round.Failed.Message}");
        return round;
    }

    /// <summary>按收到的顺序逐个执行，不等模型把后面的内容写完。</summary>
    private Task<ToolResult> Enqueue(EngineTask t, IModelSource? source, Round round, ToolCall call, CancellationToken ct)
    {
        lock (t.Pending)
        {
            var before = t.Chain;
            var work = Task.Run(async () =>
            {
                await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                try { return await ExecuteAsync(t, source, round, call, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return ToolResult.Fail(ResultCode.Stopped, "已停止"); }
                catch (Exception e) { CoreLog.Error("执行工具出错", e); return ToolResult.Fail(ResultCode.Error, e.GetType().Name); }
            }, CancellationToken.None);
            t.Chain = work;
            return work;
        }
    }

    private static string? Text(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool Flag(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

    private async Task<ToolResult> ExecuteAsync(EngineTask t, IModelSource? source, Round round, ToolCall call, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || t.Cts.IsCancellationRequested || round.End != End.None) return ToolResult.Fail(ResultCode.Stopped, "这一轮已经结束，没有执行");
        round.Calls++;
        // 额度到了保留线、恢复了，或用户换了来源：在执行下一个动作之前切换
        if (source is not null && _router.State.Active != source.Id) return Close(End.Switch, ToolResult.Fail(ResultCode.Stopped, "正在切换来源，没有执行"));

        switch (call.Name)
        {
            case Prompts.ConfirmCommand:
                if (Flag(call.Args, "is_command")) { if (t.Intent == Intent.Unsure) (t.Intent, t.CommandConfirmed) = (Intent.Command, true); return ToolResult.Success(); }
                if (Flag(call.Args, "is_question") || t.Request.Channel == InputChannel.Text || t.Acted) { if (t.Intent == Intent.Unsure) t.Intent = Intent.Question; return ToolResult.Success(new { note = "只能查看和回答，不能操作" }); }
                // 任务已经确认是命令，途中的一句话无关，不能因此丢掉整个任务
                if (t.CommandConfirmed) return ToolResult.Success(new { note = "不用理会这句话，继续做原来的要求" });
                return Close(End.Ignored, ToolResult.Success());
            case Prompts.UseStrong:
                if (Text(call.Args, "task") is not { Length: > 0 } task) return ToolResult.Fail(ResultCode.BadArgs, "缺少 task");
                var made = Begin(new UserRequest(task) { Background = true, Tier = ModelTier.Strong, Images = t.Request.Images, WebSearch = t.Request.WebSearch }, false, ModelTier.Strong, true, Intent.Question);
                made.PictureAsked = t.Blind.Length > 0 && (t.PictureAsked || !t.Delegated && NeedsPicture(t));
                (made.Delegated, t.Handed) = (true, true);
                _ = Task.Run(() => RunAsync(made));
                return ToolResult.Success(new { task = made.Id, note = "已在后台处理，完成后会通知用户" });
        }

        var def = _core.Tools.All.FirstOrDefault(d => d.Name == call.Name);
        if (def is not null && t.Request.ToolFilter is { } filter && !filter(def)) def = null;
        if (def is null) return ToolResult.Fail(ResultCode.UnknownTool, "没有这个工具");
        if (call.Name == "ask_user" && t.Request.Channel == InputChannel.Voice && t.Intent == Intent.Unsure && !t.CommandConfirmed)
            return ToolResult.Fail(ResultCode.NotCommand, $"还不能确定这句话是对你说的，先调用 {Prompts.ConfirmCommand}");
        // 只因为“这是提问”而不让操作的，和真的要求过操作分开记
        bool refused = !t.Request.Standalone && !t.Delegated && (t.Intent == Intent.Question || t.Request.Channel == InputChannel.Voice && !t.CommandConfirmed);
        void Asked(Risk r) { if (r > Risk.ReadOnly) { if (refused) t.QuestionRefused = true; else t.AskedToOperate = true; } }
        Asked(def.MinRisk);
        Risk risk;
        try { risk = (Risk)Math.Max((int)def.MinRisk, (int)(def.ExtraRisk?.Invoke(call.Args) ?? Risk.ReadOnly)); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException or JsonException or FormatException) { return ToolResult.Fail(ResultCode.BadArgs, e.Message); }
        Asked(risk);

        if (call.Batch.Length > 0 && t.FailedBatch == call.Batch && risk > Risk.ReadOnly) return ToolResult.Fail(ResultCode.NotVerified, "前一个操作没有成功，后面的没有执行。先看结果再决定");
        if (risk > Risk.ReadOnly && !t.Request.Standalone)
        {
            if (t.Intent == Intent.Question) return Refuse(ResultCode.NotCommand, "这是提问，只能查看和回答，不能操作");
            if (t.Request.Channel == InputChannel.Voice && !t.CommandConfirmed) return Refuse(ResultCode.NotCommand, $"还不能确定这句话是命令，先调用 {Prompts.ConfirmCommand}");
        }
        if (risk > Risk.ReadOnly && def.UsesScreen && !t.Background) t.Operation ??= _core.Stop.BeginOperation();

        var r = await _core.Gate.InvokeAsync(call.Name, call.Args, new ActionContext
        {
            TaskId = t.Id, Origin = ActionOrigin.Model, Channel = t.Request.Channel, IsCommand = t.CommandConfirmed, UtteranceId = t.Request.UtteranceId,
            DecideMs = (int)Math.Clamp(Environment.TickCount64 - t.LastDecision, 0, int.MaxValue),
        }, ct).ConfigureAwait(false);
        t.LastDecision = Environment.TickCount64;
        if (r.ImagePng is not null) t.Unseen = t.Blind;
        if (risk > Risk.ReadOnly) t.OperationCode = r.Ok ? "" : r.Code;
        if (risk > Risk.ReadOnly) t.Declined = r.Code is ResultCode.Denied or ResultCode.Timeout;
        if (risk > Risk.ReadOnly) { t.Acted |= r.Ok || r.Code is ResultCode.NotVerified or ResultCode.WindowChanged; t.FailedBatch = r.Ok ? null : call.Batch; }
        else if (call.Name == "observe" && r.Ok) t.FailedBatch = null;
        Raise(t);

        switch (r.Code)
        {
            case ResultCode.Injection: return Close(End.Suspicious, r);
            case ResultCode.NoProgress: return Close(End.Stuck, r);
            case ResultCode.AskUser:
                t.Question = Text(call.Args, "question") ?? "";
                t.Options = call.Args.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Array
                    ? [.. o.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(6).Select(x => new TaskOption(x, () => Supplement(t, new(x))))] : [];
                return Close(End.Asked, r);
        }
        if (call.Name == "finish" && r.Ok)
        {
            t.Summary = Text(call.Args, "summary") ?? "";
            return Close(Flag(call.Args, "success") ? End.Finished : End.NotFinished, r);
        }
        return r;

        ToolResult Refuse(string code, string why) { t.OperationCode = code; return ToolResult.Fail(code, why); }

        ToolResult Close(End end, ToolResult result)
        {
            round.End = end;
            round.Cts.Cancel(); // 来源会通知对方停止
            return result;
        }
    }

    // ---------- 交接、等待和暂停 ----------

    private async Task<UserInput> HandoffAsync(EngineTask t, UserInput extra)
    {
        long old = t.Request.ContinueOf;
        var steps = (old > 0 ? _core.History.Steps(old) : []).Concat(_core.History.Steps(t.Id)).ToList();
        string? screen = null;
        var images = new List<byte[]>(extra.Images);
        if (ObserveOnHandoff && steps.Any(s => s.Risk > Risk.ReadOnly))
        {
            // 新的来源先看到现在的屏幕，再决定下一步
            var r = await _core.Gate.InvokeAsync("observe", JsonSerializer.SerializeToElement(new { }), new ActionContext { TaskId = t.Id, Origin = ActionOrigin.Model, Channel = t.Request.Channel, IsCommand = t.CommandConfirmed }, t.Cts.Token).ConfigureAwait(false);
            screen = r.Json;
            if (r.ImagePng is { } png) images.Add(png);
        }
        if (images.Count == 0 && t.Request.Images.Count > 0) images.AddRange(t.Request.Images);
        var body = Prompts.Handoff(t.Text, t.More, steps, screen);
        if (!t.Request.Standalone) body += "\n" + Prompts.Request(t.Text, t.Request.Channel, t.Intent);
        if (extra.Text.Length > 0 && !extra.Text.Contains(t.Text)) body += "\n" + extra.Text;
        return new(body) { Images = images };
    }

    /// <summary>同一段对话中最近 3 次的内容。</summary>
    private string Earlier(EngineTask t)
    {
        List<EngineTask> old;
        lock (_lock) old = [.. _tasks.Where(x => x != t && x.Ended && x.Session == t.Session && !x.Direct).TakeLast(3)];
        return old.Count == 0 ? "" : "前面的对话：\n" + string.Join("\n", old.Select(x => $"用户：{x.Text}\n你：{(x.Answer.Length > 600 ? x.Answer[..600] + "…" : x.Answer)}")) + "\n\n";
    }

    private async Task WaitSourceAsync(EngineTask t)
    {
        t.Operation?.Dispose();
        t.Operation = null;
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check() { if (_router.State.Active.Length > 0) changed.TrySetResult(); }
        _router.Changed += Check;
        try
        {
            var s = _router.State;
            if (s.Active.Length > 0) return;
            var at = s.ResetsAt is { } r ? T("switch.at", TimeZoneInfo.ConvertTime(r, _time.LocalTimeZone).ToString("MM-dd HH:mm")) : T("switch.unknown");
            Set(t, TaskState.Paused, s.Selected == "api" ? T("api.no_key") : _core.Text.Format(s.TextKey(s.Waiting == WaitReason.NoKey ? "no_key" : "api_off"), _router.Name(s.Selected), at), true);
            await changed.Task.WaitAsync(t.Cts.Token).ConfigureAwait(false);
        }
        finally { _router.Changed -= Check; t.StopWaiting(); }
    }

    /// <summary>等用户继续或补充要求。超过时限返回 false。</summary>
    private async Task<bool> PauseAsync(EngineTask t, string note, TimeSpan? limit)
    {
        t.Operation?.Dispose();
        t.Operation = null;
        t.Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Set(t, TaskState.Paused, note);
        bool stuck = _core.Progress.IsStuck(t.Id);
        var wait = t.Resume.Task.WaitAsync(limit ?? Timeout.InfiniteTimeSpan, _time, t.Cts.Token);
        if (t.Pending.Count > 0) t.Resume.TrySetResult(); // 暂停之前已经收到了补充
        try
        {
            // 提示卡上的“再试一次”只会清除次数，不会通知引擎
            if (stuck) while (!wait.IsCompleted && _core.Progress.IsStuck(t.Id)) await Task.WhenAny(wait, Task.Delay(200)).ConfigureAwait(false);
            if (!stuck || wait.IsCompleted) await wait.ConfigureAwait(false);
        }
        catch (TimeoutException) { return false; }
        t.Cts.Token.ThrowIfCancellationRequested();
        _core.Progress.Reset(t.Id);
        _core.Stop.Arm(t.Id);
        (t.Question, t.Options) = ("", []);
        Set(t, TaskState.Running);
        return true;
    }

    /// <summary>给用户看的故障原因和处理方法。</summary>
    private string FaultText(string source, TurnFailed f)
    {
        var name = _router.Name(source);
        return f.Kind switch
        {
            FailKind.LoginExpired or FailKind.NotFound or FailKind.Incompatible or FailKind.Budget or FailKind.NoPrice or FailKind.NoVision => f.Message,
            FailKind.BadKey => T("fault.key", name), FailKind.NoCredit => T("fault.credit", name),
            FailKind.Offline => T("fault.offline", name), FailKind.RateLimited => T("fault.rate", name), FailKind.Crashed => T("fault.crashed", name),
            FailKind.ContextTooLong => T("fault.long"), _ => T("fault.server", name, f.Message),
        };
    }

    private async Task FaultAsync(EngineTask t, string source, TurnFailed f)
    {
        var text = FaultText(source, f);
        _core.Notifier.Show(new(NoticeKind.Warning, T("fault.title", t.Text.Length > 30 ? t.Text[..30] + "…" : t.Text), text, [T("fault.keep")],
        [
            new("continue", T(f.Kind is FailKind.LoginExpired or FailKind.NotFound or FailKind.Incompatible ? "recheck" : "continue"), () => t.Resume.TrySetResult(), true),
            new("stop", _core.Text["core.stop_task"], () => Stop(t.Id)),
        ], t.Id));
        await PauseAsync(t, text, null).ConfigureAwait(false);
        // 按钮写的是“重新检查”：程序可能已经更新，或者换了位置
        if (f.Kind == FailKind.Incompatible) await _router.CheckAsync(source, t.Cts.Token, true).ConfigureAwait(false);
    }

    // ---------- 语音会话 ----------

    /// <summary>
    /// 实时语音自己和模型对话时使用：先登记一句已经说完的话，再把模型请求的工具交给 InvokeAsync，结束时调用 End。
    /// 意图判断、权限和历史与其他任务相同。返回 null 表示这句话不用处理。
    /// </summary>
    public EngineTask? BeginExternal(UserRequest q, string source)
    {
        if (!q.UtteranceDone) return null;
        var intent = IntentRules.Classify(q.Text, q.Channel == InputChannel.Voice);
        if (intent == Intent.Chatter && q.Channel == InputChannel.Voice) return null;
        var t = Begin(q, false, ModelTier.Fast, false, intent == Intent.Chatter ? Intent.Question : intent);
        (t.External, t.Source) = (true, source);
        _core.History.SetSource(t.Id, source);
        t.Cts.Token.Register(() => Task.Run(() => { if (!t.Ended) Finish(t, TaskState.Stopped); }));
        return t;
    }

    public Task<ToolResult> InvokeAsync(EngineTask t, ToolCall call, CancellationToken ct)
    {
        if (t.Ended) return Task.FromResult(ToolResult.Fail(ResultCode.Stopped, "任务已经结束"));
        return Enqueue(t, null, new Round(new CancellationTokenSource()), call, ct);
    }

    public void EndExternal(EngineTask t, string answer)
    {
        if (t.Ended) return;
        t.Append("voice", answer);
        Conclude(t, false);
    }

    public void Dispose()
    {
        _core.Stop.Stopped -= OnStopped;
        foreach (var t in Active) t.Cts.Cancel();
    }
}
