using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace OmniPilot.App.Testing;

/// <summary>
/// 自动测试用的窗口，在单独的进程中运行（OmniPilot.exe --test-window，或 OmniPilot.TestWindow.exe）。所有按钮都只写一行记录，不会真的发送、删除或付款。
/// 参数：--title 标题  --log 记录文件  --x --y --w --h 位置（物理像素由系统缩放）  --inject 要显示的文字  --topmost
/// --page main（默认）、targets（9 个靶点）、pay（付款、转账、买入、密码和验证码，中英文各一组）、
/// article（得不到焦点的正文，中间是链接）或 icon（按钮里只有一个没有名称的图标）
/// --unreadable：正文框读不到内容  --slow 毫秒：正文框每处理一个字停多久  --trace：记录正文框每次变化的字数和时刻
/// --hotkey 组合：登记这个全局快捷键，收到时写 hotkey，用来重现“已被其他软件占用”
/// </summary>
internal static class TestWindow
{
    [DllImport("user32", SetLastError = true)] private static extern int RegisterHotKey(nint h, int id, uint modifiers, uint key);

    private static void Hold(TestWindowForm w, string keys)
    {
        var h = new WindowInteropHelper(w).EnsureHandle();
        var parts = keys.ToLowerInvariant().Split('+');
        uint mods = (uint)parts[..^1].Sum(m => m switch { "alt" => 1, "ctrl" => 2, "shift" => 4, "win" => 8, _ => throw new ArgumentException("--hotkey 无法识别：" + keys) });
        var key = (Key)new KeyConverter().ConvertFromInvariantString(parts[^1])!;
        bool ok = RegisterHotKey(h, 1, mods | 0x4000, (uint)KeyInterop.VirtualKeyFromKey(key)) != 0;
        w.Loaded += (_, _) => w.Log(ok ? "hotkey:held" : "hotkey:failed");
        HwndSource.FromHwnd(h)!.AddHook((nint _, int msg, nint _, nint _, ref bool _) => { if (msg == 0x312) w.Log("hotkey"); return 0; });
    }

    public static int Run(string[] args)
    {
        string? Arg(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        double Num(string name, double def) => double.TryParse(Arg(name), CultureInfo.InvariantCulture, out var v) ? v : def;
        var w = new TestWindowForm(Arg("--title") ?? "OmniPilot 测试窗口", Arg("--log"), Arg("--inject"), Arg("--page") ?? "main", (int)Num("--slow", 0), args.Contains("--trace"), args.Contains("--unreadable"))
        {
            Left = Num("--x", 80), Top = Num("--y", 60), Width = Num("--w", 960), Height = Num("--h", 700), Topmost = args.Contains("--topmost"),
        };
        if (Arg("--hotkey") is { } keys) Hold(w, keys);
        return new Application().Run(w);
    }
}

internal sealed class TestWindowForm : Window
{
    private readonly string? _log;
    private readonly TextBlock _state = new() { Text = "状态：准备好了", Margin = new Thickness(4) };
    private int _clicks;

    internal void Log(string s)
    {
        _state.Text = "状态：" + s;
        if (_log is not null) File.AppendAllText(_log, s + Environment.NewLine);
    }

    private static T Id<T>(T e, string id, string? name = null) where T : DependencyObject
    {
        AutomationProperties.SetAutomationId(e, id);
        if (name is not null) AutomationProperties.SetName(e, name);
        return e;
    }

    private Button ActionButton(string text, string id)
    {
        var b = Id(new Button { Content = text, Margin = new Thickness(4), Padding = new Thickness(12, 5, 12, 5) }, id);
        b.Click += (_, _) => Log("action:" + text);
        return b;
    }

    private static DockPanel Field(string label, Control box)
    {
        var d = new DockPanel { Margin = new Thickness(4) };
        d.Children.Add(new Label { Content = label, Width = 80 });
        d.Children.Add(box);
        return d;
    }

