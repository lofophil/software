using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using OmniPilot.Core.Screen;

namespace OmniPilot.Assist.Screen;

/// <summary>盖住全部屏幕的半透明窗口，拖动选出区域，按 Esc 取消。位置一律用物理像素，适合缩放不同的多块屏幕。</summary>
internal sealed class RegionPicker : Window
{
    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X, Y; }
    [DllImport("user32")] private static extern int GetCursorPos(out Pt p);
    [DllImport("user32")] private static extern int SetWindowPos(nint h, nint after, int x, int y, int w, int ht, uint flags);

    private readonly PixelRect _all = VirtualDesktop.Current().Bounds;
    private readonly TaskCompletionSource<PixelRect?> _done = new();
    private readonly Border _box = new() { BorderBrush = Brushes.White, BorderThickness = new(2), Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private PixelPoint? _from;

    private RegionPicker(string hint)
    {
        (WindowStyle, AllowsTransparency, ResizeMode, ShowInTaskbar, Topmost, Cursor) = (WindowStyle.None, true, ResizeMode.NoResize, false, true, Cursors.Cross);
        Background = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0));
        Title = hint;
        var text = new Border { Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x20, 0x20, 0x20)), CornerRadius = new(8), Padding = new(18, 10, 18, 10), Margin = new(0, 40, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = hint, Foreground = Brushes.White, FontSize = 16, FontFamily = new("Microsoft YaHei UI, Segoe UI") } };
        Content = new Grid { Children = { _box, text } };
        SourceInitialized += (_, _) => Cover();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Cover);
        Loaded += (_, _) =>
        {
            Cover();
            // 提示放在鼠标所在的屏幕
            var m = VirtualDesktop.Current().MonitorOf(Cursor_()).Bounds;
            var p = PointFromScreen(new(m.X + m.Width / 2.0, m.Y));
            text.Margin = new(Math.Max(0, p.X - text.ActualWidth / 2), p.Y + 40, 0, 0);
            Activate();
        };
        Closed += (_, _) => _done.TrySetResult(null);
    }

    private void Cover() => _ = SetWindowPos(new WindowInteropHelper(this).Handle, -1, _all.X, _all.Y, _all.Width, _all.Height, 0x10);
    private static PixelPoint Cursor_() { _ = GetCursorPos(out var p); return new(p.X, p.Y); }

    [DllImport("user32")] private static extern uint GetMessagePos();
    /// <summary>按下或松开那一刻的位置。处理消息时鼠标可能已经移开，不能用现在的位置。</summary>
    private static PixelPoint Pressed() { var p = GetMessagePos(); return new((short)(p & 0xFFFF), (short)(p >> 16)); }

    internal static PixelRect Between(PixelPoint a, PixelPoint b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { _from = Pressed(); CaptureMouse(); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_from is not { } f) return;
        var r = Between(f, Cursor_());
        var (a, b) = (PointFromScreen(new(r.X, r.Y)), PointFromScreen(new(r.Right, r.Bottom)));
        (_box.Margin, _box.Width, _box.Height, _box.Visibility) = (new(a.X, a.Y, 0, 0), Math.Max(0, b.X - a.X), Math.Max(0, b.Y - a.Y), Visibility.Visible);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_from is not { } f) return;
        var r = Between(f, Pressed());
        ReleaseMouseCapture();
        _from = null;
        if (r.Width < 8 || r.Height < 8) { _box.Visibility = Visibility.Collapsed; return; } // 只是点了一下，重新选
        _done.TrySetResult(r);
        Close();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) => Close();
    protected override void OnKeyDown(KeyEventArgs e) { if (e.Key == Key.Escape) Close(); }

    /// <summary>截图前先把本软件的窗口藏起来，选完再显示。取消时返回 null。</summary>
    public static async Task<PixelRect?> PickAsync(string hint)
    {
        var mine = Application.Current.Windows.OfType<UI.ThemedWindow>().Where(w => w.IsVisible).ToList();
        foreach (var w in mine) w.Hide();
        try
        {
            var p = new RegionPicker(hint);
            p.Show();
            var r = await p._done.Task;
            await Task.Delay(120); // 等窗口从屏幕上消失
            return r;
        }
        finally { foreach (var w in mine) w.Show(); }
    }
}
