using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Interop;
using OmniPilot.Core.Screen;
using Path = System.Windows.Shapes.Path;

namespace OmniPilot.Core.Overlay;

/// <summary>浮标现在要显示的内容。Busy 时小条上有“停止”；Heading 是刚做完的结果，Result 是它的正文。</summary>
internal sealed record FloaterView(FloaterMode Mode, string Label, string Title, string Step, string Mic, bool Busy, string Heading = "", string Result = "")
{
    /// <summary>Heading 说的是没有完成。</summary>
    public bool Problem { get; init; }
    /// <summary>Heading 是现在就要知道的事（例如改用了 API），正在处理或操作时也显示在小条上。</summary>
    public bool Hint { get; init; }
    /// <summary>本机语音正在听：图标和上传声音时相同，颜色仍是“没有上传”的颜色。</summary>
    public bool Waves { get; init; }

    /// <summary>六种状态只显示最重要的一种：操作屏幕最重要，其次是出声，再次是上传声音以外的处理。</summary>
    public static FloaterMode Choose(SensingState s, bool working, bool speaking) =>
        s.Seeing ? FloaterMode.Operating : speaking ? FloaterMode.Speaking : working ? FloaterMode.Processing
        : s is { Hearing: true, Uploading: true } ? FloaterMode.Uploading : s.Hearing ? FloaterMode.Standby : FloaterMode.MicOff;
}

/// <summary>
/// 浮标的位置：靠近屏幕左边时记住左边缘，靠近右边时记住右边缘，文字变长时不会离开屏幕。Y 是中线。物理像素。
/// </summary>
internal sealed record FloaterSpot(bool Right, int X, int Y)
{
    public const string Setting = "core.floater";
    private const int Gap = 24;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{(Right ? 'R' : 'L')},{X},{Y}");

    public static FloaterSpot? Parse(string s)
    {
        var p = s.Split(',');
        return p.Length == 3 && p[0] is "R" or "L" && int.TryParse(p[1], CultureInfo.InvariantCulture, out var x) && int.TryParse(p[2], CultureInfo.InvariantCulture, out var y) ? new(p[0] == "R", x, y) : null;
    }

    public static FloaterSpot Default(MonitorArea m, PixelRect pill) => Corner(m, pill, 0);

    /// <summary>四个角，0 是右下角。</summary>
    public static FloaterSpot Corner(MonitorArea m, PixelRect pill, int i)
    {
        int gap = (int)(Gap * m.Scale), half = pill.Height / 2;
        return new(i % 2 == 0, i % 2 == 0 ? m.Work.Right - gap : m.Work.X + gap, i < 2 ? m.Work.Bottom - gap - half : m.Work.Y + gap + half);
    }

    /// <summary>从现在的位置得到要保存的位置。</summary>
    public static FloaterSpot From(PixelRect pill, MonitorArea m) => pill.Center.X > m.Work.Center.X ? new(true, pill.Right, pill.Center.Y) : new(false, pill.X, pill.Center.Y);

    /// <summary>离这个位置最近的屏幕；原来的屏幕已经拔掉时是剩下的屏幕中最近的。</summary>
    public MonitorArea Monitor(VirtualDesktop d)
    {
        double Far(PixelRect r) => Math.Pow(X - Math.Clamp(X, r.X, r.Right - 1), 2) + Math.Pow(Y - Math.Clamp(Y, r.Y, r.Bottom - 1), 2);
        return d.Monitors.MinBy(m => Far(m.Bounds))!;
    }

    /// <summary>放回屏幕里面后的小条位置。</summary>
    public PixelRect Pill(MonitorArea m, int width, int height)
    {
        int x = Math.Clamp(Right ? X - width : X, m.Work.X, Math.Max(m.Work.X, m.Work.Right - width));
        int y = Math.Clamp(Y - height / 2, m.Work.Y, Math.Max(m.Work.Y, m.Work.Bottom - height));
        return new(x, y, width, height);
    }
}

/// <summary>
/// 语音浮标：桌面上唯一长期显示的窗口。一直只有一个小条，处理、操作和朗读时多一个“停止”按钮；点一下才展开详情，再点一下收起。
/// 按住说话，拖动改变位置，右键显示菜单。开始和结束对话的按钮在详情里。
/// </summary>
internal sealed class Floater : OverlayWindow
{
    public const string WindowTitle = "OmniPilot floater";
    private const string Mic = "M10 3a2.5 2.5 0 0 1 2.5 2.5v4a2.5 2.5 0 0 1-5 0v-4A2.5 2.5 0 0 1 10 3M5 9.5a5 5 0 0 0 10 0M10 14.5V17M7 17h6";
    private const string Wave = "M3 8.5v3M6.5 5.5v9M10 3v14M13.5 5.5v9M17 8.5v3", Alert = "M10 2.5L18 17H2zM10 8v4M10 14.4v.2";
    private static readonly TimeSpan HoldAfter = TimeSpan.FromMilliseconds(350);
    private const int DragFrom = 6;

