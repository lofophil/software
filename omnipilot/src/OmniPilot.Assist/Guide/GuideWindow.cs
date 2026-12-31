using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OmniPilot.Core.Contracts;
using OmniPilot.UI;

namespace OmniPilot.Assist.Guide;

/// <summary>“教我点哪里”的底部条：先输入问题，指导期间显示“重新标出”和“结束指导”。</summary>
public sealed class GuideWindow : ThemedWindow
{
    private readonly GuideController _guide;
    private readonly TextBox _question = new() { Width = 420, MinHeight = 38 };
    private readonly Button _start = new() { MinHeight = 38, Margin = new(10, 0, 0, 0) }, _next = new() { Margin = new(10, 0, 0, 0) }, _again = new() { Margin = new(10, 0, 0, 0) }, _end = new() { Margin = new(10, 0, 0, 0) };
    private readonly TextBlock _title = new() { FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap }, _hint = new() { FontSize = 13, Margin = new(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _ask;
    private readonly DockPanel _run;
    private static Texts T => Texts.Current;

    public GuideWindow(GuideController guide)
    {
        _guide = guide;
        (WindowStyle, ResizeMode, Topmost, ShowInTaskbar, SizeToContent, Width) = (WindowStyle.None, ResizeMode.NoResize, true, true, SizeToContent.Height, 760);
        SetResourceReference(BorderBrushProperty, ThemeKeys.Accent);
        BorderThickness = new(1.4);
        _hint.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextMuted);
        _start.SetResourceReference(StyleProperty, "Omni.Primary");
        _end.SetResourceReference(StyleProperty, "Omni.StopButton");
        var close = new Button { MinHeight = 38, Margin = new(10, 0, 0, 0) };
        close.Click += (_, _) => Close();
        _ask = new() { Orientation = Orientation.Horizontal, Children = { _question, _start, close } };
        var icon = new System.Windows.Shapes.Path { Data = System.Windows.Media.Geometry.Parse(Icons.Eye), Margin = new(0, 0, 12, 0) };
        icon.SetResourceReference(StyleProperty, "Omni.Icon");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _next, _again, _end }, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(buttons, Dock.Right);
        _run = new() { Children = { buttons, icon, new StackPanel { Children = { _title, _hint }, VerticalAlignment = VerticalAlignment.Center } } };
        Content = new StackPanel { Margin = new(18, 14, 18, 14), Children = { _ask, _run } };

        _start.Click += (_, _) => Begin(_question.Text);
        _question.KeyDown += (_, e) => { if (e.Key == Key.Enter) Begin(_question.Text); };
        _next.Click += (_, _) => _ = _guide.NextAsync();
        _again.Click += (_, _) => _ = _guide.State == GuideState.Failed ? Task.CompletedTask : _guide.ReMarkAsync();
        _end.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        void Words()
        {
            Title = T["assist.guide"];
            _question.Tag = T["assist.guide.hint"];
            System.Windows.Automation.AutomationProperties.SetName(_question, T["assist.guide.hint"]);
            (_start.Content, close.Content, _next.Content, _again.Content, _end.Content) = (T["assist.guide.start"], T["assist.cancel"], T["assist.guide.next_button"], T["assist.guide.again"], T["assist.guide.end"]);
            Draw();
        }
        T.Changed += Words;
        _guide.Changed += Later;
        Closing += (_, e) => { _guide.End(); };
        Closed += (_, _) => { T.Changed -= Words; _guide.Changed -= Later; };
        Loaded += (_, _) =>
        {
            var a = SystemParameters.WorkArea;
            (Left, Top) = (a.Left + (a.Width - ActualWidth) / 2, a.Bottom - ActualHeight - 26);
            _question.Focus();
        };
        Words();
    }

    private void Later() => Dispatcher.BeginInvoke(Draw);

    internal void Begin(string question) { if (question.Trim().Length > 0) _ = _guide.StartAsync(question.Trim()); }

    private void Draw()
    {
        var s = _guide.State;
        (_ask.Visibility, _run.Visibility) = (s == GuideState.Idle ? Visibility.Visible : Visibility.Collapsed, s == GuideState.Idle ? Visibility.Collapsed : Visibility.Visible);
        bool waiting = s == GuideState.Waiting;
        _title.Text = waiting && _guide.Step > 0 ? T.Format(_guide.Total > 0 ? "assist.guide.step" : "assist.guide.step_only", _guide.Step, _guide.Total) + _guide.Text : _guide.Text;
        _hint.Text = waiting ? T["assist.guide.auto"] : T["assist.guide.only"];
        _next.Visibility = _again.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
    }
}
