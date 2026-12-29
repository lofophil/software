using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using OmniDeck.Core.Workspaces;
using LayoutKind = System.Runtime.InteropServices.LayoutKind;

namespace OmniDeck.App.WeChat;

/// <summary>What has become of the docked window.</summary>
internal enum DockedState
{
    Shown,

    /// <summary>The user has minimised it with its own button.</summary>
    Minimized,

    /// <summary>Its program has hidden it, usually because it was closed to the notification area.</summary>
    Hidden,

    /// <summary>It does not respond. It is left alone until it does.</summary>
    Hung,
    Gone,
}

/// <summary>Who has given the docked window another width.</summary>
internal enum WidthCause { User, Itself, Refused }

/// <summary>
/// Keeps the window of another program over a free place in a main window of OmniDeck. It stays a window of its own: only its place,
/// its size, whether it is minimised, and its place in the order of the windows are changed. This class knows nothing about widths
/// that are wanted; it reports what the window does and is told where the place is.
/// </summary>
internal sealed class DockedWindow : IDisposable
{
    /// <summary>Much less than the second within which a covered window has to come back.</summary>
    private static readonly TimeSpan Watch = TimeSpan.FromMilliseconds(150);

    /// <summary>A window that keeps another size for so long has decided on it.</summary>
    private const long Quiet = 250;

    /// <summary>For minimising and restoring, which Windows animates.</summary>
    private const long Slow = 1200;

    private readonly Window _host;
    private readonly IntPtr _own;
    private readonly IntPtr _window;
    private readonly int _process;
    private readonly Func<PixelRect?> _place;
    private readonly OtherWindow.WindowEvent _handler; // kept here, or it would be collected while Windows still calls it
    private readonly List<IntPtr> _hooks = [];
    private readonly DispatcherTimer _watch;
    private readonly DispatcherTimer _soon;
    private readonly DispatcherTimer _order;

    private bool _wanted = true; // on screen, as long as nobody has put it away
    private long _wantedSince = Environment.TickCount64;
    private bool _paused;
    private PixelRect? _dragged; // where the window was when the user took hold of it
    private PixelRect _frame;
    private long _frameSince;
    private readonly List<(long At, PixelRect Frame)> _seen = []; // the last changes of that frame
    private int _repeats;
    private int _border = -1;
    private bool _isOver; // an event can end the docking in the middle of the work here
    private readonly List<Request> _requests = [];

    /// <param name="Before">What the window looked like at that time.</param>
    private sealed record Request(PixelRect Frame, PixelRect Before, int Dpi, long At);

