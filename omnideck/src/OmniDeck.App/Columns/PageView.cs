using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Web.WebView2.Wpf;
using OmniDeck.App.Shell;

namespace OmniDeck.App.Columns;

/// <summary>A web page that does not go farther than the columns do. Its own size stays the same, only the part beyond is not drawn.</summary>
internal sealed class PageView : WebView2
{
    private int? _visible;

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        CutOff(rcBoundingBox);
        base.OnWindowPositionChanged(rcBoundingBox);
    }

    private void CutOff(Rect page)
    {
        var end = Window.GetWindow(this) is MainWindow window ? window.PagesEnd : double.PositiveInfinity;
        int? visible = page.Right > end ? Math.Max(0, (int)Math.Round(end - page.Left)) : null;
        if (visible == _visible || Handle == IntPtr.Zero) return;
        _visible = visible;
        // Windows owns the region from now on. Without one everything is drawn.
        SetWindowRgn(Handle, visible is { } width ? CreateRectRgn(0, 0, width, short.MaxValue) : IntPtr.Zero, true);
    }

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr window, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
}