    private readonly Action<FloaterCommand> _command;
    private readonly Action<FloaterSpot> _save;
    private readonly Border _pill, _detail;
    private readonly Path _icon;
    private readonly TextBlock _label, _title, _step, _result, _open, _elapsed, _mic, _hint;
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Margin = new(0, 12, 0, 0) };
    private readonly Button _stopIt, _add;
    private readonly StackPanel _root = new();
    private readonly DispatcherTimer _hold, _clock;
    private FloaterSpot? _spot, _dodge;
    private FloaterView? _view;
    private DateTime _since;
    private PixelPoint _from;
    private PixelRect _pillFrom;
    private bool _down, _dragging, _holding, _expanded, _placedByUser;

    /// <summary>详情是不是展开着。只由用户点击展开。</summary>
    public bool Expanded
    {
        get => _expanded;
        set { if (_expanded == value) return; _expanded = value; if (_view is { } v) Update(v); }
    }

    /// <summary>位置或大小变了，提示卡要让开。</summary>
    public event Action? Placed;

    public Floater(ITextCatalog t, ThemeName theme, FloaterSpot? spot, Action<FloaterCommand> command, Action<FloaterSpot> save, Action stop) : base(t, theme, false)
    {
        (_spot, _command, _save) = (spot, command, save);
        Title = WindowTitle;
        SizeToContent = SizeToContent.WidthAndHeight;

        _icon = new() { Width = 20, Height = 20, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        _label = Label("", 13, ThemeKeys.Text, true);
        (_label.TextWrapping, _label.TextTrimming, _label.MaxWidth, _label.VerticalAlignment, _label.Margin) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, 200, VerticalAlignment.Center, new(8, 0, 0, 0));
        _stopIt = Small(t["core.stop"], ThemeKeys.Danger, stop);
        _stopIt.Margin = new(10, 0, -6, 0);
        AutomationProperties.SetName(_stopIt, t["core.stop"]);
        _pill = new()
        {
            Height = 40, CornerRadius = new(20), BorderThickness = new(2), Padding = new(11, 0, 14, 0), Cursor = Cursors.Hand, Background = B(ThemeKeys.Window),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _icon, _label, _stopIt } },
        };
        _pill.MouseLeftButtonDown += Down;
        _pill.MouseMove += Moved;
        _pill.MouseLeftButtonUp += (_, _) => Up(true);
        _pill.LostMouseCapture += (_, _) => Up(false);
        MouseRightButtonUp += (_, e) => { e.Handled = true; _command(FloaterCommand.Menu); };

        _title = Label("", 14, ThemeKeys.Text, true);
        (_title.MaxHeight, _title.TextTrimming) = (40, TextTrimming.CharacterEllipsis); // 窗口标题很长时最多两行
        _elapsed = Label("", 12, ThemeKeys.TextMuted);
        (_elapsed.Margin, _elapsed.VerticalAlignment, _elapsed.TextWrapping) = (new(12, 0, 0, 0), VerticalAlignment.Center, TextWrapping.NoWrap);
        DockPanel.SetDock(_elapsed, Dock.Right);
        _step = Label("", 13);
        (_step.Margin, _step.MaxHeight, _step.TextTrimming) = (new(0, 6, 0, 0), 56, TextTrimming.CharacterEllipsis);
        _result = Label("", 13);
        (_result.Margin, _result.MaxHeight, _result.TextTrimming) = (new(0, 6, 0, 0), 112, TextTrimming.CharacterEllipsis);
        _open = Label(t["core.floater.open"], 12, ThemeKeys.Accent);
        _open.Margin = new(0, 8, 0, 0);
        _mic = Label("", 12, ThemeKeys.TextMuted);
        _mic.Margin = new(0, 8, 0, 0);
        _hint = Label("", 12, ThemeKeys.TextMuted);
        _hint.Margin = new(0, 10, 0, 0);
        _buttons.Children.Add(_add = Btn(t["core.more"], null, () => _command(FloaterCommand.More)));
        _buttons.Children.Add(Btn(t["core.floater.talk"], null, () => _command(FloaterCommand.Talk)));
        _detail = new()
        {
            Width = 340, CornerRadius = new(12), BorderThickness = new(1.5), Padding = new(16, 13, 16, 14), Background = B(ThemeKeys.Window),
            Child = new StackPanel { Children = { new DockPanel { Children = { _elapsed, _title } }, _step, _result, _open, _mic, _buttons, _hint } },
        };
        _detail.MouseLeftButtonUp += (_, e) => { if (_view is { Heading.Length: > 0, Hint: false }) { e.Handled = true; _command(FloaterCommand.OpenResult); } };
        Content = _root;
        _root.Children.Add(_pill);

        _hold = new(HoldAfter, DispatcherPriority.Input, (_, _) => { _hold!.Stop(); if (_down && !_dragging) { _holding = true; _command(FloaterCommand.HoldStart); } }, Dispatcher);
        _hold.Stop();
        _clock = new(TimeSpan.FromMilliseconds(200), DispatcherPriority.Normal, (_, _) => Tick(), Dispatcher);
        _clock.Stop();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        Closed += (_, _) => { _hold.Stop(); _clock.Stop(); if (_holding) _command(FloaterCommand.HoldEnd); };
    }

    // ---------- 内容 ----------

    /// <summary>每种状态的图标、颜色，以及小条是不是填满颜色。</summary>
    private static (string Icon, string Color, bool Fill) Look(FloaterMode m) => m switch
    {
        FloaterMode.Standby => (Mic, ThemeKeys.Success, false),
        FloaterMode.Uploading => (Wave, ThemeKeys.Active, false),
        FloaterMode.Processing => ("M10 3a7 7 0 1 0 7 7M10 6v4l3 2", ThemeKeys.Accent, false),
        FloaterMode.Operating => ("M5 3l10 7l-4.5 1l-2 4.5z", ThemeKeys.Active, true),
        FloaterMode.Speaking => ("M3 8v4h3l4 3.5v-11L6 8zM13 7a4 4 0 0 1 0 6M15.5 4.5a7.5 7.5 0 0 1 0 11", ThemeKeys.Accent, true),
        _ => (Mic + "M3 3l14 14", ThemeKeys.TextMuted, false),
    };

    public void Update(FloaterView v)
    {
        Fill(v);
        if (!IsVisible) Show();
        Place();
    }

    /// <summary>只填内容，不显示。</summary>
    internal void Fill(FloaterView v)
    {
        var old = _view;
        _view = v;
        var (icon, color, fill) = Look(v.Mode);
        // 做完以后的几秒钟，小条上写结果；正在做事时仍显示现在的状态，除非是现在就要知道的事
        bool told = (!v.Busy || v.Hint) && v.Heading.Length > 0;
        if (told && v.Problem) (icon, color, fill) = (Alert, ThemeKeys.Warning, false);
        _icon.Data = Geometry.Parse(v.Waves && !(told && v.Problem) ? Wave : icon);
        _icon.Stroke = B(fill ? ThemeKeys.OnAccent : color);
        _label.Foreground = B(fill ? ThemeKeys.OnAccent : ThemeKeys.Text);
        _label.Text = told ? v.Heading : v.Label;
        _label.MaxWidth = told ? 280 : 200;
        _stopIt.Visibility = v.Busy ? Visibility.Visible : Visibility.Collapsed;
        _pill.Background = B(fill ? color : ThemeKeys.Window);
        _pill.BorderBrush = _detail.BorderBrush = B(color);
        var how = v.Title + "\n" + T["core.floater.how"];
        AutomationProperties.SetName(_pill, how);
        if (!Equals(_pill.ToolTip, how)) _pill.ToolTip = how;

        void Set(TextBlock b, string s, bool on = true) { b.Text = s; b.Visibility = on && s.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }
        Set(_title, told ? v.Heading : v.Title);
        Set(_step, v.Step, v.Busy);
        Set(_result, v.Result);
        // 提示的全部内容就在这里，没有别的全文可以打开
        bool more = v.Heading.Length > 0 && !v.Hint;
        _open.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
        _detail.Cursor = more ? Cursors.Hand : null;
        Set(_mic, v.Mic, v.Busy);
        _add.Visibility = v.Busy ? Visibility.Visible : Visibility.Collapsed;
        Set(_hint, T[v.Mode == FloaterMode.Speaking ? "core.floater.hint_speaking" : "core.status.hint"], v.Busy);
        if (v.Busy && old is not { Busy: true }) { _since = DateTime.Now; _clock.Start(); }
        if (!v.Busy) { _clock.Stop(); _elapsed.Text = ""; } else Tick();
        _elapsed.Visibility = v.Busy ? Visibility.Visible : Visibility.Collapsed;
        if (v.Mode != FloaterMode.Operating) (_dodge, _placedByUser) = (null, false);

        if (_expanded != _root.Children.Contains(_detail)) { if (_expanded) _root.Children.Add(_detail); else _root.Children.Remove(_detail); }
    }

    /// <summary>测试用：展开详情，但不显示窗口。</summary>
    internal void ExpandForTest(FloaterView v) { _expanded = true; Fill(v); }

    private void Tick() => _elapsed.Text = T.Format("core.status.elapsed", (DateTime.Now - _since).TotalSeconds.ToString("0", CultureInfo.InvariantCulture));

    // ---------- 位置 ----------

    /// <summary>小条的位置，不包括展开的部分。</summary>
    internal PixelRect PillBounds { get; private set; }

    public void Place()
    {
        if (Hwnd == 0 || _dragging) return;
        var d = VirtualDesktop.Current();
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _pill.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        var size = new PixelRect(0, 0, (int)Math.Ceiling(_pill.DesiredSize.Width * scale), (int)Math.Ceiling(_pill.DesiredSize.Height * scale));
        _spot ??= FloaterSpot.Default(d.Monitors.FirstOrDefault(m => m.Primary) ?? d.Monitors[0], size);
        var spot = _dodge ?? _spot;
        var area = spot.Monitor(d);
        var pill = PillBounds = spot.Pill(area, size.Width, size.Height);
        // 在屏幕下半部分时向上展开，否则向下展开；小条自己不动
        bool up = pill.Center.Y > area.Work.Center.Y;
        _pill.HorizontalAlignment = _detail.HorizontalAlignment = spot.Right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        _detail.Margin = up ? new(0, 0, 0, 8) : new(0, 8, 0, 0);
        // 只移动展开的部分：小条离开界面会丢掉鼠标，按住说话就断了
        if (_root.Children.Count == 2 && (_root.Children[0] == _detail) != up) { _root.Children.Remove(_detail); _root.Children.Insert(up ? 0 : 1, _detail); }
        UpdateLayout();
        var b = PixelBounds;
        PlaceAt(Math.Clamp(spot.Right ? pill.Right - b.Width : pill.X, area.Work.X, Math.Max(area.Work.X, area.Work.Right - b.Width)), up ? pill.Bottom - b.Height : pill.Y);
        Placed?.Invoke();
    }

    /// <summary>不挡住正在操作的窗口：换到同一屏幕的别的角落，操作结束后回到原来的位置。用户在操作途中拖过时听用户的。</summary>
    public void Avoid(PixelRect target)
    {
        if (_placedByUser || _spot is null || _dragging || !IsVisible) return;
        var home = _spot.Monitor(VirtualDesktop.Current());
        var pill = _spot.Pill(home, PillBounds.Width, PillBounds.Height);
        if (StripPlace.Dodge(home, pill, target) is not { } to || to == _dodge) return;
        _dodge = to;
        Place();
    }

    /// <summary>挡住了要点的位置时，换到别的角落；操作结束后回到原来的位置。</summary>
    public void KeepClear(PixelPoint p)
    {
        for (int i = 0; IsVisible && i < 4 && PixelBounds.Inflate(8).Contains(p); i++)
        {
            _dodge = FloaterSpot.Corner((_dodge ?? _spot!).Monitor(VirtualDesktop.Current()), PillBounds, i);
            Place();
        }
    }

    // ---------- 鼠标 ----------

    private void Down(object s, MouseButtonEventArgs e)
    {
        e.Handled = true;
        // 用按下时的位置：处理到这里时，动作很快的鼠标可能已经移开了
        (_down, _dragging, _holding, _from, _pillFrom) = (true, false, false, Pressed(), PillBounds);
        _pill.CaptureMouse();
        _hold.Start();
    }

    private void Moved(object s, MouseEventArgs e) => Follow(Pointer());

    private void Follow(PixelPoint p)
    {
        if (!_down || _holding) return;
        if (!_dragging && p.DistanceTo(_from) < DragFrom) return;
        _hold.Stop();
        _dragging = true;
        var b = PixelBounds;
        var (dx, dy) = (p.X - _from.X - PillBounds.X + _pillFrom.X, p.Y - _from.Y - PillBounds.Y + _pillFrom.Y);
        PillBounds = PillBounds with { X = PillBounds.X + dx, Y = PillBounds.Y + dy };
        PlaceAt(b.X + dx, b.Y + dy);
    }

    private void Up(bool click)
    {
        if (!_down) return;
        if (click) Follow(Pressed()); // 松手前最后一次移动
        _down = false;
        _hold.Stop();
        _pill.ReleaseMouseCapture();
        if (_dragging)
        {
            _dragging = false;
            var d = VirtualDesktop.Current();
            var near = new FloaterSpot(false, PillBounds.Center.X, PillBounds.Center.Y).Monitor(d);
            // 松手时有一部分在屏幕外面：先放回来再记住
            var inside = new FloaterSpot(false, PillBounds.X, PillBounds.Center.Y).Pill(near, PillBounds.Width, PillBounds.Height);
            (_spot, _dodge, _placedByUser) = (FloaterSpot.From(inside, near), null, true);
            _save(_spot);
            Place();
        }
        else if (_holding) { _holding = false; _command(FloaterCommand.HoldEnd); }
        else if (click) Expanded = !Expanded;
    }
}
