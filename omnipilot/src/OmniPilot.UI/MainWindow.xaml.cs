using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Windows.Threading;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine;
using OmniPilot.Engine.Tasks;
using Path = System.Windows.Shapes.Path;

namespace OmniPilot.UI;

public partial class MainWindow : ThemedWindow
{
    private readonly EngineServices _engine;
    private readonly ObservableCollection<TaskView> _views = [];
    private readonly HashSet<long> _dirty = [];
    private readonly DispatcherTimer _timer;
    private readonly StatusView _status;
    private bool _statusDirty = true;

    internal MainWindow(EngineServices engine)
    {
        _engine = engine;
        InitializeComponent();
        Side.DataContext = _status = new StatusView(engine);
        Tasks.ItemsSource = _views;
        // 回答生成时变化很频繁，合并成每秒最多 10 次更新
        // 只在窗口显示时运行；带回调的构造函数会立即启动，所以不用它
        _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) => Flush();
        IsVisibleChanged += (_, _) => { if (IsVisible) { MarkAll(); Flush(); _timer.Start(); } else _timer.Stop(); };
        engine.Tasks.Changed += t => { lock (_dirty) { _dirty.Add(t.Id); _statusDirty = true; } };
        engine.Core.History.Changed += id => { lock (_dirty) { _dirty.Add(id); _statusDirty = true; } };
        engine.Router.Changed += MarkStatus;
        engine.Core.Sensing.Changed += _ => MarkStatus();
        engine.Core.Settings.Changed += _ => MarkStatus();
        engine.Core.Ui.Changed += () => Dispatcher.BeginInvoke(BuildEntries);
        engine.VoiceChanged += () => Dispatcher.BeginInvoke(BuildEntries);
        Texts.Current.Changed += MarkAll;
        BuildEntries();
        MarkAll();
    }

    private void MarkStatus() { lock (_dirty) _statusDirty = true; }
    private void MarkAll() { lock (_dirty) { foreach (var t in _engine.Tasks.Recent) _dirty.Add(t.Id); _statusDirty = true; } }

    /// <summary>把积累的变化显示出来。测试直接调用。</summary>
    internal void Flush()
    {
        List<long> ids;
        bool status;
        lock (_dirty) { ids = [.. _dirty]; _dirty.Clear(); (status, _statusDirty) = (_statusDirty, false); }
        var recent = _engine.Tasks.Recent;
        // 后台任务的用时要一直更新
        ids.AddRange(recent.Where(t => t.Background && !t.Ended).Select(t => t.Id));
        if (ids.Count > 0)
        {
            bool end = Scroll.VerticalOffset >= Scroll.ScrollableHeight - 40;
            foreach (var gone in _views.Where(v => !recent.Contains(v.Task)).ToList()) _views.Remove(gone);
            foreach (var t in recent)
            {
                var v = _views.FirstOrDefault(x => x.Task == t);
                if (v is null) { _views.Add(v = new(t, _engine)); end = true; }
                else if (!ids.Contains(t.Id)) continue;
                v.Update();
            }
            Empty.Visibility = _views.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (end) Scroll.ScrollToEnd();
        }
        if (status) _status.Update();
    }

    // ---------- 入口 ----------

    /// <summary>左侧和快捷按钮都来自 core 登记的入口，不写死。</summary>
    private void BuildEntries()
    {
        NavTop.Children.Clear();
        NavBottom.Children.Clear();
        Quick.Children.Clear();
        NavTop.Children.Add(Entry(new("talk", "ui.talk", Icons.Chat, 0, () => Input.Focus()), "Omni.Nav", true));
        foreach (var e in _engine.Core.Ui.Entries.Where(e => !UiServices.IsQuick(e)))
            (e.Order >= UiServices.BottomOrder ? NavBottom : NavTop).Children.Add(Entry(e, "Omni.Nav", false));
        AddQuick(_engine, Quick);
    }

    internal static void AddQuick(EngineServices engine, Panel to)
    {
        if (engine.Voice is { } voice)
        {
            var b = Entry(new("bar.hold", "ui.hold", Icons.Microphone, 0, () => { }), "Omni.Soft", false);
            void Enabled() => b.IsEnabled = voice.Available;
            b.PreviewMouseLeftButtonDown += (_, _) => { b.CaptureMouse(); voice.Press(); };
            b.PreviewMouseLeftButtonUp += (_, _) => { b.ReleaseMouseCapture(); };
            b.LostMouseCapture += (_, _) => voice.Release(); // 鼠标移出或窗口切换时也要松开
            b.PreviewKeyDown += (_, e) => { if (e.Key == Key.Space && !e.IsRepeat) voice.Press(); };
            b.PreviewKeyUp += (_, e) => { if (e.Key == Key.Space) voice.Release(); };
            voice.Changed += () => b.Dispatcher.BeginInvoke(Enabled);
            Enabled();
            to.Children.Add(b);
        }
        foreach (var e in engine.Core.Ui.Entries.Where(UiServices.IsQuick)) to.Children.Add(Entry(e, "Omni.Soft", false));
    }

    private static Button Entry(UiEntry e, string style, bool selected)
    {
        var icon = new Path { Data = System.Windows.Media.Geometry.Parse(e.Icon) };
        icon.SetResourceReference(StyleProperty, "Omni.Icon");
        var text = new TextBlock { Margin = new(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding($"[{e.TextKey}]") { Source = Texts.Current });
        if (selected) { text.FontWeight = FontWeights.Bold; icon.SetResourceReference(Shape.StrokeProperty, ThemeKeys.Accent); }
        else if (style == "Omni.Nav") icon.SetResourceReference(Shape.StrokeProperty, ThemeKeys.TextMuted);
        var b = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, text } }, Tag = e.Id };
        b.SetResourceReference(StyleProperty, style);
        b.SetBinding(AutomationProperties.NameProperty, new System.Windows.Data.Binding($"[{e.TextKey}]") { Source = Texts.Current });
        if (selected) b.SetResourceReference(BackgroundProperty, ThemeKeys.AccentSoft);
        if (style == "Omni.Soft") b.Margin = new(0, 0, 8, 4);
        b.Click += (_, _) => e.Open();
        return b;
    }

    // ---------- 操作 ----------

    private void InputKey(object s, KeyEventArgs e)
    {
        // Shift+Enter 换行
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        Submit(Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }

    private void Send(object s, RoutedEventArgs e) => Submit(false);

    private async void Submit(bool modelOnly)
    {
        var text = Input.Text.Trim();
        if (text.Length == 0) return;
        Input.Clear();
        Hide(); // 操作的是别的软件，主界面不能挡住；进度和结果在浮标上，也不会自己再打开
        try { await _engine.Tasks.SubmitAsync(new(text) { ModelOnly = modelOnly }); }
        catch (Exception e)
        {
            CoreLog.Error("提交出错", e);
            Input.Text = text;
            _engine.Core.Notifier.Show(new(NoticeKind.Warning, Texts.Current["ui.submit_failed"], Texts.Current["ui.submit_failed_text"], [], []));
        }
    }

    private static TaskView View(object s) => (TaskView)((FrameworkElement)s).DataContext;
    private void StopTask(object s, RoutedEventArgs e) => _engine.Tasks.Stop(View(s).Task.Id);
    private async void ContinueTask(object s, RoutedEventArgs e) { var id = View(s).Task.Id; Hide(); await _engine.Tasks.ResumeAsync(id); }
    private void ChooseOption(object s, RoutedEventArgs e) { var o = (TaskOption)((FrameworkElement)s).DataContext; Hide(); o.Choose(); }

    private async void RecheckSource(object s, RoutedEventArgs e)
    {
        Recheck.IsEnabled = false;
        try { await _engine.Router.CheckAsync(_engine.Router.State.Selected, CancellationToken.None, true); }
        finally { Recheck.IsEnabled = true; }
    }

    private void OpenLink(object s, RequestNavigateEventArgs e)
    {
        if (e.Uri.IsAbsoluteUri) Reading.OpenWeb(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    /// <summary>定位到一个任务。</summary>
    internal void Reveal(long taskId)
    {
        Flush();
        if (_views.FirstOrDefault(v => v.Task.Id == taskId) is { } v && Tasks.ItemContainerGenerator.ContainerFromItem(v) is FrameworkElement f) f.BringIntoView();
    }

    internal void FocusInput() => Input.Focus();
}
