using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OmniPilot.Core.Contracts;
using Path = System.Windows.Shapes.Path;

namespace OmniPilot.UI;

/// <summary>删除等操作前的询问。默认按钮是“取消”。</summary>
public sealed class AskWindow : ThemedWindow
{
    private AskWindow(string title, string text, string yes)
    {
        (Title, Width, SizeToContent, ResizeMode, ShowInTaskbar, WindowStartupLocation) = (title, 440, SizeToContent.Height, ResizeMode.NoResize, false, WindowStartupLocation.CenterOwner);
        var ok = new Button { Content = yes, Margin = new(0, 0, 10, 0) };
        ok.SetResourceReference(StyleProperty, "Omni.Button");
        ok.SetResourceReference(ForegroundProperty, ThemeKeys.Danger);
        ok.Click += (_, _) => DialogResult = true;
        var no = new Button { Content = Texts.Current["ui.cancel"], IsCancel = true, IsDefault = true };
        no.SetResourceReference(StyleProperty, "Omni.Primary");
        Content = new StackPanel
        {
            Margin = new(24, 20, 24, 20),
            Children =
            {
                new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 20) },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, no } },
            },
        };
        Loaded += (_, _) => no.Focus();
    }

    public static bool Ask(Window owner, string title, string text, string yes) => new AskWindow(title, text, yes) { Owner = owner }.ShowDialog() == true;
}

/// <summary>右下角的提示卡。不抢焦点；任务结束或继续后自动关闭。</summary>
internal sealed class NoticeWindow : Window
{
    [DllImport("user32")] private static extern nint GetWindowLongPtr(nint h, int index);
    [DllImport("user32")] private static extern nint SetWindowLongPtr(nint h, int index, nint value);
    private const int Max = 4;
    private readonly StackPanel _stack = new();
    private sealed class Item(Notice n) { public Notice Notice = n; public Border Card = null!; }
    private readonly List<Item> _cards = [];
    private readonly IFloater? _floater;

    public NoticeWindow(IFloater? floater = null)
    {
        _floater = floater;
        (WindowStyle, AllowsTransparency, Background, Topmost, ShowInTaskbar, ShowActivated, ResizeMode) = (WindowStyle.None, true, Brushes.Transparent, true, false, false, ResizeMode.NoResize);
        (Width, SizeToContent, UseLayoutRounding, FontFamily, FontSize) = (340, SizeToContent.Height, true, new("Microsoft YaHei UI, Microsoft YaHei, Segoe UI"), 13);
        Content = _stack;
        // 点击提示卡也不能抢走焦点，否则后面的操作会找错窗口
        SourceInitialized += (_, _) => { var h = new WindowInteropHelper(this).Handle; _ = SetWindowLongPtr(h, -20, GetWindowLongPtr(h, -20) | 0x08000080); };
        SizeChanged += (_, _) => Place();
        Texts.Current.Changed += Retranslate;
        if (floater is not null) floater.Moved += OnFloaterMoved;
        Closed += (_, _) => { Texts.Current.Changed -= Retranslate; if (floater is not null) floater.Moved -= OnFloaterMoved; };
    }

    private void OnFloaterMoved() => Dispatcher.BeginInvoke(() => { if (IsVisible) Place(); });

    /// <summary>主屏幕右下角；浮标在那里时放到它上面，上面放不下就放到它左边。</summary>
    private void Place()
    {
        var a = SystemParameters.WorkArea;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX, x = a.Right - ActualWidth - 12, y = a.Bottom - ActualHeight - 12;
        if (_floater?.Bounds is { IsEmpty: false } b)
        {
            var f = new Rect(b.X / scale, b.Y / scale, b.Width / scale, b.Height / scale);
            if (f.IntersectsWith(new(x, y, ActualWidth, ActualHeight)))
            {
                if (f.Top - ActualHeight - 4 >= a.Top) y = f.Top - ActualHeight - 4;
                else x = Math.Max(a.Left, f.Left - ActualWidth - 4);
            }
        }
        (Left, Top) = (x, y);
    }

