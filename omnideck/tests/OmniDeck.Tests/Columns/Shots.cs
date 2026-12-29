using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OmniDeck.Tests.Columns;

/// <summary>Saves pictures for a human to check when OMNIDECK_SHOTS names a folder. Otherwise does nothing.</summary>
internal static class Shots
{
    private static string? Folder => Environment.GetEnvironmentVariable("OMNIDECK_SHOTS");

    /// <summary>The WPF part of a window. Web pages are separate system windows and stay blank.</summary>
    public static void Save(Window window, string name)
    {
        if (Folder is null) return;
        window.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(window);
        var bitmap = new RenderTargetBitmap((int)(window.ActualWidth * dpi.DpiScaleX), (int)(window.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(window);
        Write(bitmap, name);
    }

    /// <summary>
    /// The window as it is on screen, web pages included. No picture is made while a window of another program lies over it: that could
    /// be anything the user is working with, for example the real WeChat.
    /// </summary>
    public static void Screen(Window window, string name)
    {
        if (Folder is null) return;
        if (WeChat.Native.StrangerOver(new WindowInteropHelper(window).Handle) is { } stranger)
        {
            Console.WriteLine($"No picture {name}: {stranger} lies over the window.");
            return;
        }
        GetWindowRect(new WindowInteropHelper(window).Handle, out var r);
        var (width, height) = (r.Right - r.Left, r.Bottom - r.Top);
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var previous = SelectObject(memory, bitmap);
        BitBlt(memory, 0, 0, width, height, screen, r.Left, r.Top, 0x00CC0020 /* SRCCOPY */);
        SelectObject(memory, previous);
        Write(Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()), name);
        DeleteObject(bitmap);
        DeleteDC(memory);
        ReleaseDC(IntPtr.Zero, screen);
    }

    /// <summary>
    /// What Windows shows of the window around an element, even while other windows cover it.
    /// Also returns the place of the element's corner in the picture.
    /// </summary>
    public static (BitmapSource Picture, Point Corner) Capture(FrameworkElement element)
    {
        var window = ((HwndSource)PresentationSource.FromVisual(element)).Handle;
        GetWindowRect(window, out var r);
        var (width, height) = (r.Right - r.Left, r.Bottom - r.Top);
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var previous = SelectObject(memory, bitmap);
        var done = PrintWindow(window, memory, 2 /* PW_RENDERFULLCONTENT */);
        SelectObject(memory, previous);
        var picture = new FormatConvertedBitmap(
            Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()), PixelFormats.Bgr32, null, 0);
        DeleteObject(bitmap);
        DeleteDC(memory);
        ReleaseDC(IntPtr.Zero, screen);
        Assert.IsTrue(done, "Windows gave no picture of the window");
        return (picture, element.PointToScreen(new Point()) - new Vector(r.Left, r.Top));
    }

    public static void Write(BitmapSource bitmap, string name)
    {
        if (Folder is null) return;
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var file = File.Create(Path.Combine(Directory.CreateDirectory(Folder).FullName, name + ".png"));
        encoder.Save(file);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect4 { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect4 rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, int op);
}
