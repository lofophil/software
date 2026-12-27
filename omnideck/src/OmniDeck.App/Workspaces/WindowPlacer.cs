using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using OmniDeck.Core.Workspaces;
using LayoutKind = System.Runtime.InteropServices.LayoutKind;

namespace OmniDeck.App.Workspaces;

/// <summary>
/// Puts a window where it was, reports when it has moved, and brings it back when its screen is gone.
/// Works in physical pixels, because screens can have different scaling.
/// </summary>
internal sealed class WindowPlacer
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);
    private readonly Window _window;
    private readonly DispatcherTimer _settled = new() { Interval = SaveDelay };

    /// <param name="bounds">Null keeps the start position of the window.</param>
    /// <param name="moved">Called once the window has stopped moving, and when it first appears.</param>
    public WindowPlacer(Window window, PixelRect? bounds, bool maximized, Action moved)
    {
        _window = window;
        if (bounds is { } place) window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.SourceInitialized += (_, _) =>
        {
            if (bounds is { } saved) MoveTo(ScreenRule.Fit(saved, Screens()));
            if (maximized) window.WindowState = WindowState.Maximized;
        };
        _settled.Tick += (_, _) => Flush();
        window.Loaded += (_, _) => moved();
        window.LocationChanged += (_, _) => Restart();
        window.SizeChanged += (_, _) => Restart();
        window.StateChanged += (_, _) => Restart();
        window.Closing += (_, _) => Flush();
        window.Closed += (_, _) => _settled.Stop();

        void Restart()
        {
            if (!window.IsLoaded) return;
            _settled.Stop();
            _settled.Start();
        }

        void Flush()
        {
            if (!_settled.IsEnabled) return;
            _settled.Stop();
            moved();
        }
    }

    /// <summary>All screens right now. Tests replace this to take a screen away.</summary>
    internal static Func<IReadOnlyList<ScreenArea>> Screens { get; set; } = ReadScreens;

    private IntPtr Handle => new WindowInteropHelper(_window).Handle;

    public bool IsMaximized
    {
        get
        {
            var placement = Placement();
            return placement.ShowCommand == ShowMaximized
                   || (placement.ShowCommand == ShowMinimized && (placement.Flags & RestoreToMaximized) != 0);
        }
    }

    /// <summary>Position and size the window has, or will have again when it is no longer maximised or minimised.</summary>
    public PixelRect Bounds
    {
        get
        {
            var placement = Placement();
            if (placement.ShowCommand is not (ShowMaximized or ShowMinimized) && GetWindowRect(Handle, out var now)) return now.ToPixels();
            var (dx, dy) = PlacementOrigin();
            var normal = placement.Normal.ToPixels();
            return normal with { X = normal.X + dx, Y = normal.Y + dy };
        }
    }

    /// <summary>For a window whose place is not saved.</summary>
    public static void CheckScreens(Window window) => new WindowPlacer(window).CheckScreens();

    private WindowPlacer(Window window) => _window = window;

    /// <summary>
    /// Moves the window back into view when no screen shows enough of its title bar. A hidden one has to wait until it is shown
    /// again, because Windows would show a maximised window as soon as it gets a new place.
    /// </summary>
    public void CheckScreens()
    {
        _window.IsVisibleChanged -= CheckWhenShown;
        if (!_window.IsVisible)
        {
            _window.IsVisibleChanged += CheckWhenShown;
            return;
        }
        var screens = Screens();
        var bounds = Bounds;
        var target = ScreenRule.Fit(bounds, screens);
        if (target != bounds) MoveTo(target);
    }

    private void CheckWhenShown(object sender, DependencyPropertyChangedEventArgs e) => _window.Dispatcher.InvokeAsync(CheckScreens);

    private void MoveTo(PixelRect to)
    {
        var placement = Placement();
        if (placement.ShowCommand is ShowMaximized or ShowMinimized)
        {
            var (dx, dy) = PlacementOrigin();
            placement.Normal = new Int4 { Left = to.X - dx, Top = to.Y - dy, Right = to.Right - dx, Bottom = to.Bottom - dy };
            SetWindowPlacement(Handle, ref placement);
            return;
        }
        // On the way to a screen with another scale the window is resized once by the system, so the size is set again.
        for (var i = 0; i < 2; i++) SetWindowPos(Handle, IntPtr.Zero, to.X, to.Y, to.Width, to.Height, NoZOrder | NoActivate);
    }

    /// <summary>Saved placements count from the usable corner of the primary screen instead of its real corner.</summary>
    private static (int X, int Y) PlacementOrigin()
    {
        var primary = ReadScreens().FirstOrDefault(s => s.Primary);
        return primary is null ? (0, 0) : (primary.Work.X, primary.Work.Y); // the primary screen starts at 0,0
    }

    private WindowPlacementData Placement()
    {
        var data = new WindowPlacementData { Length = Marshal.SizeOf<WindowPlacementData>() };
        GetWindowPlacement(Handle, ref data);
        return data;
    }

    private static IReadOnlyList<ScreenArea> ReadScreens()
    {
        var screens = new List<ScreenArea>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info)) screens.Add(new ScreenArea(info.Work.ToPixels(), (info.Flags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return screens;
    }

    private const int ShowMinimized = 2, ShowMaximized = 3, RestoreToMaximized = 2;
    private const uint NoZOrder = 0x0004, NoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct Int4
    {
        public int Left, Top, Right, Bottom;
        public readonly PixelRect ToPixels() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacementData
    {
        public int Length, Flags, ShowCommand, MinX, MinY, MaxX, MaxY;
        public Int4 Normal;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Int4 Monitor, Work; public int Flags; }

    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Int4 rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr hwnd, ref WindowPlacementData placement);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(IntPtr hwnd, ref WindowPlacementData placement);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
