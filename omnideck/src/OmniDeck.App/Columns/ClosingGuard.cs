using System.ComponentModel;
using System.Diagnostics;
using System.Windows;

namespace OmniDeck.App.Columns;

/// <summary>
/// Lets a window close only after the browser has finished creating the pages in it. When a window disappears under a page
/// that is just being created, the browser component blocks the program for good. Creating takes well under a second.
/// </summary>
internal sealed class ClosingGuard
{
    /// <summary>A browser that does not answer must not keep the window open.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private readonly Window _window;
    private readonly Func<IEnumerable<Task>> _creating;
    private bool _waiting;
    private bool _closeNow;

    /// <param name="window">Handlers that can refuse to close must have been added before.</param>
    /// <param name="creating">The pages of the window; tasks that have ended may be included.</param>
    public ClosingGuard(Window window, Func<IEnumerable<Task>> creating)
    {
        _window = window;
        _creating = creating;
        window.Closing += OnClosing;
    }

    private bool IsCreating => _creating().Any(t => !t.IsCompleted);

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (e.Cancel || _closeNow || !IsCreating) return;
        e.Cancel = true;
        if (!_waiting) _ = CloseLaterAsync();
    }

    private async Task CloseLaterAsync()
    {
        _waiting = true;
        var clock = Stopwatch.StartNew();
        // Short steps instead of awaiting the tasks: a failed page does not matter here, and pages can be added meanwhile.
        do await Task.Delay(20);
        while (IsCreating && clock.Elapsed < Limit);
        _waiting = false;

        _closeNow = true;
        _window.Close(); // does nothing if Windows has closed it meanwhile
        _closeNow = false;
    }
}
