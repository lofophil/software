using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using Path = System.Windows.Shapes.Path;

namespace OmniPilot.Core.Overlay;

/// <summary>确认提示条和浮标放在哪里。全部是物理像素，不读取真实的屏幕，方便测试。</summary>
internal static class StripPlace
{
    private const int Gap = 24, Near = 8;

    /// <summary>自动选的位置不能碰到屏幕正中间的九分之一。</summary>
    public static PixelRect Middle(MonitorArea m) => new(m.Work.X + m.Work.Width / 3, m.Work.Y + m.Work.Height / 3, m.Work.Width / 3, m.Work.Height / 3);

    private static PixelRect Inside(PixelRect r, MonitorArea m) =>
        r with { X = Math.Clamp(r.X, m.Work.X, Math.Max(m.Work.X, m.Work.Right - r.Width)), Y = Math.Clamp(r.Y, m.Work.Y, Math.Max(m.Work.Y, m.Work.Bottom - r.Height)) };

    private static long Area(PixelRect r) => r.IsEmpty ? 0 : (long)r.Width * r.Height;

    /// <summary>右下、左下、右上、左上；浮标在那个角上时放到它的上面或下面，那样会碰到屏幕中间时放到它的旁边。</summary>
    private static IEnumerable<PixelRect> Corners(MonitorArea m, int w, int h, PixelRect pill)
    {
        int gap = (int)(Gap * m.Scale), near = (int)(Near * m.Scale);
        for (int i = 0; i < 4; i++)
        {
            var r = Inside(new(i % 2 == 0 ? m.Work.Right - gap - w : m.Work.X + gap, i < 2 ? m.Work.Bottom - gap - h : m.Work.Y + gap, w, h), m);
            if (!r.Intersect(pill).IsEmpty)
            {
                var beside = Inside(r with { X = i % 2 == 0 ? pill.X - near - w : pill.Right + near }, m);
                r = Inside(r with { Y = i < 2 ? pill.Y - near - h : pill.Bottom + near }, m);
                if (!r.Intersect(Middle(m)).IsEmpty) r = beside;
            }
            yield return r;
        }
    }

    /// <summary>
    /// 依次考虑：用户拖过的位置、紧贴浮标、同一屏幕的四个角。选第一个完全不挡目标窗口的；
    /// 都会挡住时（例如窗口最大化），选挡得最少、不挡要点击的位置的那个。
    /// </summary>
    /// <param name="saved">用户拖过的位置；没有时为 null。</param>
    /// <param name="pill">浮标，包括展开的详情。</param>
    /// <param name="point">要点击的位置。</param>
    public static PixelRect Choose(MonitorArea m, int w, int h, PixelRect? saved, PixelRect pill, PixelRect target, PixelPoint? point)
    {
        int near = (int)(Near * m.Scale), keep = (int)(12 * m.Scale);
        var all = new List<PixelRect>();
        if (saved is { } s) all.Add(Inside(s with { Width = w, Height = h }, m));
        if (!pill.IsEmpty && m.Bounds.Contains(pill.Center))
        {
            int x = pill.Center.X > m.Work.Center.X ? pill.Right - w : pill.X;
            bool lower = pill.Center.Y > m.Work.Center.Y;
            foreach (var y in lower ? new[] { pill.Y - near - h, pill.Bottom + near } : [pill.Bottom + near, pill.Y - near - h])
                if (Inside(new(x, y, w, h), m) is var r && r.Intersect(pill).IsEmpty && r.Intersect(Middle(m)).IsEmpty) all.Add(r);
        }
        all.AddRange(Corners(m, w, h, pill));
        long Cost(PixelRect r) => Area(r.Intersect(target)) + (point is { } p && r.Inflate(keep).Contains(p) ? 1L << 40 : 0) + Area(r.Intersect(pill)) * 4;
        return all.MinBy(Cost); // 一样时是最前面的
    }

    /// <summary>浮标挡住正在操作的窗口时，换到同一屏幕上不挡的角；没有这样的角时留在原处，只避开要点击的位置。</summary>
    public static FloaterSpot? Dodge(MonitorArea m, PixelRect pill, PixelRect target)
    {
        if (pill.Intersect(target).IsEmpty) return null;
        for (int i = 0; i < 4; i++)
            if (FloaterSpot.Corner(m, pill, i) is var c && c.Pill(m, pill.Width, pill.Height).Intersect(target).IsEmpty) return c;
        return null;
    }
}

