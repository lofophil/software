using System.Diagnostics;
using OmniDeck.App.Assistant;

namespace OmniDeck.App.Columns;

/// <summary>
/// Lets the assistant work with a page nobody sees: beyond the edge, in another workspace, or paused. A browser draws nothing on a
/// hidden page, and many platforms load their posts only while they are drawn. So a page in use counts as visible, but stands
/// outside the window. Afterwards it is hidden and paused as before.
/// </summary>
public partial class ColumnView
{
    /// <summary>How long a page may take to arrive. Then it is read as far as it has come.</summary>
    internal static TimeSpan ArriveLimit { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Platforms fill in their posts after the page has arrived. It is complete when its text stays the same for this time.</summary>
    internal static TimeSpan SettleTime { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Some pages never stop changing, for example with counters.</summary>
    internal static TimeSpan SettleLimit { get; set; } = TimeSpan.FromSeconds(10);

    private int _uses;
    private ulong _navigation;
    private long? _arrived; // null while a page is on its way

    internal bool IsInUse => _uses > 0;

    /// <summary>Keeps the page running until the result is disposed of.</summary>
    internal IDisposable Use()
    {
        var wasSeen = Web is { IsVisible: true };
        if (_uses++ == 0) _deck.OnUseChanged();
        Wake();
        if (Web?.CoreWebView2 is { IsSuspended: true } core) core.Resume(); // a window in the tray shows nothing, so waking is not enough
        if (!wasSeen && _arrived is not null) _arrived = Stopwatch.GetTimestamp(); // it may go on loading only now
        return new UseEnd(this);
    }

    private sealed class UseEnd(ColumnView view) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            if (--view._uses == 0) view._deck.OnUseChanged();
        }
    }

    /// <summary>Opens the page if it is not open, and waits until it can be read. Afterwards <see cref="Web"/> is null if that was not possible.</summary>
    internal async Task ArriveAsync(CancellationToken cancel)
    {
        await EnsureOpenAsync().WaitAsync(cancel);
        for (var start = Stopwatch.GetTimestamp(); Web is not null && _arrived is null && Stopwatch.GetElapsedTime(start) < ArriveLimit;)
            await Task.Delay(100, cancel);
        // A page that has been on screen for a while is read at once.
        if (_arrived is { } arrived && Stopwatch.GetElapsedTime(arrived) > SettleLimit) return;

        var (begin, same, before) = (Stopwatch.GetTimestamp(), Stopwatch.GetTimestamp(), -1);
        while (!HasFailed && Web?.CoreWebView2 is { } core && await PageText.LengthAsync(core) is { } length)
        {
            if (length != before) (before, same) = (length, Stopwatch.GetTimestamp());
            else if (length > 0 && Stopwatch.GetElapsedTime(same) >= SettleTime) return;
            if (Stopwatch.GetElapsedTime(begin) > SettleLimit) return;
            await Task.Delay(200, cancel);
        }
    }
}