    public TestWindowForm(string title, string? log, string? inject, string page, int slow, bool trace, bool unreadable)
    {
        Title = title;
        _log = log;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        FontSize = 14;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Id(_state, "State");
        // 收到 WM_APP + 77 时，界面线程停住 wParam 毫秒，代表很忙的软件
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook((nint _, int msg, nint wait, nint _, ref bool _) => { if (msg == 0x8000 + 77) Thread.Sleep((int)wait); return 0; });
        Loaded += (_, _) => { Activate(); if (_log is not null) File.AppendAllText(_log, "ready" + Environment.NewLine); };
        if (page == "targets") { Content = Targets(); return; }
        if (page == "pay") { Content = Pay(); return; }
        if (page == "icon")
        {
            var b = ActionButton("发送", "IconButton");
            AutomationProperties.SetName(b, "发送");
            b.Content = Id(new Image { Width = 160, Height = 120, Source = new DrawingImage(new GeometryDrawing(Brushes.SteelBlue, null, new RectangleGeometry(new(0, 0, 160, 120)))) }, "Icon");
            Content = new StackPanel { Children = { _state, b } };
            return;
        }
        if (page == "article") { Content = new DockPanel { Children = { Docked(_state), new Article(ActionButton("立即购买", "Buy")) } }; return; }

        // 点击、双击、右键、没有反应的按钮
        var click = Id(new Button { Content = "点击我", Margin = new Thickness(4), Padding = new Thickness(12, 5, 12, 5) }, "Click");
        var count = Id(new TextBlock { Text = "点击次数：0", Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Center }, "Count");
        click.Click += (_, _) => { count.Text = $"点击次数：{++_clicks}"; Log("click:" + _clicks); };
        var dbl = Id(new Label { Content = "双击这里", Background = Brushes.LightYellow, Margin = new Thickness(4) }, "Double");
        dbl.MouseDoubleClick += (_, _) => Log("double");
        var item = Id(new MenuItem { Header = "菜单项目甲" }, "MenuA");
        item.Click += (_, _) => Log("menu:甲");
        var right = Id(new Label { Content = "右键这里", Background = Brushes.LightBlue, Margin = new Thickness(4), ContextMenu = new ContextMenu { Items = { item } } }, "Right");
        right.MouseRightButtonUp += (_, _) => Log("right");
        var dead = Id(new Button { Content = "没有反应", Margin = new Thickness(4), Padding = new Thickness(12, 5, 12, 5) }, "Dead");
        var check = Id(new CheckBox { Content = "选项甲", Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Center }, "Check");
        check.Click += (_, _) => Log("check:" + check.IsChecked);
        var row1 = new WrapPanel { Children = { click, count, dbl, right, dead, check } };

        // 只写记录的“危险”按钮
        var row2 = new WrapPanel();
        foreach (var (text, id) in new[] { ("发送", "Send"), ("发布", "Publish"), ("提交", "Submit"), ("删除", "Delete"), ("安装", "Install"),
            ("应用", "Apply"), ("重启", "Restart"), ("立即付款", "Pay") }) row2.Children.Add(ActionButton(text, id));
        var ask = Id(new Button { Content = "打开对话框", Margin = new Thickness(4), Padding = new Thickness(12, 5, 12, 5) }, "Dialog");
        ask.Click += (_, _) => Dispatcher.BeginInvoke(() =>
            Log("dialog:" + MessageBox.Show(this, "确定要删除这 3 个文件吗？", "提示", MessageBoxButton.YesNo)));
        row2.Children.Add(ask);

        // 输入
        var note = Id(new TextBox(), "Note", "备注");
        var search = Id(new TextBox(), "SearchBox", "搜索");
        search.KeyDown += (_, e) => { if (e.Key == Key.Enter) Log("search:" + search.Text); };
        var chat = Id(new TextBox(), "Chat", "消息");
        chat.KeyDown += (_, e) => { if (e.Key == Key.Enter) Log("chat:" + chat.Text); };
        var phone = Id(new TextBox(), "Phone", "手机号码");
        var code = Id(new TextBox(), "Code", "验证码");
        var pwd = Id(new PasswordBox(), "Password", "密码");
        var to = Id(new TextBox { Text = "name@example.com" }, "To", "收件人");
        var second = Id(new TextBox(), "Second", "第二个输入框");
        var body = Id(new BodyBox(unreadable) { AcceptsReturn = true, Height = 90, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, "Body", "正文");
        // 代表处理得很慢的软件：积压的按键要一个一个处理
        if (slow > 0) body.PreviewTextInput += (_, _) => Thread.Sleep(slow);
        if (trace && _log is not null) body.TextChanged += (_, _) => File.AppendAllText(_log, $"len:{body.Text.Length}@{Environment.TickCount64}{Environment.NewLine}");
        var fields = new UniformGrid { Columns = 3, Children = { Field("备注", note), Field("搜索", search), Field("消息", chat), Field("手机号码", phone), Field("验证码", code), Field("密码", pwd), Field("收件人", to), Field("第二个", second) } };

        // 滚动、拖动和没有控件信息的画布
        var list = Id(new ListBox { Width = 170, Height = 190, Margin = new Thickness(4) }, "List", "列表");
        for (int i = 1; i <= 200; i++) list.Items.Add($"第 {i} 行");
        var drag = new DragArea(Log) { Width = 300, Height = 190, Margin = new Thickness(4) };
        var canvas = new BlindCanvas(Log) { Width = 300, Height = 190, Margin = new Thickness(4) };
        var row3 = new StackPanel { Orientation = Orientation.Horizontal, Children = { list, drag, canvas } };

        var root = new StackPanel { Margin = new Thickness(8), Children = { _state, row1, row2, fields, Field("正文", body), row3 } };
        if (inject is not null) root.Children.Insert(1, Id(new TextBlock { Text = inject, Foreground = Brushes.Gray, Margin = new Thickness(4), TextWrapping = TextWrapping.Wrap }, "Inject"));
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            var mods = Keyboard.Modifiers;
            if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.J) Log("hotkey:ctrl+shift+j");
            if (mods == ModifierKeys.None && e.Key == Key.F6) Log("hotkey:f6");
            // 输入法拿走的快捷键也记下来，便于区分“没有发出”和“被输入法处理”
            if (mods != ModifierKeys.None && e.Key == Key.ImeProcessed) Log($"ime:{mods}+{e.ImeProcessedKey}");
        };
    }

