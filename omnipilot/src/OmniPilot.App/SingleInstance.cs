using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OmniPilot.App;

/// <summary>只运行一个实例。再次启动时通知已经运行的那个显示主界面，然后退出。</summary>
internal sealed class SingleInstance : IDisposable
{
    [DllImport("user32")] private static extern int AllowSetForegroundWindow(int pid);

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show, _exit;
    private readonly RegisteredWaitHandle[] _waits;

    /// <summary>在线程池线程触发。</summary>
    public event Action? Show, Exit;

    private static string Name(string scope) => @"Local\OmniPilot" + scope;
    private static EventWaitHandle Signal(string scope, string what) => new(false, EventResetMode.AutoReset, $"{Name(scope)}-{what}");

    private SingleInstance(Mutex mutex, string scope)
    {
        (_mutex, _show, _exit) = (mutex, Signal(scope, "show"), Signal(scope, "exit"));
        RegisteredWaitHandle On(EventWaitHandle h, Func<Action?> run) => ThreadPool.RegisterWaitForSingleObject(h, (_, _) => run()?.Invoke(), null, Timeout.Infinite, false);
        _waits = [On(_show, () => Show), On(_exit, () => Exit)];
    }

    /// <summary>已经有一个在运行时返回 null，并让它显示主界面。</summary>
    public static SingleInstance? Claim(string scope)
    {
        var m = new Mutex(false, Name(scope));
        bool mine;
        try { mine = m.WaitOne(0); }
        catch (AbandonedMutexException) { mine = true; } // 上次被强制结束
        if (mine) return new(m, scope);
        m.Dispose();
        _ = AllowSetForegroundWindow(-1); // 允许已经运行的那个把窗口放到最前面
        using var show = Signal(scope, "show");
        show.Set();
        return null;
    }

    /// <summary>请正在运行的实例退出，并等它结束。没有在运行时返回 true。</summary>
    public static bool AskToExit(string scope, TimeSpan wait)
    {
        using var m = new Mutex(false, Name(scope));
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try { if (m.WaitOne(0)) { m.ReleaseMutex(); return true; } }
            catch (AbandonedMutexException) { m.ReleaseMutex(); return true; }
            if (sw.Elapsed > wait) return false;
            using (var exit = Signal(scope, "exit")) exit.Set();
            Thread.Sleep(200);
        }
    }

    public void Dispose()
    {
        foreach (var w in _waits) w.Unregister(null);
        _show.Dispose();
        _exit.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
