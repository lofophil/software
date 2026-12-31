using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using OmniPilot.Engine;
using OmniPilot.Engine.Direct;
using OmniPilot.Engine.Tasks;

namespace OmniPilot.UI;

internal sealed record BarItem(string Text, string Side, string Key, DirectPlan? Plan)
{
    public override string ToString() => Texts.Current.Join(Text, Side);
}

/// <summary>输入条。失去焦点或按 Esc 时隐藏。</summary>
public partial class BarWindow : Window
{
    [DllImport("user32")] private static extern int SetForegroundWindow(nint h);

    private readonly EngineServices _engine;
    private int _version;
    private nint _before;

    internal BarWindow(EngineServices engine)
    {
        _engine = engine;
        InitializeComponent();
        Deactivated += (_, _) => { if (Quick.IsMouseCaptureWithin) return; Hide(); };
        engine.Core.Ui.Changed += () => Dispatcher.BeginInvoke(BuildQuick);
        engine.VoiceChanged += () => Dispatcher.BeginInvoke(BuildQuick);
        engine.Router.Changed += () => Dispatcher.BeginInvoke(ShowStatus);
        Texts.Current.Changed += () => { ShowStatus(); _ = SuggestAsync(); };
        BuildQuick();
        ShowStatus();
        Fill("", []);
    }

    private void BuildQuick()
    {
        Quick.Children.Clear();
        MainWindow.AddQuick(_engine, Quick);
    }

    internal void ShowStatus()
    {
        Permission.Text = Texts.Current["ui.permission." + _engine.Core.Permission switch { PermissionMode.ViewOnly => "view_only", PermissionMode.Auto => "auto", _ => "ask_each" }];
        Quota.Text = Say.Quota(_engine);
    }

    /// <summary>显示在鼠标所在屏幕的中间偏下，并记住原来的窗口，执行前还给它。</summary>
    internal void Open()
    {
        if (!IsVisible) _before = WindowService.Foreground() is { IsOwn: false } w ? w.Hwnd : 0;
        ShowStatus();
        Show();
        Place();
        Activate();
        Input.Focus();
        Input.SelectAll();
    }

    private void Place()
    {
        // 各屏幕缩放不同，用物理像素移动
        var h = new WindowInteropHelper(this).Handle;
        if (WindowService.Get(h) is not { } me || !Native.GetCursorPos(out var p)) return;
        var area = VirtualDesktop.Current().MonitorOf(new PixelPoint(p.X, p.Y)).Work;
        Native.SetWindowPos(h, 0, area.X + (area.Width - me.Bounds.Width) / 2, area.Y + area.Height / 2, 0, 0, 0x15);
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetCursorPos(out Point p);
        [DllImport("user32")] public static extern int SetWindowPos(nint h, nint after, int x, int y, int w, int ht, uint flags);
    }

    // ---------- 建议 ----------

    private void Typed(object s, TextChangedEventArgs e) => _ = SuggestAsync();

    internal async Task SuggestAsync()
    {
        int v = ++_version;
        var text = Input.Text.Trim();
        IReadOnlyList<DirectPlan> plans = [];
        if (text.Length > 0 && _engine.Tasks.Foreground is null)
        {
            try { plans = await Task.Run(() => _engine.Direct.Suggest(text)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { CoreLog.Error("查找建议出错", e); }
        }
        if (v == _version) Fill(text, plans);
    }

    /// <summary>列表是按哪段文字生成的。</summary>
    private string _filled = "";

    private void Fill(string text, IReadOnlyList<DirectPlan> plans)
    {
        _filled = text;
        var t = Texts.Current;
        var items = plans.Select((p, i) => new BarItem(p.Title, t["ui.bar.direct"], i == 0 ? "Enter" : "", p)).ToList();
        if (text.Length > 0)
        {
            var active = _engine.Router.State.Active;
            var brief = text.Length > 18 ? text[..18] + "…" : text;
            items.Add(new(t.Format(_engine.Tasks.Foreground is null ? "ui.bar.model" : "ui.bar.more", brief),
                _engine.Router.Usable ? t.Format("ui.bar.model_sub", _engine.Router.Name(active)) : t["ui.bar.no_source"], plans.Count == 0 ? "Enter" : "Ctrl+Enter", null));
        }
        List.ItemsSource = items;
        List.SelectedIndex = items.Count > 0 ? 0 : -1;
        ListArea.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- 键盘和提交 ----------

    private void Keys(object s, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Hide(); break;
            case Key.Down when List.Items.Count > 0: List.SelectedIndex = (List.SelectedIndex + 1) % List.Items.Count; break;
            case Key.Up when List.Items.Count > 0: List.SelectedIndex = (List.SelectedIndex + List.Items.Count - 1) % List.Items.Count; break;
            case Key.Enter when Input.IsKeyboardFocused: _ = RunAsync(List.SelectedItem as BarItem, Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Send(object s, RoutedEventArgs e) => _ = RunAsync(List.SelectedItem as BarItem);
    private void Clicked(object s, MouseButtonEventArgs e) { if (ItemsControl.ContainerFromElement(List, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: BarItem i }) _ = RunAsync(i); }

    internal async Task RunAsync(BarItem? item, bool modelOnly = false)
    {
        var text = Input.Text.Trim();
        if (text.Length == 0) return;
        // 列表还没有跟上刚输入的文字时，不能执行上一次的建议，改为按文字重新判断
        bool current = _filled == text;
        var plan = current && !modelOnly ? item?.Plan : null;
        modelOnly |= current && plan is null;
        _version++;
        Input.Clear();
        Hide();
        if (_before != 0) _ = SetForegroundWindow(_before); // 操作的对象是原来的窗口，不是输入条
        try
        {
            if (plan is not null) await _engine.Tasks.RunDirectAsync(plan);
            else await _engine.Tasks.SubmitAsync(new UserRequest(text) { ModelOnly = modelOnly });
        }
        catch (Exception e) { CoreLog.Error("提交出错", e); Input.Text = text; }
    }

    private void Drag(object s, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }

    /// <summary>测试用。</summary>
    internal async Task SetTextAsync(string s) { Input.Text = s; await SuggestAsync(); }
    internal IReadOnlyList<BarItem> Items => [.. List.Items.Cast<BarItem>()];
}