/// <summary>
/// 确认提示条：最多两行文字，写明做什么和对象是什么，加“确认”“取消”两个小按钮和剩余时间。
/// 紧贴浮标，不抢焦点，不在屏幕中间。危险操作只用红色边框和图标区分，大小和位置都一样。
/// </summary>
internal sealed class ConfirmStrip : OverlayWindow
{
    public const string WindowTitle = "OmniPilot confirm", Setting = "core.confirm.spot";
    public const double StripWidth = 320, MaxStripHeight = 120;
    private const double Pad = 12, IconSize = 18, IconGap = 8, TextWidth = StripWidth - 2 * (Pad + 2) - IconSize - IconGap - 2;
    private const string Shield = "M10 2l7 3v5c0 4-3 6.5-7 8c-4-1.5-7-4-7-8V5zM7 10l2.2 2.2L13 8", Alert = "M10 2.5L18 17H2zM10 8v4M10 14.4v.2";

    public ConfirmRequest Request { get; }

    private readonly TextBlock _time, _line;
    private readonly FrameworkElement _more;
    private readonly Action<FloaterSpot> _save;
    private readonly DateTimeOffset _deadline;
    private readonly bool _hintOnLine;
    private DateTimeOffset _againUntil;
    private PixelPoint _from;
    private PixelRect _start;
    private bool _down, _dragging;

