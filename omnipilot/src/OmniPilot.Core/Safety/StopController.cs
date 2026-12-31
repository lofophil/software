using System.Collections.Concurrent;
using Microsoft.Win32;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;

namespace OmniPilot.Core.Safety;

/// <summary>
/// 停止。停止请求在专用线程处理，不等网络，也不受线程池繁忙影响。
/// 被停止的任务记入名单，Arm 之前闸门拒绝它的全部操作。
/// </summary>
public sealed class StopController : IStopSignal, IDisposable
{
    private readonly InputSender _input;
    private readonly object _lock = new();
    private readonly HashSet<long> _armed = [], _blocked = [];
    private readonly BlockingCollection<StopReason> _requests = new();
    private CancellationTokenSource _cts = new();
    private int _operations, _mouseSuspended;
    private long _lastUserMove;

    /// <summary>偏离预期位置超过这个像素数就停止。</summary>
    public const int MouseTolerance = 10;

    public event Action<StopReason>? Stopped;
    public StopReason? LastReason { get; private set; }

    public StopController(InputSender input)
    {
        _input = input;
        new Thread(() => { foreach (var r in _requests.GetConsumingEnumerable()) Stop(r); })
        { IsBackground = true, Name = "OmniPilot stop", Priority = ThreadPriority.AboveNormal }.Start();
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    public CancellationToken ScreenToken { get { lock (_lock) return _cts.Token; } }

    /// <summary>有屏幕操作正在进行。</summary>
    public bool Operating => Volatile.Read(ref _operations) > 0;
    /// <summary>现在移动鼠标是否算停止。等待确认时不算。</summary>
    internal bool WatchingMouse => Operating && Volatile.Read(ref _mouseSuspended) == 0;

    public void Arm(long taskId)
    {
        lock (_lock)
        {
            _blocked.Remove(taskId);
            _armed.Add(taskId);
            if (_cts.IsCancellationRequested) _cts = new CancellationTokenSource();
        }
    }

    public bool IsBlocked(long taskId) { lock (_lock) return _blocked.Contains(taskId); }

    /// <summary>取得任务的令牌。没有登记过的新任务自动登记；被停止的任务返回 false。</summary>
    internal bool TryEnter(long taskId, out CancellationToken token)
    {
        lock (_lock)
        {
            token = _cts.Token;
            if (_blocked.Contains(taskId)) return false;
            if (_armed.Add(taskId) && _cts.IsCancellationRequested) _cts = new CancellationTokenSource();
            token = _cts.Token;
            return !token.IsCancellationRequested;
        }
    }

    public void Stop(StopReason r)
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            foreach (var t in _armed) _blocked.Add(t);
            _armed.Clear();
            cts = _cts;
            LastReason = r;
        }
        // CancelAsync 会立即标记取消，回调在线程池执行，不拖慢下面的释放
        _ = cts.CancelAsync();
        _input.ReleaseAll();
        CoreLog.Info("停止：" + r);
        foreach (var h in Stopped?.GetInvocationList() ?? [])
            try { ((Action<StopReason>)h)(r); }
            catch (Exception e) { CoreLog.Error("停止后的处理出错", e); }
    }

    /// <summary>从钩子线程请求停止，立即返回。</summary>
    internal void Request(StopReason r)
    {
        if (!_requests.IsAddingCompleted) _requests.Add(r);
    }

    public IDisposable BeginOperation()
    {
        lock (_lock) if (_operations++ == 0) _input.Expected = _input.Cursor;
        return new Scope(() => { lock (_lock) _operations--; });
    }

    /// <summary>等待确认期间持有。</summary>
    internal IDisposable SuspendMouseWatch()
    {
        Interlocked.Increment(ref _mouseSuspended);
        return new Scope(() => { _input.Expected = _input.Cursor; Interlocked.Decrement(ref _mouseSuspended); });
    }

    internal void NoteUserMove() => Interlocked.Exchange(ref _lastUserMove, Environment.TickCount64);

    /// <summary>
    /// 等鼠标停稳再开始。刚点完“执行”或“发送”按钮时手还在动，不能因此马上停止。最多等 1.5 秒，之后仍在动就按停止处理。
    /// </summary>
    internal async Task WaitMouseStillAsync(CancellationToken ct)
    {
        for (int i = 0; i < 60 && Environment.TickCount64 - Interlocked.Read(ref _lastUserMove) < 250; i++)
            await Task.Delay(25, ct).ConfigureAwait(false);
    }

    private void OnSessionSwitch(object? s, SessionSwitchEventArgs e) => OnSession(e.Reason);

    internal void OnSession(SessionSwitchReason reason)
    {
        switch (reason)
        {
            case SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff: Stop(StopReason.SessionLocked); break;
            case SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect: Stop(StopReason.SessionDisconnected); break;
            case SessionSwitchReason.SessionUnlock or SessionSwitchReason.RemoteConnect or SessionSwitchReason.ConsoleConnect: _input.ReleaseAll(); break;
        }
    }

    public void Dispose()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        Stop(StopReason.AppExit);
        _requests.CompleteAdding();
    }

    private sealed class Scope(Action end) : IDisposable
    {
        private Action? _end = end;
        public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
    }
}

/// <summary>程序出错时停止并释放按键。由启动程序在最开始安装。</summary>
public static class CrashGuard
{
    public static void Install(StopController stop)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => OnCrash(stop, e.ExceptionObject as Exception);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Stop(StopReason.AppExit);
        TaskScheduler.UnobservedTaskException += (_, e) => CoreLog.Error("后台任务出错", e.Exception);
        if (System.Windows.Application.Current is { } app)
            app.DispatcherUnhandledException += (_, e) => OnCrash(stop, e.Exception);
    }

    internal static void OnCrash(StopController stop, Exception? e)
    {
        CoreLog.Error("程序出错", e);
        stop.Stop(StopReason.AppError);
    }
}
