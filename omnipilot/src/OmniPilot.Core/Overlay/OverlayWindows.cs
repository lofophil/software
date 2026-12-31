using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Interop;
using OmniPilot.Core.Screen;

namespace OmniPilot.Core.Overlay;

/// <summary>置顶、不抢焦点的窗口。带本软件标记的输入一律不接受，模型不能替用户点这里的按钮。</summary>
internal abstract class OverlayWindow : Window
{
    protected ThemeName Theme { get; }
    protected ITextCatalog T { get; }
    public nint Hwnd { get; private set; }

    protected OverlayWindow(ITextCatalog t, ThemeName theme, bool clickThrough)
    {
        T = t;
        Theme = theme;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        FontSize = 14;
        Foreground = B(ThemeKeys.Text);
        UseLayoutRounding = true;
        SourceInitialized += (_, _) =>
        {
            Hwnd = new WindowInteropHelper(this).Handle;
            int add = Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | (clickThrough ? Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED : 0);
            Native.SetWindowLongPtrW(Hwnd, Native.GWL_EXSTYLE, Native.GetWindowLongPtrW(Hwnd, Native.GWL_EXSTYLE) | add);
        };
        PreviewMouseDown += (_, e) => e.Handled |= FromSelf();
        PreviewMouseUp += (_, e) => e.Handled |= FromSelf();
        PreviewKeyDown += (_, e) => e.Handled |= FromSelf();
    }

    private static bool FromSelf() => (nuint)Native.GetMessageExtraInfo() == InputSender.Tag;

    protected Brush B(string key) => ThemePalette.Brush(key, Theme);

    protected TextBlock Label(string text, double size = 14, string color = ThemeKeys.Text, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = B(color), FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
    };

    protected Button Btn(string text, string? fill, Action click)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, fill is null ? B(ThemeKeys.Window) : B(fill));
        border.SetValue(Border.BorderBrushProperty, B(fill ?? ThemeKeys.Border));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetValue(Border.PaddingProperty, new Thickness(18, 9, 18, 9));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        border.AppendChild(content);
        var b = new Button
        {
            Content = text, Focusable = false, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 10, 0), Foreground = B(fill is null ? ThemeKeys.Text : ThemeKeys.OnAccent),
            Template = new ControlTemplate(typeof(Button)) { VisualTree = border },
        };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>浮标和确认提示条上的小按钮。fill 为 null 时有边框，为空字符串时只有文字。</summary>
    protected Button Small(string text, string? fill, Action click)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, fill is { Length: > 0 } ? B(fill) : B(ThemeKeys.Window));
        border.SetValue(Border.BorderBrushProperty, fill == "" ? Brushes.Transparent : B(fill ?? ThemeKeys.Border));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetValue(Border.PaddingProperty, fill == "" ? new Thickness(4, 4, 0, 4) : new Thickness(12, 4, 12, 4));
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var b = new Button
        {
            Content = text, FontSize = 12, Focusable = false, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Foreground = B(fill is null ? ThemeKeys.Text : fill == "" ? ThemeKeys.Accent : ThemeKeys.OnAccent), Template = new ControlTemplate(typeof(Button)) { VisualTree = border },
        };
        b.Click += (_, _) => click();
        return b;
    }

    protected static PixelPoint Pointer() { Native.GetCursorPos(out var p); return new(p.X, p.Y); }

    /// <summary>正在处理的鼠标消息发生时的位置。</summary>
    protected static PixelPoint Pressed() { var p = Native.GetMessagePos(); return new((short)(p & 0xFFFF), (short)(p >> 16)); }

    /// <summary>按物理像素放置，避免不同缩放的屏幕之间换算出错。</summary>
    public void PlaceAt(int x, int y) => Native.SetWindowPos(Hwnd, -1, x, y, 0, 0, 0x11); // NOSIZE | NOACTIVATE
    public void PlaceAt(PixelRect r) => Native.SetWindowPos(Hwnd, -1, r.X, r.Y, r.Width, r.Height, 0x10);

    public PixelRect PixelBounds
    {
        get { Native.GetWindowRect(Hwnd, out var r); return PixelRect.From(r); }
    }
}

/// <summary>
/// 目标窗口的边框，不接受鼠标。由四条窄窗口组成：用一整块和目标一样大的透明窗口时，第一次画它的时候，
/// 对方软件回答控件读取要超过 0.8 秒，大窗口第一次就会读不到控件、改用截图（AT2-01）。
/// </summary>
internal sealed class WindowBorder
{
    public const string WindowTitle = "OmniPilot border";

    private sealed class Edge : OverlayWindow
    {
        public Edge(ITextCatalog t, ThemeName theme, bool top) : base(t, theme, true)
        {
            Title = top ? WindowTitle : WindowTitle + " edge";
            (Width, Height) = (1, 1); // 放到位以前不要画出系统默认的大窗口
            if (!top) { Content = new Border { Background = B(ThemeKeys.Active) }; return; }
            var label = new Border
            {
                Background = B(ThemeKeys.Active), CornerRadius = new CornerRadius(5, 5, 0, 0), Padding = new Thickness(10, 5, 10, 5),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = Label(t["core.border"], 13, ThemeKeys.OnAccent),
            };
            Content = new Grid { Children = { label, new Border { Background = B(ThemeKeys.Active), Height = Thick, VerticalAlignment = VerticalAlignment.Bottom } } };
        }
    }

