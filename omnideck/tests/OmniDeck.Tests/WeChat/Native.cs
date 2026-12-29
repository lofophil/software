using System.Diagnostics;
using System.Runtime.InteropServices;
using OmniDeck.App.WeChat;

namespace OmniDeck.Tests.WeChat;

/// <summary>What the tests of docking ask Windows directly.</summary>
internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Int2 { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Int4 { public int Left, Top, Right, Bottom; }

    /// <summary>How much of a window is drawn, or -1 when nothing is cut off.</summary>
    public static int VisibleWidth(IntPtr window) => GetWindowRgnBox(window, out var box) == 0 ? -1 : box.Right - box.Left;

    public static void SendToBack(IntPtr window) => SetWindowPos(window, 1, 0, 0, 0, 0, 0x4013 /* only the order, without waiting */);

    /// <summary>Nothing that can be seen is between the two.</summary>
    public static bool IsRightBehind(IntPtr window, IntPtr front)
    {
        var seen = OtherWindow.All().Where(w => OtherWindow.CanBeSeen(w) && !OtherWindow.IsTopmost(w)).ToList();
        var at = seen.IndexOf(front);
        return at >= 0 && seen.IndexOf(window) == at + 1;
    }

    /// <summary>The program of the first window that lies over this one and is not part of any test, or null.</summary>
    public static string? StrangerOver(IntPtr window)
    {
        var place = OtherWindow.Bounds(window);
        return OtherWindow.All().TakeWhile(w => w != window)
            .Where(w => OtherWindow.CanBeSeen(w) && OtherWindow.ProcessOf(w) != Environment.ProcessId && OtherWindow.Bounds(w).Intersect(place).Area > 0)
            .Select(ProgramOf).FirstOrDefault(p => p is not ("testhost" or "OmniDeck.Tests" or "msedgewebview2"));
    }

    /// <summary>Only the name of the program, nothing of what it shows.</summary>
    public static string ProgramOf(IntPtr window)
    {
        try
        {
            using var process = Process.GetProcessById(OtherWindow.ProcessOf(window));
            return process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return "a program that has ended";
        }
    }

    /// <summary>The top-level window that a click at this place would reach.</summary>
    public static IntPtr WindowAt(int x, int y) => GetAncestor(WindowFromPoint(new Int2 { X = x, Y = y }), 2);

    /// <summary>One dot of the screen, as 0xRRGGBB.</summary>
    public static int ColorAt(int x, int y)
    {
        var screen = GetDC(IntPtr.Zero);
        var color = GetPixel(screen, x, y);
        ReleaseDC(IntPtr.Zero, screen);
        return (color & 0xFF) << 16 | (color & 0xFF00) | (color >> 16) & 0xFF;
    }

    [DllImport("user32.dll")] private static extern int GetWindowRgnBox(IntPtr window, out Int4 box);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Int2 at);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int GetPixel(IntPtr dc, int x, int y);
}
