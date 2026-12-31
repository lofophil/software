namespace OmniPilot.Assist.Voice;

/// <summary>记下自己什么时候在出声。这段时间听到的话可能是扬声器里自己的声音，不能用来回答确认卡。</summary>
internal sealed class OwnVoice
{
    /// <summary>读完以后，房间里的余音和麦克风的延迟。</summary>
    private static readonly TimeSpan Fade = TimeSpan.FromSeconds(1);
    /// <summary>被用户打断时声音马上停止，只留余音。之后重新说的话有效。</summary>
    private static readonly TimeSpan CutFade = TimeSpan.FromMilliseconds(300);
    private readonly List<(DateTimeOffset From, DateTimeOffset? To, bool Cut)> _times = [];

    public void Begin(DateTimeOffset now)
    {
        if (_times.Count > 0 && _times[^1].To is null) return;
        _times.Add((now, null, false));
        if (_times.Count > 20) _times.RemoveAt(0);
    }

    public void End(DateTimeOffset now, bool cut)
    {
        if (_times.Count > 0 && _times[^1] is { To: null } t) _times[^1] = (t.From, now, cut);
    }

    /// <summary>from 到 to 之间说的话，有没有和自己的声音重叠。</summary>
    public bool Covers(DateTimeOffset from, DateTimeOffset to) =>
        _times.Any(t => to >= t.From && (t.To is not { } end || from < end + (t.Cut ? CutFade : Fade)));
}
