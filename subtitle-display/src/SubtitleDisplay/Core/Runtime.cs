using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace SubtitleDisplay;
internal enum LogCode { Load, Save, Runtime, Reader, Channel, Message, Launch, Tray, Ui, Fatal, Overflow, Network, Host, Session, Rebase, Skip }
internal static class Clock
{
    public static double Now => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency;
    public static string Hash(string name) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(name).ToUpperInvariant())))[..16];
    public static string Scope => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SUBTITLE_DISPLAY_DATA")) ? "" : "." + Hash(AppSettings.DataDirectory);
}
/// <summary>
/// timing.csv (--timing only): numbers and times, never text. Columns: kind, sample, frame, time, milliseconds, page, reason,
/// rows added by the sample.
/// 0 received, 1 painted, 2 summary (last line), 3 not shown (reason 1 replaced, 2 timeout, 3 page closed, 4 scrolled out
/// before a paint), 5 page open, 6 page closed.
/// Every sample received while a page is open gets exactly one line of kind 1 or 3 for that page. A sample that never
/// reached the page although later ones did gets none, so that it is noticed as missing.
/// </summary>
internal static class TimingTrace
{
    public const int Replaced = 1, Timeout = 2, Closed = 3, Passed = 4;
    public static bool Enabled;
    static readonly object Gate = new();
    static readonly Dictionary<long, double> Starts = new();
    static readonly List<double> Times = new();
    // for each open page: samples received since it opened and not settled yet
    static readonly Dictionary<long, SortedSet<long>> Owed = new();
    static readonly List<string> Rows = new();
    public static void Received(long n, double t)
    {
        if (!Enabled) return;
        lock (Gate) { Starts[n] = t; Starts.Remove(n - 4096); foreach (var owed in Owed.Values) owed.Add(n); Rows.Add(FormattableString.Invariant($"0,{n},0,{t:F3},0")); }
    }
    public static void Painted(long n, long seq, long page, int rows) => Settle(n, seq, page, 0, rows);
    public static void NotShown(long n, long seq, long page, int reason, int rows) => Settle(n, seq, page, reason, rows);
    static void Settle(long n, long seq, long page, int reason, int rows)
    {
        if (!Enabled) return;
        var now = Clock.Now;
        lock (Gate)
        {
            if (!Starts.TryGetValue(n, out var t)) return;
            if (reason == 0) Times.Add(now - t);
            if (Owed.TryGetValue(page, out var owed)) owed.Remove(n);
            Rows.Add(FormattableString.Invariant($"{(reason == 0 ? 1 : 3)},{n},{seq},{now:F3},{now - t:F3},{page},{reason},{rows}"));
        }
    }
    /// <summary>offered: the latest sample this page was given. Later ones were still on their way when it closed.</summary>
    public static void Page(long page, bool open, long offered = 0)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            if (open) Owed[page] = new();
            else if (Owed.TryGetValue(page, out var owed))
            {
                foreach (long n in owed.Where(n => n > offered).ToArray()) Settle(n, 0, page, Closed, 0);
                Owed.Remove(page);
            }
            Rows.Add(FormattableString.Invariant($"{(open ? 5 : 6)},0,0,{Clock.Now:F3},0,{page},0"));
        }
    }
    internal static string[] Lines() { lock (Gate) return Rows.ToArray(); }
    public static Task FlushAsync() => Task.Run(() =>
    {
        if (!Enabled) return;
        try
        {
            lock (Gate)
            {
                Times.Sort();
                int n = Times.Count;
                Rows.Add(FormattableString.Invariant($"2,{n},0,{(n > 0 ? Times[^1] : 0):F3},{(n > 0 ? (Times[(n - 1) / 2] + Times[n / 2]) / 2 : 0):F3}"));
                File.WriteAllLines(Path.Combine(AppSettings.LocalDataDirectory, "timing.csv"), Rows);
            }
        }
        catch { Log.Event(LogCode.Save); }
    });
}
