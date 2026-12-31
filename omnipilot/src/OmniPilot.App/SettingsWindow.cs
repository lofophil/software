using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using OmniPilot.App.Pages;
using OmniPilot.Core.Contracts;
using OmniPilot.UI;

namespace OmniPilot.App;

/// <summary>设置窗口的一页。Refresh 更新由代码拼成的文字和状态。</summary>
internal abstract class SettingsPage : StackPanel
{
    public abstract void Refresh();
    protected static Texts T => Texts.Current;
    protected Window? Owner => Window.GetWindow(this);
    protected void Add(params UIElement[] items) { foreach (var i in items) Children.Add(i); }
}

/// <summary>设置窗口。改动立即保存和生效，没有“确定”按钮。</summary>
public sealed class SettingsWindow : ThemedWindow
{
    private readonly AppHost _host;
    private readonly (string Id, string Key, Func<SettingsPage> Make)[] _pages;
    private readonly Dictionary<string, SettingsPage> _made = [];
    private readonly Dictionary<string, Button> _nav = [];
    private readonly ScrollViewer _right = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    private readonly DispatcherTimer _timer;
    private int _pending;
    private bool _closed;

    public string Page { get; private set; } = "";

    internal SettingsWindow(AppHost host)
    {
        _host = host;
        (Width, Height, MinWidth, MinHeight, WindowStartupLocation) = (1200, 800, 820, 520, WindowStartupLocation.CenterScreen);
        SetBinding(TitleProperty, Form.Text("app.settings"));
        _pages =
        [
            ("general", "app.general", () => new GeneralPage(host)), ("quota", "app.quota", () => new QuotaPage(host)), ("model", "app.model", () => new ModelPage(host)),
            ("voice", "app.voice", () => new VoicePage(host)), ("permission", "app.permission", () => new PermissionPage(host)), ("game", "app.game", () => new GamePage(host)),
            ("privacy", "app.privacy", () => new PrivacyPage(host)), ("about", "app.about", () => new AboutPage(host)),
        ];

        var list = new StackPanel { Margin = new(12, 20, 12, 12) };
        foreach (var (id, key, _) in _pages)
        {
            var b = Form.Button(key, () => Go(id), "Omni.Nav", new(0, 0, 0, 6));
            _nav[id] = b;
            list.Children.Add(b);
        }
        var left = new Border { Width = 210, BorderThickness = new(0, 0, 1, 0), Child = list };
        left.SetResourceReference(Border.BackgroundProperty, ThemeKeys.Panel);
        left.SetResourceReference(Border.BorderBrushProperty, ThemeKeys.Border);
        DockPanel.SetDock(left, Dock.Left);
        Content = new DockPanel { Children = { left, _right } };

        host.Core.Settings.Changed += OnSetting;
        host.Engine.Router.Changed += Queue;
        host.Engine.Vault.Changed += Queue;
        host.Assist.Voice.Changed += Queue;
        T.Changed += Queue;
        // 费用、额度重置时间等随时间变化
        _timer = new(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => { if (IsVisible) Refresh(); }, Dispatcher);
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            host.Core.Settings.Changed -= OnSetting;
            host.Engine.Router.Changed -= Queue;
            host.Engine.Vault.Changed -= Queue;
            host.Assist.Voice.Changed -= Queue;
            T.Changed -= Queue;
        };
        Go("general");
    }

    private static Texts T => Texts.Current;

    private void OnSetting(string key) => Queue();

    /// <summary>变化可能很密（例如音量），合并成一次更新。</summary>
    private void Queue()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Volatile.Write(ref _pending, 0);
            if (!_closed) Refresh(); // 关闭前排队的更新不再执行：退出时数据库可能已经关闭
        });
    }

    internal void Refresh() => Current.Refresh();
    internal SettingsPage Current => _made[Page];

    public void Go(string id)
    {
        var page = _pages.First(p => p.Id == id);
        if (!_made.TryGetValue(id, out var content))
        {
            _made[id] = content = page.Make();
            (content.Margin, content.MaxWidth, content.HorizontalAlignment) = (new(36, 28, 36, 36), 940, HorizontalAlignment.Left);
        }
        Page = id;
        foreach (var (k, b) in _nav)
        {
            b.FontWeight = k == id ? FontWeights.Bold : FontWeights.Normal;
            b.SetResourceReference(BackgroundProperty, k == id ? ThemeKeys.AccentSoft : ThemeKeys.Panel);
            AutomationProperties.SetItemStatus(b, k == id ? "selected" : "");
        }
        content.Refresh();
        _right.Content = content;
        _right.ScrollToTop();
        if (id is "quota" or "model") _ = _host.CheckSourcesAsync();
    }
}
