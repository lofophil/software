using System.Text;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Engine.Tasks;

/// <summary>用户或其他模块提出的一次要求。</summary>
public sealed record UserRequest(string Text)
{
    public InputChannel Channel { get; init; } = InputChannel.Text;
    /// <summary>语音的话语编号。同一编号只处理一次。</summary>
    public string UtteranceId { get; init; } = "";
    /// <summary>话还没说完时不处理。</summary>
    public bool UtteranceDone { get; init; } = true;
    /// <summary>PNG 图片。</summary>
    public IReadOnlyList<byte[]> Images { get; init; } = [];
    /// <summary>不填时自动判断。</summary>
    public ModelTier? Tier { get; init; }
    /// <summary>在后台处理，不占用当前对话，移动鼠标也不会停止。</summary>
    public bool Background { get; init; }
    /// <summary>其他模块自己的请求（翻译、检索等）：不匹配固定操作，不判断意图，也不并入当前对话。</summary>
    public bool Standalone { get; init; }
    /// <summary>不填时使用引擎的说明。</summary>
    public string? Instructions { get; init; }
    /// <summary>限制可以使用的工具；不填时为全部。</summary>
    public Func<ToolDef, bool>? ToolFilter { get; init; }
    public bool WebSearch { get; init; }
    /// <summary>不匹配固定操作，直接交给模型（输入条的 Ctrl+Enter）。</summary>
    public bool ModelOnly { get; init; }
    /// <summary>会话名称。相同名称的请求接着同一个会话，用于追问。</summary>
    public string? Conversation { get; init; }
    /// <summary>
    /// 回答是给软件读的（例如 JSON）时，把它换成给人看的文字。主界面、历史、浮标、通知和朗读只用换好的文字，原文见 EngineTask.Raw。
    /// </summary>
    public Func<string, string>? Readable { get; init; }
    /// <summary>和这个任务（API 语音对话）一起计算“本次”的费用。</summary>
    public long CostWith { get; init; }
    /// <summary>接着做一个已经停止或没有完成的任务。</summary>
    public long ContinueOf { get; init; }
}

public sealed record TaskOption(string Text, Action Choose) { public override string ToString() => Text; }
public sealed record Citation(string Title, string Url) { public override string ToString() => Title.Length > 0 ? Title : Url; }

/// <summary>一个任务的当前情况。属性可以在任意线程读取；变化时触发 TaskCenter.Changed。</summary>
public sealed class EngineTask
{
    private readonly object _lock = new();
    private readonly List<(string Id, StringBuilder Text)> _messages = [];
    private readonly List<Citation> _citations = [];

    internal EngineTask(long id, UserRequest r, bool direct, ModelTier tier, bool background) =>
        (Id, Request, Direct, Tier, Background, Started) = (id, r, direct, tier, background, DateTimeOffset.Now);

    public long Id { get; }
    public UserRequest Request { get; }
    public string Text => Request.Text;
    /// <summary>固定操作，没有使用模型。</summary>
    public bool Direct { get; }
    public ModelTier Tier { get; }
    public bool Background { get; }
    public DateTimeOffset Started { get; }
    /// <summary>正在使用的来源，见 SourceIds；还没有用模型时为空。</summary>
    public string Source { get; internal set; } = "";
    public TaskState Status => _phase.Status;
    public bool Ended => Status is TaskState.Completed or TaskState.Unfinished or TaskState.Stopped;
    /// <summary>已经要求停止，可能还在收尾。这时不能再接收补充要求。</summary>
    internal bool Stopping => Cts.IsCancellationRequested;
    /// <summary>暂停、等待或没有完成的原因。</summary>
    public string Note { get => _phase.Note; internal set { lock (_lock) _phase = _phase with { Note = value }; } }
    /// <summary>等额度重置或填写密钥；恢复后自动继续。</summary>
    public bool WaitingForSource => _phase.Waiting;

