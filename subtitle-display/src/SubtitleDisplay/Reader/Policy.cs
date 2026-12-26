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
public static class PageUrl
{
    /// <summary>
    /// Whether an address still belongs to the caption page that was opened. The page adds its own display settings (lines,
    /// size, colours) to its address after loading, so the rest of the query says nothing. Another site, room or language is
    /// another page. "room" and "lang" are how the local test page is addressed.
    /// </summary>
    public static bool Same(string opened, string? actual)
    {
        if (!Uri.TryCreate(opened, UriKind.Absolute, out var a) || !Uri.TryCreate(actual, UriKind.Absolute, out var b) || b.UserInfo != "") return false;
        return a.Scheme == b.Scheme && a.Host == b.Host && a.Port == b.Port
            && string.Equals(a.AbsolutePath.TrimEnd('/'), b.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            && Value(a, "room") == Value(b, "room") && Value(a, "lang") == Value(b, "lang");
    }
    static string? Value(Uri uri, string name)
    {
        var m = Regex.Match(uri.Query, "[?&]" + name + "=([^&]*)");
        return m.Success ? m.Groups[1].Value : null;
    }
}
/// <summary>
/// "Joined" only says that the hidden page is connected, not that words arrive. The user's browser is the witness: when the
/// same room keeps speaking there and nothing came from the hidden page, that channel is silent and must not be preferred.
/// </summary>
public sealed class DeliveryCheck
{
    // The two sources are never exactly in step, so words that came this much earlier are the same speech.
    const double Lead = 3000;
    // How long the browser must go on speaking alone. Its page may show words still being recognised, which the hidden page
    // gets only with the finished sentence. A channel that has worked before is therefore given much longer.
    const double Never = 8000, Worked = 20000;
    // After a pause this long the count starts again: a single change can be a browser window that was just restored.
    const double Pause = 15000;
    string last = "";
    bool seen;
    double first = -1, latest, since;
    public bool Silent { get; private set; }
    public void Reset() { last = ""; seen = Silent = false; first = -1; }
    /// <summary>delivered: when the hidden page last brought words, or negative infinity. browser: there is a panel to compare with.</summary>
    public void Look(double delivered, bool browser, string text, double now)
    {
        if (Silent && delivered > since) { Silent = false; first = -1; }
        if (!browser) { seen = false; first = -1; return; }
        bool changed = seen && text.Length > 0 && text != last;
        seen = true; last = text;
        if (Silent) return;
        if (first >= 0 && delivered >= first - Lead) first = -1;
        if (changed)
        {
            if (first >= 0 && now - latest > Pause) first = -1;
            if (first < 0 && delivered < now - Lead) first = now;
            latest = now;
        }
        double patience = double.IsFinite(delivered) ? Worked : Never;
        if (first >= 0 && latest - first >= patience / 2 && now - first >= patience) { Silent = true; since = now; }
    }
}
/// <summary>
/// Whether the site answers at all. Asked once at the start, then only while no words arrive. A single missed answer means nothing, and a site that never
/// answered such a request proves nothing either (a proxy may stop them), so words are never held back because of that.
/// </summary>
public sealed class LinkCheck
{
    // Worst case until a stopped network is noticed: Every, 1 s of timer, two unanswered requests and Again = 9 s. The status
    // may stay green for 10 s. When nobody has spoken for a long time, there is no hurry and the site is left alone.
    public const double Every = 3500, Limit = 2000, Again = 500;
    const double AtLeast = 5000, Unknown = 30000, Quiet = 600000, WhenQuiet = 15000;
    bool asking, known;
    double begun, next = double.NegativeInfinity, answered, missed = -1;
    int misses;
    public bool Down { get; private set; }
    /// <summary>The site has answered at least once.</summary>
    public bool Known => known;
    public void Reset() { known = Down = false; misses = 0; missed = -1; }
    /// <summary>True when the site should be asked now. words: when the page last brought any.</summary>
    public bool Begin(double now, double words)
    {
        if (asking || now < next || known && !Down && now - words < Every) return false;
        asking = true; begun = now;
        return true;
    }
    public void End(double now, bool answer, double words)
    {
        asking = false; next = now + (answer ? now - words > Quiet ? WhenQuiet : Every : known ? Again : Unknown);
        if (answer) { known = true; Down = false; misses = 0; answered = now; return; }
        if (misses++ == 0) missed = begun;
        if (!Down && words >= missed) { misses = 0; return; }              // words came meanwhile: the network works
        if (known && misses >= 2 && now - Math.Max(answered, words) >= AtLeast) Down = true;
    }
}
/// <summary>What the software reads from, looked at on every tick.</summary>
public sealed class SourceSelector
{
    public DeliveryCheck English { get; } = new();
    public DeliveryCheck Translation { get; } = new();
    /// <summary>A channel that is connected but silent, while the browser has what it should have brought.</summary>
    public bool Silent { get; private set; }
    public void Reset() { English.Reset(); Translation.Reset(); }
    /// <summary>
    /// joined and delivered describe the hidden pages. browser: the same room is open there. The texts are what it shows, null
    /// where it has no such panel.
    /// </summary>
    public SourceChoice Look(DisplayMode mode, bool en, bool tr, double enDelivered, double trDelivered, bool browser, string? enText, string? trText, double now)
    {
        // Only a connected channel can be silent. One that is still joining is dealt with as such.
        English.Look(enDelivered, en && browser && enText != null, enText ?? "", now);
        Translation.Look(trDelivered, tr && browser && trText != null, trText ?? "", now);
        return Decide(mode, en, tr, enDelivered, trDelivered, browser && (mode == DisplayMode.Translation ? trText != null : enText != null));
    }
    SourceChoice Decide(DisplayMode mode, bool en, bool tr, double enDelivered, double trDelivered, bool matching)
    {
        bool enSilent = en && English.Silent, trSilent = tr && Translation.Silent;
        Silent = mode != DisplayMode.Translation && enSilent || mode != DisplayMode.English && trSilent;
        // Without the browser there is nothing better to read, so a silent channel stays in use then.
        if (!matching) return SourceChoice.Decide(mode, en, tr, false);
        return SourceChoice.Decide(mode, SourceChoice.Usable(en, enSilent, trSilent, double.IsFinite(enDelivered)),
            SourceChoice.Usable(tr, trSilent, enSilent, double.IsFinite(trDelivered)), true);
    }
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
        start = now; progress = double.NegativeInfinity; first = -1; retry = double.PositiveInfinity; script = false; cutOff = null;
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
        cutOff = null;
        if (State == ChannelState.Lost) return;
        State = ChannelState.Lost; signal = true; retry = now + 5000;
    }
    public bool Cut => State == ChannelState.Lost && cutOff != null;
    ChannelState? cutOff;     // the state before the network went away. Null: the page itself reported the loss, or there is none
    /// <summary>The network is gone although the page has not noticed. Opened again after 5 s, unless it answers first.</summary>
    public bool Unreachable(double now)
    {
        if (!Live) return false;
        cutOff = State; State = ChannelState.Lost; retry = now + 5000;
        return true;
    }
    /// <summary>The network answers again and the page is still the same one.</summary>
    public bool Reachable(double now)
    {
        if (State != ChannelState.Lost || cutOff is not { } before) return false;
        State = before; cutOff = null; JoinedAt = now; retry = double.PositiveInfinity;
        return true;
    }
    /// <summary>What the page shows now had piled up during an interruption: it counts as history, like after a join.</summary>
    public void CaughtUp(double now) { if (Live) JoinedAt = now; }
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
    /// <summary>
    /// A joined channel counts, except when the browser proved it silent. If one is silent, the other one counts only if it
    /// has already brought words: both use the same page, so they usually fail together.
    /// </summary>
    public static bool Usable(bool joined, bool silent, bool otherSilent, bool delivered) => joined && !silent && (!otherSilent || delivered);
    public static SourceChoice Decide(DisplayMode mode, bool en, bool tr, bool matching)
    {
        bool needEn = mode != DisplayMode.Translation, needTr = mode != DisplayMode.English;
        return new(needEn && en, needTr && tr, matching && !(needEn && en || needTr && tr), (!needEn || en) && (!needTr || tr));
    }
}
