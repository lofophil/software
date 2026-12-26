using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace OmniDeck.App.Shell;

/// <summary>One running copy per data folder. An installed and a portable copy can run side by side.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _signal;
    private readonly RegisteredWaitHandle _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle signal)
    {
        _mutex = mutex;
        _signal = signal;
        _wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => ActivationRequested?.Invoke(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Raised on a pool thread when a second copy was started.</summary>
    public event Action? ActivationRequested;

    /// <summary>Returns null, after signalling the running copy, when one already uses this folder.</summary>
    public static SingleInstance? TryAcquire(string dataFolder)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataFolder.TrimEnd('\\').ToUpperInvariant())))[..24];
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\OmniDeck-{key}-show");
        var mutex = new Mutex(false, $@"Local\OmniDeck-{key}", out var created);
        if (created) return new SingleInstance(mutex, signal);

        AllowSetForegroundWindow(-1); // ASFW_ANY: lets the running copy take the foreground
        signal.Set();
        mutex.Dispose();
        signal.Dispose();
        return null;
    }

    public void Dispose()
    {
        _wait.Unregister(null);
        _signal.Dispose();
        _mutex.Dispose();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
