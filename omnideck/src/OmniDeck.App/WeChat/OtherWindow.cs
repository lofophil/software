using System.Runtime.InteropServices;
using OmniDeck.Core.WeChat;
using OmniDeck.Core.Workspaces;
using LayoutKind = System.Runtime.InteropServices.LayoutKind;

namespace OmniDeck.App.WeChat;

/// <summary>
/// Everything OmniDeck does with a window of another program: see where it is, move and size it, minimise it, and change its place in
/// the order of the windows. Its title, its content and its style are never read or changed. No call here waits for the other
/// program, so one that does not respond cannot hold up OmniDeck.
/// </summary>
internal static class OtherWindow
{
    // ---- Looking ----

    public static bool Exists(IntPtr window) => IsWindow(window);
    public static bool IsShown(IntPtr window) => IsWindowVisible(window);
    public static bool IsMinimized(IntPtr window) => IsIconic(window);
    public static bool IsMaximized(IntPtr window) => IsZoomed(window);
    public static bool IsHung(IntPtr window) => IsHungAppWindow(window);
    public static bool IsTopmost(IntPtr window) => (GetWindowLong(window, ExtendedStyle) & TopmostStyle) != 0;
    public static int DpiOf(IntPtr window) => GetDpiForWindow(window) is > 0 and var dpi ? dpi : 96;

    public static int ProcessOf(IntPtr window)
    {
        _ = GetWindowThreadProcessId(window, out var process);
        return process;
    }

    /// <summary>The next window in front of this one, or zero.</summary>
    public static IntPtr Before(IntPtr window) => GetWindow(window, 3);

    public static IntPtr Foreground() => GetForegroundWindow();

    /// <summary>
    /// The window a dialog belongs to in the end, or the window itself. GetAncestor finds the owner of popups only, and dialogs with
    /// an ordinary frame, such as the settings, are none.
    /// </summary>
    public static IntPtr RootOwner(IntPtr window)
    {
        for (var i = 0; i < 32 && GetWindow(window, 4 /* owner */) is var owner && owner != IntPtr.Zero; i++) window = owner;
        return window;
    }

    /// <summary>A top-level window that a user would call one: it has a frame that can be pulled and belongs to no other window.</summary>
    public static bool IsMainKind(IntPtr window) =>
        GetWindow(window, 4 /* owner */) == IntPtr.Zero
        && (GetWindowLong(window, Style) & SizeableStyle) != 0
        && (GetWindowLong(window, ExtendedStyle) & ToolStyle) == 0;

