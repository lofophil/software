using System.Collections.Concurrent;
using FlaUI.UIA3;

namespace OmniPilot.Core.Screen;

/// <summary>
/// 控件读取放在专用线程，超时后放弃这个线程并另开一个，避免对方软件没有响应时拖住本软件。
/// </summary>
public sealed class UiaWorker : IDisposable
{
    private const int MaxStuck = 4;
    private readonly object _lock = new();
    private Lane? _lane;
    private int _stuck;
    private bool _disposed;

    private sealed class Lane
    {
        public readonly BlockingCollection<Action<UIA3Automation>> Queue = new();
        public volatile bool Abandoned;
    }

    public async Task<T> RunAsync<T>(Func<UIA3Automation, T> work, TimeSpan timeout, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Lane lane;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stuck >= MaxStuck) throw new TimeoutException("控件接口没有响应");
            lane = _lane ??= Start();
            lane.Queue.Add(a =>
            {
                if (tcs.Task.IsCompleted) return;
                try { tcs.TrySetResult(work(a)); }
                catch (Exception e) { tcs.TrySetException(e); }
            });
        }
        try { return await tcs.Task.WaitAsync(timeout, ct).ConfigureAwait(false); }
        catch (TimeoutException) when (!tcs.Task.IsCompleted)
        {
            tcs.TrySetCanceled(CancellationToken.None);
            Abandon(lane);
            throw;
        }
    }

    private void Abandon(Lane lane)
    {
        lock (_lock)
        {
            if (lane.Abandoned) return;
            lane.Abandoned = true;
            _stuck++;
            if (_lane == lane) _lane = null;
            lane.Queue.CompleteAdding();
        }
    }

    private Lane Start()
    {
        var lane = new Lane();
        var t = new Thread(() =>
        {
            Dpi.EnsureThread();
            using (var automation = new UIA3Automation())
            {
                automation.ConnectionTimeout = TimeSpan.FromSeconds(1);
                automation.TransactionTimeout = TimeSpan.FromSeconds(3);
                foreach (var work in lane.Queue.GetConsumingEnumerable()) work(automation);
            }
            if (lane.Abandoned) Interlocked.Decrement(ref _stuck);
        }) { IsBackground = true, Name = "OmniPilot UIA" };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        return lane;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _lane?.Queue.CompleteAdding();
            _lane = null;
        }
    }
}