    private sealed record Phase(TaskState Status, string Note, bool Waiting);
    private volatile Phase _phase = new(TaskState.Running, "", false);
    /// <summary>状态、原因和是否在等额度一起更新，别的线程不会看到只改了一半的情况。</summary>
    internal void Enter(TaskState status, string note, bool waiting = false) { lock (_lock) _phase = new(status, note, waiting); }
    internal void StopWaiting() { lock (_lock) _phase = _phase with { Waiting = false }; }
    /// <summary>要用户回答的问题。用 TaskCenter.SubmitAsync 或选择 Options 回答。</summary>
    public string Question { get; internal set; } = "";
    public IReadOnlyList<TaskOption> Options { get; internal set; } = [];
    public IReadOnlyList<string> More { get { lock (_lock) return [.. MoreText]; } }
    public IReadOnlyList<Citation> Citations { get { lock (_lock) return [.. _citations]; } }
    /// <summary>
    /// 结果是给用户看的内容（回答、查询、总结、翻译等），要用语音读出来。“打开记事本”这类只要求操作的任务为 false。结束后才有意义。
    /// </summary>
    public bool HasAnswer => !Direct && (!OnlyOperates || AnswerOnly);
    /// <summary>可能要求了操作，模型没有操作，但给出了回答：不算完成，要先给出 Answer，再说明没有操作电脑（Note）。结束后才有意义。</summary>
    public bool AnswerOnly { get; internal set; }
    /// <summary>语音中听到的话，模型判断不是对软件说的：不出声，不提示，不留在历史中。</summary>
    public bool Ignored { get; internal set; }
    /// <summary>模型转交后台的任务，原话是模型写的，不能用来判断用户要不要操作。</summary>
    public bool Delegated { get; internal set; }
    /// <summary>任务结束后完成，结果就是这个对象本身。</summary>
    public Task<EngineTask> Completion => Done.Task;

    /// <summary>给人看的回答。</summary>
    public string Answer => Request.Readable is null ? Raw : Ended ? Shown() : "";
    internal string Shown() => Raw is { Length: > 0 } raw && Request.Readable is { } f ? f(raw) : Raw;

    /// <summary>模型写的原文。做过操作的任务只取最后一条消息，其他任务取全部文字。</summary>
    public string Raw
    {
        get
        {
            lock (_lock)
            {
                var all = _messages.Select(m => m.Text.ToString().Trim()).Where(t => t.Length > 0).ToList();
                return all.Count == 0 ? Summary : Acted ? all[^1] : string.Join("\n\n", all);
            }
        }
    }

    internal readonly TaskCompletionSource<EngineTask> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly CancellationTokenSource Cts = new();
    internal readonly List<string> MoreText = [];
    internal readonly Queue<UserInput> Pending = new();
    internal string Session = "", Summary = "";
    internal Intent Intent;
    /// <summary>语音没有把握时，模型判断后才填 true。</summary>
    internal bool CommandConfirmed;
    internal bool Acted, External;
    /// <summary>模型请求过会改变电脑的工具，被拒绝的也算；只因为是提问而被拒绝的不算，见 QuestionRefused。</summary>
    internal bool AskedToOperate;
    /// <summary>模型想操作，但这句话是提问，或者当时还不能确定是不是命令，所以没有让它操作。</summary>
    internal bool QuestionRefused;
    /// <summary>最近一次没有成功的操作的原因。</summary>
    internal string OperationCode = "";
    /// <summary>最后一次操作是用户在确认时取消的，或没有回答。用户已经知道结果，不再显示提示。</summary>
    public bool Declined { get; internal set; }
    /// <summary>没有做成的那一步要由用户自己操作：付款、密码、验证码，或以管理员身份运行的窗口。</summary>
    public bool ForUser => OperationCode is ResultCode.UserOnly or ResultCode.ElevatedWindow;
    internal bool OnlyOperates;
    /// <summary>已经把一部分工作转到后台，“已在后台处理”是真的。</summary>
    internal bool Handed;
    /// <summary>已经提示过“有一句话没有处理”。</summary>
    internal int ToldUnheard;
    internal string? FailedBatch;
    /// <summary>有图片没有交给模型时，这个不能看图片的模型的名称。</summary>
    internal string Unseen = "";
    /// <summary>正在回答的模型不能看图片时，它的名称；能看时为空。</summary>
    internal string Blind = "";
    /// <summary>不能看图片的模型把必须看画面的要求转到了后台。</summary>
    internal bool PictureAsked;
    internal Task Chain = Task.CompletedTask;
    internal IDisposable? Operation;
    internal TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal long LastDecision = Environment.TickCount64;

    internal void Append(string message, string text)
    {
        lock (_lock)
        {
            if (_messages.Count == 0 || _messages[^1].Id != message) _messages.Add((message, new()));
            _messages[^1].Text.Append(text);
        }
    }

    internal void ClearText() { lock (_lock) _messages.Clear(); }
    internal void Cite(string title, string url) { lock (_lock) if (_citations.All(c => c.Url != url)) _citations.Add(new(title, url)); }
    internal void Ask(UserInput more, string text) { lock (_lock) { Pending.Enqueue(more); MoreText.Add(text); } }
    internal void Return(UserInput more) { lock (_lock) Pending.Enqueue(more); }
    internal UserInput? TakePending()
    {
        lock (_lock)
        {
            if (Pending.Count == 0) return null;
            var all = Pending.ToList();
            Pending.Clear();
            return new(string.Join("\n", all.Select(p => p.Text))) { Images = [.. all.SelectMany(p => p.Images)] };
        }
    }
}
