namespace OmniDeck.Core.Workspaces;

/// <summary>Allows one automatic restart per minute, so that a component that keeps failing does not restart forever.</summary>
public sealed class RestartLimiter(TimeProvider? time = null)
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(1);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private long? _last;

    /// <summary>Records a failure and tells whether to restart by itself.</summary>
    public bool ShouldRestart()
    {
        var now = _time.GetTimestamp();
        var again = _last is { } last && _time.GetElapsedTime(last, now) < Quiet;
        _last = now;
        return !again;
    }
}