    private const int Thick = 4, Head = 28;
    private readonly Edge[] _edges;
    private readonly DispatcherTimer _timer;
    private WindowRef? _target;
    private PixelRect _last;

    public WindowBorder(ITextCatalog t, ThemeName theme)
    {
        _edges = [.. Enumerable.Range(0, 4).Select(i => new Edge(t, theme, i == 0))];
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Normal, (_, _) => Follow(), _edges[0].Dispatcher);
        _timer.Stop();
    }

    /// <summary>第一次显示以后才有。</summary>
    public IEnumerable<nint> Handles => _edges.Select(e => e.Hwnd);

    public void Attach(WindowRef? w)
    {
        _target = w;
        if (w is null) { _timer.Stop(); Show(false); return; }
        _last = default;
        Show(true);
        Follow();
        _timer.Start();
    }

    public void Close() { _timer.Stop(); foreach (var e in _edges) e.Close(); }

    private void Show(bool on) { foreach (var e in _edges) if (e.IsVisible != on) { if (on) e.Show(); else e.Hide(); } }

    private void Follow()
    {
        if (_target is null || WindowService.Get(_target.Hwnd) is not { Minimized: false } now) { Show(false); return; }
        Show(true);
        var desktop = VirtualDesktop.Current();
        var scale = desktop.MonitorOf(now.Bounds.Center).Scale;
        var r = Around(now.Bounds, scale).Intersect(desktop.Bounds); // 最大化时边框画在窗口里面
        if (r == _last || r.IsEmpty) return;
        _last = r;
        foreach (var (e, at) in _edges.Zip(Split(r, scale))) e.PlaceAt(at);
    }

    internal static PixelRect Around(PixelRect w, double scale)
    {
        int head = (int)(Head * scale), edge = (int)(Thick * scale);
        return new(w.X - edge, w.Y - head - edge, w.Width + 2 * edge, w.Height + head + 2 * edge);
    }

    /// <summary>上边（连同文字）、左、右、下。</summary>
    internal static PixelRect[] Split(PixelRect r, double scale)
    {
        int edge = (int)(Thick * scale), top = (int)(Head * scale) + edge, side = Math.Max(1, r.Height - top - edge);
        return [new(r.X, r.Y, r.Width, top), new(r.X, r.Y + top, edge, side), new(r.Right - edge, r.Y + top, edge, side), new(r.X, r.Bottom - edge, r.Width, edge)];
    }
}

/// <summary>标注：框、箭头和文字，不接受鼠标。</summary>
internal sealed class MarkWindow : OverlayWindow
{
    private readonly PixelRect _area;
    public MarkWindow(ITextCatalog t, ThemeName theme, PixelRect area, IReadOnlyList<ScreenMark> marks) : base(t, theme, true)
    {
        Title = "OmniPilot marks";
        _area = area;
        Content = new Canvas2(this, marks);
    }

    public void Place() { Show(); PlaceAt(_area); }

    private sealed class Canvas2(MarkWindow w, IReadOnlyList<ScreenMark> marks) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var color = w.B(ThemeKeys.Active);
            var pen = new Pen(color, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            foreach (var m in marks)
            {
                var r = new Rect((m.Rect.X - w._area.X) / s - 6, (m.Rect.Y - w._area.Y) / s - 6, m.Rect.Width / s + 12, m.Rect.Height / s + 12);
                dc.DrawRoundedRectangle(null, pen, r, 8, 8);

                FormattedText Text(string t, double size, FontWeight weight) => new(t, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(w.FontFamily, FontStyles.Normal, weight, FontStretches.Normal), size, w.B(ThemeKeys.OnAccent), s) { MaxTextWidth = 320 };
                var body = Text(m.Text, 17, FontWeights.Bold);
                var head = m is { Step: > 0, Total: > 0 } ? Text(w.T.Format("core.guide.step", m.Step, m.Total), 13, FontWeights.Normal) : null;
                double headH = head is null ? 0 : head.Height + 6, bw = Math.Max(body.Width, head?.Width ?? 0) + 40, bh = body.Height + headH + 28;
                // 默认放右下方，放不下时换到左边或上边
                double bx = r.Right + 30 + bw <= ActualWidth ? r.Right + 30 : Math.Max(4, r.Left - 30 - bw);
                double by = r.Bottom + 40 + bh <= ActualHeight ? r.Bottom + 40 : Math.Max(4, r.Top - 40 - bh);
                var box = new Rect(bx, by, bw, bh);
                dc.DrawRoundedRectangle(color, null, box, 10, 10);
                if (head is not null) dc.DrawText(head, new Point(bx + 20, by + 14));
                dc.DrawText(body, new Point(bx + 20, by + 14 + headH));

                var from = new Point(bx > r.Right ? bx + 40 : bx + bw - 40, by > r.Bottom ? by : by + bh);
                var to = new Point(bx > r.Right ? r.Right + 6 : r.Left - 6, by > r.Bottom ? r.Bottom + 6 : r.Top - 6);
                dc.DrawLine(pen, from, to);
                var v = from - to;
                v.Normalize();
                foreach (var a in new[] { 35.0, -35.0 }) dc.DrawLine(pen, to, to + new RotateTransform(a).Value.Transform(v) * 16);
            }
        }
    }
}