    /// <summary>Something can be seen of it. Programs leave many windows open that are empty or kept out of sight by Windows.</summary>
    public static bool CanBeSeen(IntPtr window) =>
        IsWindowVisible(window) && !IsIconic(window)
        && !(DwmGetWindowAttribute(window, Cloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
        && Bounds(window) is { Width: > 1, Height: > 1 };

    /// <summary>With the invisible border.</summary>
    public static PixelRect Bounds(IntPtr window) => GetWindowRect(window, out var r) ? r.ToPixels() : default;

    /// <summary>What the user sees of it, without the invisible border.</summary>
    public static PixelRect Frame(IntPtr window) =>
        DwmGetWindowAttribute(window, VisibleFrame, out Int4 r, Marshal.SizeOf<Int4>()) == 0 ? r.ToPixels() : Bounds(window);

    /// <summary>The invisible border on each side. Windows lets it be pulled, but does not draw it.</summary>
    public static (int Left, int Top, int Right, int Bottom) Border(IntPtr window)
    {
        var (all, seen) = (Bounds(window), Frame(window));
        var border = (Left: seen.X - all.X, Top: seen.Y - all.Y, Right: all.Right - seen.Right, Bottom: all.Bottom - seen.Bottom);
        return border is { Left: >= 0 and < 64, Top: >= 0 and < 64, Right: >= 0 and < 64, Bottom: >= 0 and < 64 } ? border : default;
    }

    public static IEnumerable<IntPtr> All()
    {
        var found = new List<IntPtr>();
        EnumWindows((window, _) =>
        {
            found.Add(window);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // ---- Moving. Each call only leaves a request with the other program. ----

    /// <summary>Puts the visible part of the window exactly here.</summary>
    /// <returns>False when Windows does not allow it, for example because the other program runs as administrator.</returns>
    public static bool MoveTo(IntPtr window, PixelRect frame)
    {
        var (left, top, right, bottom) = Border(window);
        return SetWindowPos(window, IntPtr.Zero, frame.X - left, frame.Y - top, frame.Width + left + right, frame.Height + top + bottom,
            NoOrder | NoActivate | NoWait);
    }

    public static void Minimize(IntPtr window) => ShowWindowAsync(window, 7 /* minimised, not active */);

    /// <summary>Neither minimised nor maximised any more, without giving it the keyboard.</summary>
    public static void ShowNormal(IntPtr window) => ShowWindowAsync(window, 4);

    /// <summary>
    /// In front of all ordinary windows. A program in the background may not do that directly, but it may be in front of everything for a
    /// moment. Both requests are left together, so the window cannot stay in front of everything.
    /// </summary>
    public static void Raise(IntPtr window)
    {
        SetWindowPos(window, Topmost, 0, 0, 0, 0, OnlyOrder | NoWait);
        SetWindowPos(window, NotTopmost, 0, 0, 0, 0, OnlyOrder | NoWait);
    }

    /// <summary>Shows the user which window it is.</summary>
    public static void Present(IntPtr window)
    {
        if (IsIconic(window)) ShowNormal(window);
        Raise(window);
    }

    /// <summary>
    /// The user wants to go on working in it. Windows allows this only while OmniDeck is the program in use. Nothing is typed or clicked
    /// in the window.
    /// </summary>
    public static void Activate(IntPtr window)
    {
        if (IsHungAppWindow(window)) return; // it could not answer, and OmniDeck would wait for it
        Present(window);
        SetForegroundWindow(window);
    }

    /// <summary>Behind an ordinary window. One that was in front of everything is an ordinary one then too.</summary>
    public static void PutBehind(IntPtr window, IntPtr other) => SetWindowPos(window, other, 0, 0, 0, 0, OnlyOrder | NoWait);

    /// <summary>For windows of OmniDeck. The dialogs of the window stay where they are.</summary>
    public static void PutOwnBehind(IntPtr own, IntPtr other) => SetWindowPos(own, other, 0, 0, 0, 0, OnlyOrder | NoOwner);

    /// <summary>For a window of OmniDeck, in front of all ordinary windows. Its dialogs come along and stay in front of it.</summary>
    public static void RaiseOwn(IntPtr own) => SetWindowPos(own, IntPtr.Zero, 0, 0, 0, 0, OnlyOrder);

    // ---- The place it had ----

    public static WindowPlace PlaceOf(IntPtr window, int process, long started)
    {
        var data = new Placement { Length = Marshal.SizeOf<Placement>() };
        GetWindowPlacement(window, ref data);
        var show = data.Show is 2 or 3 ? data.Show : 1;
        return new WindowPlace(window, process, started, show, data.Flags, data.Normal.ToPixels(), Bounds(window), IsTopmost(window));
    }

    /// <summary>A hidden window, for example one whose program is in the notification area, stays hidden.</summary>
    public static void PutBack(WindowPlace place)
    {
        var window = (IntPtr)place.Handle;
        var data = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(window, ref data)) return;
        data.Flags = (place.Flags & 2 /* maximised before it was minimised */) | 4 /* do not wait */;
        data.Show = !IsWindowVisible(window) ? 0 : place.Show switch { 2 => 7, 3 => 3, _ => 4 };
        data.Normal = Int4.From(place.Normal);
        SetWindowPlacement(window, ref data);
        if (place.Show == 1) PutBounds(place);
        SetWindowPos(window, place.Topmost ? Topmost : NotTopmost, 0, 0, 0, 0, OnlyOrder | NoWait);
    }

    /// <summary>A window that moves to a screen with another scale changes its size, so it is asked a second time.</summary>
    public static void PutBounds(WindowPlace place) => SetWindowPos((IntPtr)place.Handle, IntPtr.Zero,
        place.Bounds.X, place.Bounds.Y, place.Bounds.Width, place.Bounds.Height, NoOrder | NoActivate | NoWait);

    // ---- Being told ----

    /// <summary>Called on the thread that has asked for it. Nothing is loaded into the other program.</summary>
    public delegate void WindowEvent(IntPtr hook, uint what, IntPtr window, int item, int child, uint thread, uint time);

    public const uint CameToFront = 0x0003, DragStarted = 0x000A, DragEnded = 0x000B, WasMinimized = 0x0016, WasRestored = 0x0017,
        WasDestroyed = 0x8001, WasShown = 0x8002, WasHidden = 0x8003, HasMoved = 0x800B;

    public static IntPtr Watch(uint first, uint last, int process, WindowEvent handler) =>
        SetWinEventHook(first, last, IntPtr.Zero, handler, process, 0, 0 /* out of the other program */);

    public static void StopWatching(IntPtr hook) => UnhookWinEvent(hook);

    /// <summary>The left button of the mouse is down.</summary>
    public static bool IsMouseDown => GetAsyncKeyState(1) < 0;

    /// <summary>Where the mouse was, in pixels of the screen, when the message being handled now was made.</summary>
    public static System.Windows.Point MouseOfLastMessage
    {
        get
        {
            var at = GetMessagePos();
            return new System.Windows.Point((short)(at & 0xFFFF), (short)(at >> 16)); // screens at the left have places below zero
        }
    }

    // ---- Windows ----

    private const int Style = -16, ExtendedStyle = -20, SizeableStyle = 0x00040000, ToolStyle = 0x80, TopmostStyle = 0x8;
    private const int VisibleFrame = 9, Cloaked = 14;
    private const uint NoSize = 0x1, NoMove = 0x2, NoOrder = 0x4, NoActivate = 0x10, NoOwner = 0x200, NoWait = 0x4000, OnlyOrder = NoSize | NoMove | NoActivate;
    private static readonly IntPtr Topmost = -1, NotTopmost = -2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Int4
    {
        public int Left, Top, Right, Bottom;
        public readonly PixelRect ToPixels() => new(Left, Top, Right - Left, Bottom - Top);
        public static Int4 From(PixelRect r) => new() { Left = r.X, Top = r.Y, Right = r.Right, Bottom = r.Bottom };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement { public int Length, Flags, Show, MinX, MinY, MaxX, MaxY; public Int4 Normal; }

    private delegate bool WindowCallback(IntPtr window, IntPtr data);

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsHungAppWindow(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr window, out Int4 rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPlacement(IntPtr window, ref Placement placement);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WindowEvent handler, int process, uint thread, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetMessagePos();
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Int4 value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