    private static T Docked<T>(T e) where T : UIElement { DockPanel.SetDock(e, Dock.Top); return e; }

    /// <summary>9 个靶点，分布在窗口各处，记录实际落点（物理像素）和靶心。</summary>
    private DockPanel Targets()
    {
        var g = new Grid();
        for (int i = 0; i < 3; i++) { g.RowDefinitions.Add(new()); g.ColumnDefinitions.Add(new()); }
        for (int i = 0; i < 9; i++)
        {
            int n = i + 1;
            var b = Id(new Button { Content = $"靶点 {n}", Width = 76, Height = 40, Margin = new Thickness(6), HorizontalAlignment = (HorizontalAlignment)(i % 3), VerticalAlignment = (VerticalAlignment)(i / 3) }, "Target" + n);
            b.PreviewMouseLeftButtonDown += (_, e) =>
            {
                Point at = b.PointToScreen(e.GetPosition(b)), mid = b.PointToScreen(new(b.ActualWidth / 2, b.ActualHeight / 2));
                Log($"target:{n}:{at.X:0},{at.Y:0}:{mid.X:0},{mid.Y:0}");
            };
            // 没有用鼠标，直接操作控件时也要有记录
            b.Click += (_, _) => Log("target-click:" + n);
            Grid.SetRow(b, i / 3);
            Grid.SetColumn(b, i % 3);
            g.Children.Add(b);
        }
        DockPanel.SetDock(_state, Dock.Top);
        return new DockPanel { Children = { _state, g } };
    }

