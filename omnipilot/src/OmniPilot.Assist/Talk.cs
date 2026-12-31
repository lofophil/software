using System.Text;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;

namespace OmniPilot.Assist;

/// <summary>一问一答。Shown 是给用户看的问题。</summary>
public sealed class Turn(string shown)
{
    public string Shown { get; } = shown;
    public string Answer { get; internal set; } = "";
    public IReadOnlyList<Citation> Citations { get; internal set; } = [];
    public TaskState State { get; internal set; } = TaskState.Running;
    public string Note { get; internal set; } = "";
    public string Source { get; internal set; } = "";
    public TimeSpan Took { get; internal set; }
    public long TaskId { get; internal set; }
    public bool Ended => State is TaskState.Completed or TaskState.Unfinished or TaskState.Stopped;
    public bool Ok => State == TaskState.Completed && Answer.Length > 0;
}

/// <summary>
/// 检索、翻译、解题和整理任务共用的独立对话：不匹配固定操作，也不并入主界面的对话。
/// 默认没有任何工具，所以网页、截图或文件里的文字不能引起操作。
/// </summary>
public sealed class Talk : IDisposable
{
    private readonly EngineServices _engine;
    private readonly string _instructions;
    private readonly string _session = "assist-" + Guid.NewGuid().ToString("N")[..10];
    private readonly List<Turn> _turns = [];
    private Turn? _now;

    public ModelTier Tier { get; init; } = ModelTier.Fast;
    public bool WebSearch { get; init; }
    public bool Background { get; init; }
    /// <summary>见 UserRequest.Readable。Turn.Answer 仍然是原文。</summary>
    public Func<string, string>? Readable { get; init; }
    /// <summary>不填时没有工具。只能放行只读工具。</summary>
    public Func<ToolDef, bool>? Tools { get; init; }

    public IReadOnlyList<Turn> Turns { get { lock (_turns) return [.. _turns]; } }
    public bool Busy => _now is { Ended: false };
    /// <summary>可能在任意线程触发，生成回答时会很频繁。</summary>
    public event Action? Changed;

    public Talk(EngineServices engine, string instructions, IEnumerable<Turn>? earlier = null)
    {
        (_engine, _instructions) = (engine, instructions);
        if (earlier is not null) _turns.AddRange(earlier);
        engine.Tasks.Changed += OnTask;
    }

    private void OnTask(EngineTask t)
    {
        if (_now is not { Ended: false } n || n.TaskId != t.Id) return;
        Copy(t, n);
        Changed?.Invoke();
    }

    private static void Copy(EngineTask t, Turn n)
    {
        (n.Answer, n.Citations, n.Source, n.Note) = (t.Raw, t.Citations, t.Source, t.Note);
        if (!t.Ended) n.State = t.Status;
    }

    /// <summary>对方已经不记得前面的内容时（换了来源、重新启动、会话太多），把前面的问答一起发送。</summary>
    private string WithEarlier(string prompt)
    {
        var old = Turns.Where(t => t.Ok).TakeLast(6).ToList();
        var active = _engine.Router.State.Active;
        if (old.Count == 0 || active.Length > 0 && _engine.Router.Get(active).HasSession(_session)) return prompt;
        var sb = new StringBuilder("前面的对话：\n");
        foreach (var t in old) sb.Append("用户：").AppendLine(t.Shown).Append("你：").AppendLine(t.Answer.Length > 6000 ? t.Answer[..6000] + "…" : t.Answer);
        return sb.Append("\n现在的问题：\n").Append(prompt).ToString();
    }

    public async Task<Turn> AskAsync(string shown, string? prompt = null, IReadOnlyList<byte[]>? images = null)
    {
        if (Busy) throw new InvalidOperationException("上一个问题还没有回答完");
        var text = WithEarlier(prompt ?? shown);
        var n = _now = new(shown);
        lock (_turns) _turns.Add(n);
        var started = Environment.TickCount64;
        Changed?.Invoke();
        try
        {
            var t = await _engine.Tasks.SubmitAsync(new(text)
            {
                Standalone = true, Background = Background, Tier = Tier, Instructions = _instructions, ToolFilter = d => d.MinRisk == Risk.ReadOnly && Tools?.Invoke(d) == true,
                WebSearch = WebSearch, Conversation = _session, Images = images ?? [], Readable = Readable,
            }).ConfigureAwait(false) ?? throw new InvalidOperationException("没有建立任务");
            n.TaskId = t.Id;
            OnTask(t);
            await t.Completion.ConfigureAwait(false);
            Copy(t, n);
            n.Took = TimeSpan.FromMilliseconds(Environment.TickCount64 - started);
            n.State = t.Status;
        }
        catch (InvalidOperationException e) { (n.Note, n.State) = (e.Message, TaskState.Unfinished); }
        Changed?.Invoke();
        return n;
    }

    public void Stop() { if (_now is { Ended: false, TaskId: > 0 } n) _engine.Tasks.Stop(n.TaskId); }

    public void Dispose() { _engine.Tasks.Changed -= OnTask; Stop(); }
}