    /// <summary>切换语言后，正在显示的提示也换成新的语言。</summary>
    private void Retranslate()
    {
        var t = Texts.Current;
        foreach (var x in _cards)
        {
            var n = x.Notice;
            // 任务的问题和答案是内容，不换
            bool content = n is { Kind: NoticeKind.Info, TaskId: > 0 };
            x.Notice = n with { Title = t.Again(n.Title), Text = content ? n.Text : t.Again(n.Text), Lines = [.. n.Lines.Select(t.Again)], Actions = [.. n.Actions.Select(a => a.Id == "option" ? a : a with { Text = t.Again(a.Text) })] };
            int at = _stack.Children.IndexOf(x.Card);
            x.Card = Card(x.Notice, _ => Remove(x));
            _stack.Children.RemoveAt(at);
            _stack.Children.Insert(at, x.Card);
        }
    }

    public IReadOnlyList<Notice> Shown => [.. _cards.Select(c => c.Notice)];

    public void Add(Notice n)
    {
        // 同一个任务的旧提示已经过时
        if (n.TaskId > 0) CloseTask(n.TaskId);
        while (_cards.Count >= Max) Remove(_cards.FirstOrDefault(c => c.Notice.Actions.Count == 0) ?? _cards[0]);
        var x = new Item(n);
        x.Card = Card(n, _ => Remove(x));
        _cards.Add(x);
        _stack.Children.Add(x.Card);
        if (!IsVisible) Show();
        if (n.Kind != NoticeKind.Info || n.Actions.Count > 0) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        timer.Tick += (_, _) => { if (x.Card.IsMouseOver) return; timer.Stop(); Remove(x); };
        timer.Start();
    }

    public void CloseTask(long id) { foreach (var c in _cards.Where(c => c.Notice.TaskId == id).ToList()) Remove(c); }

    private void Remove(Item x)
    {
        _cards.Remove(x);
        _stack.Children.Remove(x.Card);
        if (_cards.Count == 0) Hide();
    }

    internal static Border Card(Notice n, Action<Border> close)
    {
        var (line, soft, icon) = n.Kind switch
        {
            NoticeKind.Danger => (ThemeKeys.Danger, ThemeKeys.DangerSoft, Icons.Warning),
            NoticeKind.Warning => (ThemeKeys.Warning, ThemeKeys.WarningSoft, Icons.Warning),
            _ => (ThemeKeys.Accent, ThemeKeys.AccentSoft, Icons.Switch),
        };
        var card = new Border { CornerRadius = new(10), BorderThickness = new(1), Margin = new(4, 2, 4, 6), Padding = new(12, 10, 12, 10) };
        card.SetResourceReference(Border.BackgroundProperty, ThemeKeys.Window);
        card.SetResourceReference(Border.BorderBrushProperty, line);
        card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, ThemeKeys.Text);

        var path = new Path { Data = Geometry.Parse(icon) };
        path.SetResourceReference(FrameworkElement.StyleProperty, "Omni.Icon");
        path.SetResourceReference(Shape.StrokeProperty, line);
        var tile = new Border { Width = 26, Height = 26, CornerRadius = new(6), Child = path, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        path.HorizontalAlignment = HorizontalAlignment.Center;
        tile.SetResourceReference(Border.BackgroundProperty, soft);
        DockPanel.SetDock(tile, Dock.Left);
        var body = new StackPanel
        {
            Children =
            {
                new DockPanel { Children = { tile, new TextBlock { Text = n.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center } } },
                new ScrollViewer { MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(0, 6, 0, 0), Focusable = false, Content = new TextBlock { Text = n.Text, TextWrapping = TextWrapping.Wrap } },
            },
        };
        foreach (var l in n.Lines)
        {
            var t = new TextBlock { Text = l, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };
            t.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextMuted);
            body.Children.Add(t);
        }
        var buttons = new WrapPanel { Margin = new(0, 4, 0, 0) };
        IReadOnlyList<NoticeAction> actions = n.Actions.Count > 0 ? n.Actions : [new("ok", Texts.Current["ui.ok"], () => { }, true)];
        foreach (var a in actions)
        {
            var b = new Button { Content = a.Text, MinHeight = 28, FontSize = 12, Padding = new(10, 3, 10, 3), Margin = new(0, 4, 6, 0) };
            b.SetResourceReference(FrameworkElement.StyleProperty, a.Primary ? "Omni.Primary" : "Omni.Button");
            b.Click += (_, _) => { close(card); a.Run(); };
            buttons.Children.Add(b);
        }
        body.Children.Add(buttons);
        card.Child = body;
        return card;
    }
}
