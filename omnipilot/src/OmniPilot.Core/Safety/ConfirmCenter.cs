using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Store;

namespace OmniPilot.Core.Safety;

/// <summary>显示确认卡。answer 可以在任意线程调用，只有第一次有效。</summary>
public interface IConfirmView
{
    void Show(ConfirmRequest r, DateTimeOffset deadline, Action<ConfirmAnswer, ConfirmBy> answer);
    void Close(string id);
    /// <summary>听到的话不是明确的回答，在卡片上再问一次。</summary>
    void Again(string id) { }
}

/// <summary>
/// 请求确认。可以点按钮、按键盘，也可以用任何肯定的说法回答；60 秒没有回答算拒绝。同一时间只有一张。
/// 本软件自己发出的输入不能回答，确认卡也不接受出现之前说的话。
/// </summary>
public sealed class ConfirmCenter(IConfirmView? view, StopController stop, InputMonitor? monitor) : IConfirmPrompt, IVoiceConfirm
{
    /// <summary>卡片刚出现时，用户可能正好在别处按 Enter，这段时间内的按键不算回答。</summary>
    private static readonly TimeSpan KeyGrace = TimeSpan.FromMilliseconds(600);

    private sealed record Pending(ConfirmRequest Request, DateTimeOffset ShownAt, TaskCompletionSource<ConfirmResult> Result);

    private readonly SemaphoreSlim _one = new(1, 1);
    private volatile Pending? _pending;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);
    public bool Waiting => _pending is not null;
    public string Card => _pending?.Request.Id ?? "";

    public async Task<ConfirmResult> AskAsync(ConfirmRequest r, CancellationToken ct)
    {
        // 没有界面可以显示时不能默认同意
        if (view is null) return new(ConfirmAnswer.Denied, ConfirmBy.None);
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var _ = stop.SuspendMouseWatch();
            var p = new Pending(r, DateTimeOffset.Now, new(TaskCreationOptions.RunContinuationsAsynchronously));
            void Answer(ConfirmAnswer a, ConfirmBy by) => p.Result.TrySetResult(new(a, by));
            view.Show(r, p.ShownAt + Timeout, Answer);
            _pending = p;
            if (monitor is not null) monitor.KeyFilter = (vk, ctrl) => OnKey(p, vk, ctrl);
            try { return await p.Result.Task.WaitAsync(Timeout, ct).ConfigureAwait(false); }
            catch (TimeoutException) { return new(ConfirmAnswer.TimedOut, ConfirmBy.None); }
            finally
            {
                _pending = null;
                if (monitor is not null) monitor.KeyFilter = null;
                view.Close(r.Id);
            }
        }
        finally { _one.Release(); }
    }

    /// <summary>普通确认按 Enter，危险操作按 Ctrl+Enter。</summary>
    private static bool OnKey(Pending p, uint vk, bool ctrl)
    {
        if (vk != KeyChord.Enter || (p.Request.Danger && !ctrl)) return false;
        if (DateTimeOffset.Now - p.ShownAt >= KeyGrace) p.Result.TrySetResult(new(ConfirmAnswer.Approved, ConfirmBy.Keyboard));
        return true;
    }

    public VoiceOffer Offer(VoicePhrase phrase)
    {
        if (_pending is not { } p || !phrase.Final || !phrase.FromMicrophone || phrase.StartedAt < p.ShownAt) return VoiceOffer.NotForCard;
        var r = p.Request;
        var card = string.Join('\n', [r.Title, r.Brief?.Action ?? "", .. r.Items.Select(i => i.Label + " " + i.Text)]);
        ConfirmAnswer? a = ConfirmWords.Classify(phrase.Text, card) switch
        {
            ConfirmReply.Yes => ConfirmAnswer.Approved, ConfirmReply.No => ConfirmAnswer.Denied, ConfirmReply.Stop => ConfirmAnswer.StopTask, _ => null,
        };
        if (a is null) { CoreLog.Info("听到的话不是明确的回答，继续等待"); view?.Again(r.Id); return VoiceOffer.Unclear; }
        CoreLog.Info($"语音回答确认：{a}");
        p.Result.TrySetResult(new(a.Value, ConfirmBy.Voice));
        return VoiceOffer.Answered;
    }
}