    /// <param name="place">Where the window should be, in pixels of the screen. Null while there is no such place.</param>
    public DockedWindow(Window host, WeChatWindow window, Func<PixelRect?> place)
    {
        (_host, _window, _process, _place) = (host, window.Handle, window.ProcessId, place);
        _own = new WindowInteropHelper(host).Handle;
        _handler = OnEvent;
        _watch = new DispatcherTimer(Watch, DispatcherPriority.Normal, (_, _) => Check(), host.Dispatcher);
        _soon = new DispatcherTimer(DispatcherPriority.Normal, host.Dispatcher) { Interval = TimeSpan.FromMilliseconds(30) };
        _soon.Tick += (_, _) =>
        {
            _soon.Stop();
            Check();
        };
        _order = new DispatcherTimer(DispatcherPriority.Normal, host.Dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
        _order.Tick += (_, _) =>
        {
            _order.Stop();
            Arrange();
        };
    }

    public DockedState State { get; private set; } = DockedState.Shown;

    /// <summary>The docked window has another width than its place. In pixels.</summary>
    public event Action<int, WidthCause>? WidthFound;

    /// <summary>The window is higher than its place and stays so. In pixels.</summary>
    public event Action<int>? TooHigh;

    /// <summary>The width of the invisible border at the left, in pixels. It is not the same in all versions of Windows and at all scales.</summary>
    public event Action<int>? BorderFound;

    public event Action? StateChanged;

    /// <summary>It was put away together with OmniDeck or by the user, and now somebody has opened it, for example from the taskbar.</summary>
    public event Action? CameBack;

    /// <summary>Windows does not allow OmniDeck to move it.</summary>
    public event Action? Refused;

    public void Start()
    {
        foreach (var (first, last) in new[]
                 {
                     (OtherWindow.CameToFront, OtherWindow.CameToFront), (OtherWindow.DragStarted, OtherWindow.DragEnded),
                     (OtherWindow.WasMinimized, OtherWindow.WasRestored), (OtherWindow.WasDestroyed, OtherWindow.WasHidden),
                     (OtherWindow.HasMoved, OtherWindow.HasMoved),
                 })
            _hooks.Add(OtherWindow.Watch(first, last, _process, _handler));
        _host.LocationChanged += OnHostMoved;
        _host.SizeChanged += OnHostMoved;
        _host.StateChanged += OnHostState;
        _host.IsVisibleChanged += OnHostVisible;
        _host.Activated += OnHostActivated;
        HwndSource.FromHwnd(_own)?.AddHook(OnHostMessage);
        if (IsHostAway) PutAway();
        else
        {
            OtherWindow.ShowNormal(_window);
            Fit();
            ArrangeAnew();
        }
        if (!_isOver) _watch.Start();
    }

    public void Dispose()
    {
        _isOver = true;
        _watch.Stop();
        _soon.Stop();
        _order.Stop();
        foreach (var hook in _hooks) OtherWindow.StopWatching(hook);
        _hooks.Clear();
        _host.LocationChanged -= OnHostMoved;
        _host.SizeChanged -= OnHostMoved;
        _host.StateChanged -= OnHostState;
        _host.IsVisibleChanged -= OnHostVisible;
        _host.Activated -= OnHostActivated;
        HwndSource.FromHwnd(_own)?.RemoveHook(OnHostMessage);
    }

    /// <summary>While true the window is minimised, although OmniDeck is on screen.</summary>
    public bool IsPaused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            if (value) PutAway();
            else if (!IsHostAway) BringBack();
        }
    }

    /// <summary>Opens the window again after the user has minimised it.</summary>
    public void BringBack()
    {
        Want(true);
        if (OtherWindow.IsMinimized(_window)) OtherWindow.ShowNormal(_window);
        Fit();
        ArrangeAnew();
    }

    private void PutAway()
    {
        Want(false);
        if (OtherWindow.IsShown(_window) && !OtherWindow.IsMinimized(_window)) OtherWindow.Minimize(_window);
    }

    private void Want(bool shown)
    {
        if (_wanted == shown) return;
        (_wanted, _wantedSince) = (shown, Environment.TickCount64);
    }

    // ---- What happens to OmniDeck ----

    private bool IsHostAway => !_host.IsVisible || _host.WindowState == WindowState.Minimized;

    private void OnHostMoved(object? sender, EventArgs e) => Fit();

    private void OnHostState(object? sender, EventArgs e) => FollowHost();

    private void OnHostVisible(object sender, DependencyPropertyChangedEventArgs e) => FollowHost();

    private void FollowHost()
    {
        if (_paused) return;
        if (IsHostAway) PutAway();
        else if (!_wanted && State != DockedState.Minimized) BringBack();
        else
        {
            Want(true);
            Fit();
        }
    }

    private void OnHostActivated(object? sender, EventArgs e)
    {
        _ignored.Clear();
        ArrangeAnew();
    }

    // ---- What the window does ----

    private void OnEvent(IntPtr hook, uint what, IntPtr window, int item, int child, uint thread, uint time)
    {
        if (window != _window || item != 0) return;
        switch (what)
        {
            case OtherWindow.CameToFront:
                _ignored.Clear();
                ArrangeAnew();
                break;
            case OtherWindow.DragStarted:
                _dragged = FrameBefore(time);
                break;
            case OtherWindow.DragEnded:
                EndDrag();
                break;
            default:
                if (!_soon.IsEnabled) _soon.Start();
                break;
        }
    }

    /// <summary>
    /// Where the window was at that time. When OmniDeck was busy, it learns of the start of a pull only after the window has got its new
    /// size, and what it sees now is not what the window looked like before.
    /// </summary>
    private PixelRect FrameBefore(uint time)
    {
        var at = Environment.TickCount64 - unchecked((uint)Environment.TickCount - time);
        var last = _seen.FindLastIndex(s => s.At < at);
        return last >= 0 ? _seen[last].Frame : OtherWindow.Frame(_window);
    }

    /// <summary>
    /// The user has pulled at an edge of the window, which gives a new width, or has moved it, and then it goes back to its place.
    /// Pulling at an edge leaves the opposite one where it was.
    /// </summary>
    private void EndDrag()
    {
        if (_dragged is not { } before) return;
        _dragged = null;
        var now = OtherWindow.Frame(_window);
        _requests.Clear();
        var isPulled = Math.Abs(now.Width - before.Width) > 1 && (Math.Abs(now.X - before.X) <= 1 || Math.Abs(now.Right - before.Right) <= 1);
        if (isPulled && !OtherWindow.IsMaximized(_window)) WidthFound?.Invoke(now.Width, WidthCause.User);
        Fit();
    }

    private void Check()
    {
        if (_isOver) return;
        if (!OtherWindow.Exists(_window) || OtherWindow.ProcessOf(_window) != _process)
        {
            _watch.Stop();
            Enter(DockedState.Gone);
            return;
        }
        var recent = Environment.TickCount64 - _wantedSince < Slow;
        var minimized = OtherWindow.IsMinimized(_window);
        if (!OtherWindow.IsShown(_window)) Enter(DockedState.Hidden);
        else if (OtherWindow.IsHung(_window)) Enter(DockedState.Hung);
        else if (!_wanted)
        {
            if (!minimized && !recent) CameBack?.Invoke();
        }
        else if (minimized)
        {
            if (!recent) Enter(DockedState.Minimized);
        }
        else
        {
            if (State != DockedState.Shown) _tries = 0;
            Enter(DockedState.Shown);
            if (_dragged is not null || (OtherWindow.IsMouseDown && OtherWindow.Foreground() == _window)) return; // the user is not to be disturbed
            CheckSize();
            if (!_order.IsEnabled) Arrange();
        }
    }

    private void Enter(DockedState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke();
    }

    // ---- Place and size ----

    /// <summary>Asks the window to go to its place. Whether it has done so shows later.</summary>
    public void Fit()
    {
        if (_isOver || _dragged is not null || !_wanted || State is DockedState.Hung or DockedState.Gone) return;
        if (OtherWindow.IsMinimized(_own) || OtherWindow.IsMinimized(_window) || !OtherWindow.IsShown(_window)) return;
        if (_place() is not { Width: > 0, Height: > 0 } place) return;
        if (OtherWindow.IsMaximized(_window)) // it reports its next change, and that leads here again
        {
            OtherWindow.ShowNormal(_window);
            return;
        }
        var now = Environment.TickCount64;
        var frame = OtherWindow.Frame(_window);
        if (frame == place && (_requests.Count == 0 || _requests[^1].Frame == place)) return;
        _requests.RemoveAll(r => now - r.At > Quiet * 2);
        _requests.Add(new Request(place, frame, OtherWindow.DpiOf(_window), now));
        if (!OtherWindow.MoveTo(_window, place) && Marshal.GetLastPInvokeError() == 5) Refused?.Invoke();
    }

    /// <summary>
    /// The window follows a request a moment later, so another size than the one asked for means nothing at first. It has decided on a
    /// size of its own when it stands where it was asked to stand, or when it does not change any more.
    /// </summary>
    private void CheckSize()
    {
        if (OtherWindow.IsMaximized(_window))
        {
            OtherWindow.ShowNormal(_window);
            return;
        }
        if (OtherWindow.Border(_window).Left is var border && border != _border) BorderFound?.Invoke(_border = border);
        if (_place() is not { Width: > 0, Height: > 0 } place) return;
        var now = Environment.TickCount64;
        var frame = OtherWindow.Frame(_window);
        if (frame != _frame)
        {
            (_frame, _frameSince) = (frame, now);
            _seen.Add((now, frame));
            if (_seen.Count > 20) _seen.RemoveAt(0);
        }
        if (frame == place)
        {
            _repeats = 0;
            // It stands where it should without having been asked, for example after a pull at the left edge. What it does next is its own wish.
            if (_requests.Count == 0 || _requests[^1].Frame != place) _requests.Add(new Request(place, frame, OtherWindow.DpiOf(_window), now));
            return;
        }
        if (_requests.Count == 0 || _requests[^1].Frame != place)
        {
            Fit();
            return;
        }

        var asked = _requests[^1];
        var isQuiet = now - _frameSince >= Quiet && now - asked.At >= Quiet;
        var isOnItsWay = _requests.Any(r => now - r.At < Quiet * 2 && (r.Before == frame || (r != asked && r.Frame == frame)));
        var hasAnswered = frame.X == place.X && frame.Y == place.Y && frame.Width != place.Width && !isOnItsWay;
        if (!isQuiet && !hasAnswered)
        {
            if (!_soon.IsEnabled) _soon.Start();
            return;
        }
        // On a screen with another scale a window changes its size by itself, but that is not what it wants.
        if (OtherWindow.DpiOf(_window) != asked.Dpi) AskAgain();
        else if (frame.Width != place.Width)
            WidthFound?.Invoke(frame.Width, asked.Frame.Width < asked.Before.Width && frame.Width > place.Width ? WidthCause.Refused : WidthCause.Itself);
        else if (frame.Height > place.Height && _repeats >= 2) TooHigh?.Invoke(frame.Height);
        else AskAgain();
    }

    /// <summary>At first at once, later less and less often: the window may have a reason to be elsewhere.</summary>
    private void AskAgain()
    {
        if (Environment.TickCount64 - _requests[^1].At < Quiet * Math.Min(_repeats, 20)) return;
        _repeats++;
        _requests.Clear();
        Fit();
    }

    // ---- Order of the windows ----

    private const int MostTries = 12;
    private const long Rest = 3000;
    private readonly HashSet<IntPtr> _ignored = []; // windows that stay in front whatever OmniDeck does
    private int _tries;
    private long _restUntil;
    private bool _letUp;

    private void ArrangeAnew()
    {
        (_tries, _restUntil) = (0, 0);
        Arrange();
    }

    private bool CanArrange => !_isOver && _wanted && State == DockedState.Shown && !IsHostAway && OtherWindow.CanBeSeen(_window) && !OtherWindow.IsHung(_window);

    /// <summary>Does the next step towards the order that <see cref="WindowOrder"/> wants, if there is one.</summary>
    private void Arrange()
    {
        if (!CanArrange || Environment.TickCount64 < _restUntil) return;
        var foreground = OtherWindow.RootOwner(OtherWindow.Foreground());
        var front = foreground == _own ? WindowKind.Own : foreground == _window ? WindowKind.Docked : WindowKind.Other;
        var order = Order();
        var steps = WindowOrder.Next(order, front, _window, _own);
        if (steps.Count == 0)
        {
            _tries = 0;
            return;
        }
        if (++_tries > MostTries)
        {
            _tries = 0;
            if (WindowOrder.Look(order, front).IsTogether) _ignored.Add(order.Find(w => w.Kind == WindowKind.Other).Window);
            else
            {
                _restUntil = Environment.TickCount64 + Rest;
                if (front == WindowKind.Own) LetUp(); // rather without the docked window than not at all
            }
            return;
        }
        foreach (var (window, behind) in steps)
            if (window != _window) OtherWindow.PutOwnBehind(window, behind);
            else if (behind == IntPtr.Zero) OtherWindow.Raise(window);
            else OtherWindow.PutBehind(window, behind);
        _order.Start();
    }

    /// <summary>
    /// What can be seen, from the front to the back, without the windows that are in front of everything, such as menus and hints.
    /// The docked window is missing when it is one of those.
    /// </summary>
    private List<(IntPtr Window, WindowKind Kind)> Order()
    {
        var order = new List<(IntPtr, WindowKind)>();
        foreach (var window in OtherWindow.All())
        {
            if (_ignored.Contains(window) || !OtherWindow.CanBeSeen(window) || OtherWindow.IsTopmost(window)) continue;
            if (window == _window) order.Add((window, WindowKind.Docked));
            else if (window == _own) order.Add((window, WindowKind.Own));
            else if (OtherWindow.RootOwner(window) is var root && root == _own) order.Add((window, WindowKind.Dialog));
            else if (root != _window) order.Add((window, WindowKind.Other));
        }
        return order;
    }

    private bool IsInFrontOfOwn
    {
        get
        {
            for (var w = OtherWindow.Before(_own); w != IntPtr.Zero; w = OtherWindow.Before(w))
                if (w == _window) return true;
            return false;
        }
    }

    private const int PlaceWillChange = 0x0046, KeepsOrder = 0x4, IsAlone = 0x200;

    [StructLayout(LayoutKind.Sequential)]
    private struct PlaceChange { public IntPtr Window, After; public int X, Y, Width, Height, Flags; }

    /// <summary>
    /// A click on OmniDeck would put it in front of the docked window for a moment. It goes right behind it instead, and
    /// <see cref="Arrange"/> then brings both forward, so nothing is ever seen without the docked window. A click on a dialog brings
    /// OmniDeck forward too, right behind the dialog. The steps of <see cref="Arrange"/> move one window alone and are left as they are.
    /// </summary>
    private IntPtr OnHostMessage(IntPtr own, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message != PlaceWillChange || _letUp || !CanArrange || Environment.TickCount64 < _restUntil) return IntPtr.Zero;
        var change = Marshal.PtrToStructure<PlaceChange>(l);
        var comesForward = change.After == IntPtr.Zero || ((change.Flags & IsAlone) == 0 && change.After > 0 && OtherWindow.RootOwner(change.After) == _own);
        if (!comesForward || (change.Flags & KeepsOrder) != 0 || !IsInFrontOfOwn) return IntPtr.Zero;
        change.After = _window;
        Marshal.StructureToPtr(change, l, false);
        return IntPtr.Zero;
    }

    /// <summary>The docked window does not come forward. OmniDeck must not stay behind other programs because of it.</summary>
    private void LetUp()
    {
        _letUp = true;
        OtherWindow.RaiseOwn(_own);
        _letUp = false;
    }
}
