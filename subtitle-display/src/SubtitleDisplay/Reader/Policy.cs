using System;
using System.Text.RegularExpressions;
namespace SubtitleDisplay.Reader;
public static class RoomUrl
{
    public static bool Valid(string input) => Regex.IsMatch(input, @"\A[a-zA-Z0-9]{3,16}\z");
    public static string? Parse(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.UserInfo != "" ||
            !(u.Scheme == "https" && u.IsDefaultPort && u.Host == "app.sunflowerai.io" ||
              u.Scheme == "http" && u.IsLoopback && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SUBTITLE_DISPLAY_URL_MATCH")))) return null;
        var m = Regex.Match(u.AbsolutePath, @"^/(?:speaker|audience|caption)/([A-Za-z0-9]{3,16})(?:/|$)");
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }
    public static string Resolve(AppSettings s, string? candidate, bool editing) => s.RoomSource == RoomSource.Manual || editing || candidate == null ? s.RoomCode : candidate;
}
public enum ChannelState { Joining, Joined, Assumed, Unconfirmed, Lost, Failed, Slow }
public sealed class JoinPolicy
{
    public ChannelState State { get; private set; }
    public bool Live => State is ChannelState.Joined or ChannelState.Assumed;
    public double? Duration { get; private set; }
    public int Attempts { get; private set; }
    double start, progress, retry = double.PositiveInfinity, first = -1;
    bool script, signal, slow;
    int failures;
    double waiting = -1;
    public double StartedAt => start;
    public void Navigate(double now)
    {
        // "Loading slowly" stays until the page answers, fails to open or the user starts over. A new try alone changes nothing.
        State = Attempts >= 3 && !signal && script ? ChannelState.Unconfirmed : slow ? ChannelState.Slow : ChannelState.Joining;
        start = now; progress = double.NegativeInfinity; first = -1; retry = double.PositiveInfinity; script = false;
        if (waiting < 0) waiting = now;
    }
    /// <summary>Milliseconds since the first of the tries that have not led to a join yet.</summary>
    public double Waited(double now) => waiting < 0 ? 0 : now - waiting;
    public void Progress(double t) => progress = t;
    // A page can lose its connection and join again without ever reporting the loss. A second join after a rest
    // counts as such a gap; one in the middle of speech does not.
    const double Rest = 2000;
    double received = double.NegativeInfinity;
    /// <summary>When the present run of this page joined. Text received before is a leftover, not an answer to the join.</summary>
    public double JoinedAt { get; private set; }
    public void Text(double t, bool content)
    {
        script = true; received = t; slow = false;
        if (State == ChannelState.Slow) State = ChannelState.Joining;
        if (!content || Live || signal) return;
        if (first < 0) first = t;
        else if (t - first >= 500) { State = ChannelState.Assumed; JoinedAt = t; waiting = -1; retry = double.PositiveInfinity; }
    }
    /// <summary>True when the same page joined again after a loss, reported or not.</summary>
    public bool Joined(double now)
    {
        bool again = State == ChannelState.Lost || State == ChannelState.Joined && now - received >= Rest;
        if (again || !Live) JoinedAt = now;
        if (State != ChannelState.Joined) Duration = now - start;
        State = ChannelState.Joined; signal = true; slow = false; waiting = -1; Attempts = failures = 0; retry = double.PositiveInfinity;
        return again;
    }
    public void Lost(double now)
    {
        if (State == ChannelState.Lost) return;
        State = ChannelState.Lost; signal = true; retry = now + 5000;
    }
    public void Failed(double now) { State = ChannelState.Failed; slow = false; retry = now + Math.Min(5000, 1000 * (1 << Math.Min(3, failures++))); Attempts++; }
    public void Wake(double now, bool manual = false)
    {
        if (Live) return;
        if (manual) { Attempts = failures = 0; slow = false; if (State == ChannelState.Slow) State = ChannelState.Joining; }
        if ((manual && double.IsNegativeInfinity(progress)) || double.IsFinite(retry) || State == ChannelState.Unconfirmed) { Attempts = failures = 0; retry = now; }
    }
    public bool Due(double now)
    {
        if (Live) return false;
        if (double.IsFinite(retry)) return now >= retry;
        double timeout = Math.Max(Attempts switch { 0 => 10000, 1 => 20000, _ => 25000 }, Math.Min(25000, 2 * (Duration ?? 0)));
        if (State == ChannelState.Unconfirmed) timeout = 60000;
        if (now - start >= timeout && (now - progress >= 5000 || now - start >= 40000))
        {
            Attempts++;
            slow = !script && now - start >= 40000;
            State = script && !signal && Attempts >= 3 ? ChannelState.Unconfirmed : slow ? ChannelState.Slow : ChannelState.Failed;
            retry = now + 1000;
        }
        return false;
    }
}
public readonly record struct SourceChoice(bool English, bool Translation, bool Browser, bool Healthy)
{
    public static SourceChoice Decide(DisplayMode mode, bool en, bool tr, bool matching)
    {
        bool needEn = mode != DisplayMode.Translation, needTr = mode != DisplayMode.English;
        return new(needEn && en, needTr && tr, matching && !(needEn && en || needTr && tr), (!needEn || en) && (!needTr || tr));
    }
}