    public ConfirmStrip(ITextCatalog t, ThemeName theme, ConfirmRequest r, DateTimeOffset deadline, Action<ConfirmAnswer, ConfirmBy> answer, Action<FloaterSpot> save) : base(t, theme, false)
    {
        (Request, _deadline, _save) = (r, deadline, save);
        (Title, Width, SizeToContent) = (WindowTitle, StripWidth, SizeToContent.Height);
        string color = r.Danger ? ThemeKeys.Danger : ThemeKeys.Accent;
        var brief = r.Brief ?? new(r.Title, r.Items.Count > 0 ? r.Items[0].Text : "", Detail: r.Items.Count > 1 ? $"{r.Items[1].Label}{t["core.colon"]}{r.Items[1].Text}" : r.Where);

        var icon = new Path
        {
            Data = Geometry.Parse(r.Danger ? Alert : Shield), Stroke = B(color), Width = IconSize, Height = IconSize, Stretch = Stretch.Uniform, StrokeThickness = 1.7,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Margin = new(0, 1, IconGap, 0), VerticalAlignment = VerticalAlignment.Top,
        };
        var what = One(Question(brief), 14, r.Danger ? ThemeKeys.Danger : ThemeKeys.Text, true);
        var hint = t["core.brief.how"];
        var detail = brief.Detail.ReplaceLineEndings(" ").Trim();
        _hintOnLine = detail.Length == 0;
        var both = detail + " · " + hint;
        _line = One(_hintOnLine ? hint : Measure(both, 12, false) <= TextWidth ? both : Shorten(detail), 12, _hintOnLine ? ThemeKeys.TextMuted : ThemeKeys.Text, false);
        _line.Margin = new(0, 2, 0, 0);
        DockPanel.SetDock(icon, Dock.Left);
        var top = new DockPanel { Children = { icon, new StackPanel { Children = { what, _line } } } };

        var yes = Small(t["core.brief.yes"], color, () => answer(ConfirmAnswer.Approved, ConfirmBy.Mouse));
        yes.ToolTip = r.ConfirmText;
        var no = Small(t["core.brief.no"], null, () => answer(ConfirmAnswer.Denied, ConfirmBy.Mouse));
        _time = One("", 12, ThemeKeys.TextMuted, false);
        _time.VerticalAlignment = VerticalAlignment.Center;
        _more = Details(r);
        var more = Small(t["core.brief.details"], "", () => { });
        more.Click += (_, _) => { bool open = _more.Visibility != Visibility.Visible; _more.Visibility = open ? Visibility.Visible : Visibility.Collapsed; more.Content = T[open ? "core.brief.less" : "core.brief.details"]; Regrow(); };
        more.Margin = new(0);
        DockPanel.SetDock(more, Dock.Right);
        DockPanel.SetDock(yes, Dock.Left);
        DockPanel.SetDock(no, Dock.Left);
        var bottom = new DockPanel { Margin = new(0, 8, 0, 0), Children = { yes, no, more, _time } };

        var body = new Border
        {
            Background = B(ThemeKeys.Window), BorderBrush = B(color), BorderThickness = new(r.Danger ? 2 : 1.5), CornerRadius = new(10), Padding = new(Pad, 9, Pad, 9), Cursor = Cursors.SizeAll,
            Child = new StackPanel { Children = { top, bottom, _more } },
        };
        AutomationProperties.SetName(this, WindowTitle);
        AutomationProperties.SetName(body, r.Title + " " + Full(brief));
        AutomationProperties.SetName(what, Full(brief));
        body.MouseLeftButtonDown += (_, e) => { e.Handled = true; (_down, _dragging, _from, _start) = (true, false, Pressed(), PixelBounds); body.CaptureMouse(); };
        body.MouseMove += (_, _) => Follow(Pointer());
        body.MouseLeftButtonUp += (_, _) => { Follow(Pressed()); Release(); body.ReleaseMouseCapture(); };
        body.LostMouseCapture += (_, _) => Release();
        Content = body;
        Tick();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Normal, (_, _) => Tick(), Dispatcher);
        Closed += (_, _) => timer.Stop();
    }

    // ---------- 文字 ----------

    private string Question(ConfirmBrief b) => Fit(b.Object.ReplaceLineEndings(" ").Trim(), x => Whole(b, x), 14, true);

    private string Full(ConfirmBrief b) => Whole(b, b.Object.ReplaceLineEndings(" ").Trim());

    private string Whole(ConfirmBrief b, string target)
    {
        var s = string.Join(" ", new[] { b.Action.Trim(), target, b.Tail.Trim() }.Where(x => x.Length > 0));
        return s.EndsWith('？') || s.EndsWith('?') ? s : T.Format("core.brief.ask", s);
    }

    private double Measure(string s, double size, bool bold) =>
        new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily, FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), size, Brushes.Black, 1).WidthIncludingTrailingWhitespace;

    /// <summary>太长时省略 s 的中间，开头和结尾（例如扩展名）留着。make 是包含它的整行。</summary>
    private string Fit(string s, Func<string, string> make, double size, bool bold)
    {
        if (Measure(make(s), size, bold) <= TextWidth) return make(s);
        string Cut(string x, int keep)
        {
            int head = (keep + 1) / 2, tail = keep - head;
            if (head > 0 && char.IsHighSurrogate(x[head - 1])) head--;
            if (tail > 0 && char.IsLowSurrogate(x[^tail])) tail--;
            return x[..head] + "…" + x[(x.Length - tail)..];
        }
        int low = 0, high = Math.Max(0, s.Length - 1);
        while (low < high) { int mid = (low + high + 1) / 2; if (Measure(make(Cut(s, mid)), size, bold) <= TextWidth) low = mid; else high = mid - 1; }
        var line = make(low > 0 ? Cut(s, low) : s.Length > 0 ? "…" : "");
        if (Measure(line, size, bold) <= TextWidth) return line;
        // 连“做什么”本身都放不下，整行一起省略
        for (int n = line.Length - 1; n > 0; n--) if (Measure(Cut(line, n), size, bold) <= TextWidth) return Cut(line, n);
        return line;
    }

    /// <summary>
    /// 第二行太长时先省略邮件地址 @ 前面的后半段，“收件人 4 人”、地址的开头和域名都留着；域名本身也太长时，再留它的开头和结尾。
    /// </summary>
    private string Shorten(string detail)
    {
        if (System.Text.RegularExpressions.Regex.Match(detail, @"[^\s@：:]+@[^\s@]+") is not { Success: true } m) return Fit(detail, x => x, 12, false);
        var (before, name, domain, after) = (detail[..m.Index], m.Value[..m.Value.IndexOf('@')], m.Value[m.Value.IndexOf('@')..], detail[(m.Index + m.Length)..]);
        bool Fits(string s) => Measure(s, 12, false) <= TextWidth;
        if (Fits(detail)) return detail;
        for (int n = name.Length - 1; n >= Math.Min(3, name.Length); n--) if (Fits(before + name[..n] + "…" + domain + after)) return before + name[..n] + "…" + domain + after;
        var head = name.Length > 3 ? name[..3] + "…@" : name + "@";
        return Fit(domain[1..], x => before + head + x + after, 12, false);
    }

    private TextBlock One(string text, double size, string color, bool bold) { var b = Label(text, size, color, bold); b.TextWrapping = TextWrapping.NoWrap; return b; }

    private FrameworkElement Details(ConfirmRequest r)
    {
        var list = new StackPanel();
        void Add(string label, string text)
        {
            if (text.Trim().Length == 0) return;
            if (label.Length > 0) { var l = Label(label, 12, ThemeKeys.TextMuted); l.Margin = new(0, 6, 0, 0); list.Children.Add(l); }
            var v = Label(text, 13);
            if (label.Length == 0) v.Margin = new(0, 6, 0, 0);
            list.Children.Add(v);
        }
        Add("", r.Title);
        foreach (var i in r.Items) Add(i.Label, i.Text);
        Add("", r.Where);
        Add("", r.Note);
        return new ScrollViewer { MaxHeight = 220, Margin = new(0, 6, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Cursor = Cursors.Arrow, Content = list, Visibility = Visibility.Collapsed };
    }

    private void Tick()
    {
        bool again = DateTimeOffset.Now < _againUntil;
        _time.Text = again && !_hintOnLine ? T["core.brief.again_short"] : T.Format("core.brief.left", Math.Max(0, (int)Math.Ceiling((_deadline - DateTimeOffset.Now).TotalSeconds)));
        (again && !_hintOnLine ? _time : _line).FontWeight = again ? FontWeights.Bold : FontWeights.Normal;
        if (!again) _time.FontWeight = FontWeights.Normal;
        if (_hintOnLine) { _line.Text = T[again ? "core.brief.again" : "core.brief.how"]; _line.Foreground = B(again ? ThemeKeys.Danger : ThemeKeys.TextMuted); }
    }

    /// <summary>听到的话不明确：在原处再问一次，不弹出别的提示。</summary>
    public void Again() { _againUntil = DateTimeOffset.Now.AddSeconds(5); Tick(); }

    // ---------- 位置 ----------

    public void Place(FloaterSpot? saved, PixelRect pill, PixelRect target)
    {
        var d = VirtualDesktop.Current();
        var m = saved is not null ? saved.Monitor(d) : !pill.IsEmpty ? d.MonitorOf(pill.Center) : !target.IsEmpty ? d.MonitorOf(target.Center) : d.Monitors.FirstOrDefault(x => x.Primary) ?? d.Monitors[0];
        if (!IsVisible)
        {
            // 先移到那块屏幕，大小按它的缩放算好，再放到位
            Opacity = 0;
            Show();
            PlaceAt(m.Work.X, m.Work.Y);
        }
        for (int i = 0; i < 2; i++)
        {
            UpdateLayout();
            var b = PixelBounds;
            var r = StripPlace.Choose(m, b.Width, b.Height, saved?.Pill(m, b.Width, b.Height), pill, target, Request.Point);
            PlaceAt(r.X, r.Y);
        }
        Opacity = 1;
    }

    /// <summary>展开或收起详情后，靠近屏幕下边时向上长，否则向下长。</summary>
    private void Regrow()
    {
        if (Hwnd == 0) return;
        var old = PixelBounds;
        UpdateLayout();
        var now = PixelBounds;
        var m = VirtualDesktop.Current().MonitorOf(old.Center);
        int y = old.Center.Y > m.Work.Center.Y ? old.Bottom - now.Height : old.Y;
        PlaceAt(old.X, Math.Clamp(y, m.Work.Y, Math.Max(m.Work.Y, m.Work.Bottom - now.Height)));
    }

    private void Follow(PixelPoint p)
    {
        if (!_down || !_dragging && p.DistanceTo(_from) < 6) return;
        _dragging = true;
        PlaceAt(_start.X + p.X - _from.X, _start.Y + p.Y - _from.Y);
    }

    private void Release()
    {
        if (!_down) return;
        _down = false;
        if (!_dragging) return;
        _dragging = false;
        var b = PixelBounds;
        var m = new FloaterSpot(false, b.Center.X, b.Center.Y).Monitor(VirtualDesktop.Current());
        var inside = new FloaterSpot(false, b.X, b.Center.Y).Pill(m, b.Width, b.Height);
        PlaceAt(inside.X, inside.Y);
        _save(FloaterSpot.From(inside, m));
    }
}
