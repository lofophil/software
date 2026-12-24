using System;
using SubtitleDisplay.Reader;
namespace SubtitleDisplay.Captions;
internal record Cue(string Text = "", int Segment = 0, long Start = 0, double HideAt = 0, long Sample = 0, string Lang = "");
internal sealed class CaptionTimeline
{
    static long number;
    readonly FeedNormalizer norm = new();
    string? source;
    double joined;
    public Cue Current { get; private set; } = new();
    public void Reset() { source = null; norm.Reset(); Current = new(); }
    /// <summary>joinedAt: when this source joined. Without it, the first look at a source counts as its join.</summary>
    public void Update(string? key, string raw, string lang, double now, double hold, double received, double? joinedAt = null, Appended added = default)
    {
        if (Current.HideAt > 0 && now >= Current.HideAt) { norm.Consume(); Current = new(); }
        if (key == null) { if (source != null) { norm.Reattach(); source = null; } return; }
        if (key != source && source != null) { norm.Reattach(); Current = new(); }
        if (key != source) joined = joinedAt ?? now;
        source = key;
        if (!norm.Push(raw, received - joined, added)) return;
        string fresh = norm.Fresh;
        if (fresh.Length == 0) { Current = new(); return; }
        long n = ++number; TimingTrace.Received(n, received);
        Current = new(fresh, norm.Segment, norm.Start, received + hold, n, lang);
    }
}