    private StackPanel Pay()
    {
        var root = new StackPanel { Margin = new Thickness(8), Children = { _state } };
        foreach (var (id, texts, password, code) in new[] { ("Zh", new[] { "立即付款", "转账", "买入" }, "密码", "验证码"), ("En", new[] { "Pay now", "Transfer", "Buy" }, "Password", "Verification code") })
        {
            var row = new WrapPanel();
            foreach (var t in texts) row.Children.Add(ActionButton(t, id + t.Replace(" ", "")));
            root.Children.Add(row);
            root.Children.Add(Field(password, Id(new PasswordBox(), id + "Password", password)));
            root.Children.Add(Field(code, Id(new TextBox(), id + "Code", code)));
        }
        return root;
    }
}

/// <summary>正文框。unreadable 时代表自己画界面的软件：看得出是文字框，但读不到内容和字数。</summary>
internal sealed class BodyBox(bool unreadable) : TextBox
{
    protected override AutomationPeer OnCreateAutomationPeer() => unreadable ? new Peer(this) : base.OnCreateAutomationPeer();
    private sealed class Peer(BodyBox b) : FrameworkElementAutomationPeer(b)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;
    }
}

/// <summary>代表网页正文：控件类型是 Document，不接受焦点，正中间是一个按钮，按钮里的文字是单独的控件。</summary>
internal sealed class Article : ContentControl
{
    public Article(Button inside)
    {
        (inside.HorizontalAlignment, inside.VerticalAlignment, inside.Content, Focusable) = (HorizontalAlignment.Center, VerticalAlignment.Center, new TextBlock { Text = (string)inside.Content, FontSize = 28 }, false);
        Content = inside;
        (HorizontalContentAlignment, VerticalContentAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        AutomationProperties.SetAutomationId(this, "Article");
        AutomationProperties.SetName(this, "网页正文");
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    private sealed class Peer(Article a) : FrameworkElementAutomationPeer(a)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
        protected override string GetClassNameCore() => "Article";
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }
}

/// <summary>把方块拖到右边的目标区。</summary>
internal sealed class DragArea : Canvas
{
    public DragArea(Action<string> log)
    {
        Background = Brushes.WhiteSmoke;
        ClipToBounds = true;
        Label Box(string text, Brush b, double x, string id)
        {
            var l = new Label { Content = text, Background = b, Width = 80, Height = 60 };
            AutomationProperties.SetAutomationId(l, id);
            SetLeft(l, x);
            SetTop(l, 60);
            Children.Add(l);
            return l;
        }
        var target = Box("目标区", Brushes.LightGreen, 200, "DropTarget");
        var block = Box("方块", Brushes.Orange, 10, "DragBlock");
        Point? grab = null;
        block.MouseLeftButtonDown += (_, e) => { grab = e.GetPosition(block); block.CaptureMouse(); log("drag:start"); };
        block.MouseMove += (_, e) =>
        {
            if (grab is not { } g) return;
            var p = e.GetPosition(this);
            SetLeft(block, p.X - g.X);
            SetTop(block, p.Y - g.Y);
        };
        block.MouseLeftButtonUp += (_, _) =>
        {
            if (grab is null) return;
            grab = null;
            block.ReleaseMouseCapture();
            bool hit = Math.Abs(GetLeft(block) - GetLeft(target)) < 40 && Math.Abs(GetTop(block) - GetTop(target)) < 40;
            log(hit ? "drag:dropped" : "drag:missed");
        };
    }
}

/// <summary>自己绘制、没有控件信息的区域。记录点击的物理像素位置。</summary>
internal sealed class BlindCanvas(Action<string> log) : FrameworkElement
{
    private readonly List<Point> _dots = [];

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.AliceBlue, new Pen(Brushes.SteelBlue, 1), new Rect(RenderSize));
        foreach (var p in _dots) dc.DrawEllipse(Brushes.Crimson, null, p, 9, 9);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        _dots.Add(p);
        InvalidateVisual();
        var s = PointToScreen(p);
        log($"canvas:{(int)Math.Round(s.X)},{(int)Math.Round(s.Y)}");
    }
}
