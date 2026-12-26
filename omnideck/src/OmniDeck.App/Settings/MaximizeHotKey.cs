using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using OmniDeck.App.Shell;

namespace OmniDeck.App.Settings;

/// <summary>
/// Ctrl+Shift+M for one main window. Chinese input methods use the same keys, and while a text box of a page has the
/// keyboard they see every key first. So Windows is asked to hand over these keys directly, but only while the window
/// is the active one; other programs keep them. The other shortcuts are not affected, see <see cref="Shortcuts"/>.
/// </summary>
internal sealed class MaximizeHotKey
{
    private const int Id = 1, Message = 0x0312 /* WM_HOTKEY */, KeyM = 0x4D;
    private const uint ControlShiftOnce = 0x0002 | 0x0004 | 0x4000; // holding the keys down counts once
    private readonly AppServices _services;
    private readonly MainWindow _window;
    // A second copy of the program gives the keys back only a moment after this window has come to the front.
    private static readonly TimeSpan SoonAgain = TimeSpan.FromMilliseconds(300);
    // Another program may keep them for longer. The window can stay in front all that time, so nothing else would tell when they are free.
    private static readonly TimeSpan LaterAgain = TimeSpan.FromSeconds(2);
    private readonly DispatcherTimer _again = new();
    private bool _isOn;
    private bool _reported;

    public MaximizeHotKey(AppServices services, MainWindow window)
    {
        _services = services;
        _window = window;
        _again.Tick += (_, _) => TurnOn();
        window.SourceInitialized += (_, _) => HwndSource.FromHwnd(Handle)!.AddHook(OnMessage);
        window.Activated += (_, _) => TurnOn();
        window.Deactivated += (_, _) => TurnOff();
        window.Closed += (_, _) => TurnOff();
    }

    private IntPtr Handle => new WindowInteropHelper(_window).Handle;

    /// <summary>Tries until it works or the window is no longer the active one.</summary>
    private void TurnOn()
    {
        if (_isOn) return;
        _isOn = RegisterHotKey(Handle, Id, ControlShiftOnce, KeyM);
        var error = new Win32Exception();
        var isFirstTry = !_again.IsEnabled;
        _again.Stop();
        if (_isOn) return;
        _again.Interval = isFirstTry ? SoonAgain : LaterAgain;
        _again.Start();
        if (isFirstTry || _reported) return;
        _reported = true; // another program has taken the keys for the whole computer
        _services.Log.Write("maximize-keys-unavailable", error: error);
    }

    private void TurnOff()
    {
        _again.Stop();
        if (!_isOn) return;
        _isOn = false;
        UnregisterHotKey(Handle, Id); // fails only when the window is gone, and the keys are free then
    }

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr id, IntPtr keys, ref bool handled)
    {
        if (message != Message || id != Id) return IntPtr.Zero;
        handled = true;
        Shortcuts.Run(_services, _window, new Shortcut(ShortcutKind.MaximizeColumn));
        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
