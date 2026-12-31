using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Overlay;

namespace OmniPilot.UI;

/// <summary>界面文字的绑定来源。切换语言后，已经显示的窗口立即更新。</summary>
public sealed class Texts : INotifyPropertyChanged
{
    public static Texts Current { get; } = new();
    private ITextCatalog? _catalog;
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>语言改变后在界面线程触发，用来更新由代码拼成的文字。</summary>
    public event Action? Changed;

    public string this[string key] => _catalog?[key] ?? key;
    public string Format(string key, params object?[] args) => _catalog?.Format(key, args) ?? key;
    public bool English => _catalog?.Language == "en";
    /// <summary>把切换语言前显示的提示换成现在的语言。</summary>
    public string Again(string shown) => _catalog?.Again(shown) ?? shown;
    /// <summary>用逗号连接，空白的不要。用作列表条目的辅助功能名称。</summary>
    public string Join(params string[] parts) => string.Join(English ? ", " : "，", parts.Where(p => p.Length > 0));
    /// <summary>由代码建立的控件使用的绑定，切换语言后自动更新。</summary>
    public static BindingBase Bind(string key) => new Binding($"[{key}]") { Source = Current, Mode = BindingMode.OneWay };

    internal void Use(ITextCatalog c, Dispatcher d)
    {
        if (_catalog is not null) _catalog.Changed -= Raise;
        _catalog = c;
        _dispatcher = d;
        c.Changed += Raise;
        Update();
    }

    private Dispatcher? _dispatcher;
    private void Raise() => _dispatcher?.BeginInvoke(Update);
    private void Update() { PropertyChanged?.Invoke(this, new(Binding.IndexerName)); Changed?.Invoke(); }
}

/// <summary>XAML 中的文字：{ui:Text ui.send}。其他模块也可以使用。</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TextExtension(string key) : MarkupExtension
{
    [ConstructorArgument("key")] public string Key { get; set; } = key;
    public override object ProvideValue(IServiceProvider p) => new Binding($"[{Key}]") { Source = Texts.Current, Mode = BindingMode.OneWay }.ProvideValue(p);
}

/// <summary>把颜色和控件样式放进 Application.Resources，设置或系统改变时整体替换。</summary>
public sealed class ThemeManager : IDisposable
{
    private readonly Application _app;
    private readonly ISettings _settings;
    private ResourceDictionary _colors;
    public ThemeName Current { get; private set; }

    public ThemeManager(Application app, ISettings settings)
    {
        (_app, _settings) = (app, settings);
        Current = ThemeSetting.Resolve(settings);
        _colors = ThemePalette.Build(Current);
        app.Resources.MergedDictionaries.Add(_colors);
        app.Resources.MergedDictionaries.Add(new() { Source = new("pack://application:,,,/OmniPilot.UI;component/Styles.xaml") });
        settings.Changed += OnSetting;
        SystemEvents.UserPreferenceChanged += OnSystem;
    }

    private void OnSetting(string key) { if (key == SettingKeys.Theme) _app.Dispatcher.BeginInvoke(Refresh); }
    private void OnSystem(object s, UserPreferenceChangedEventArgs e) { if (e.Category == UserPreferenceCategory.General) _app.Dispatcher.BeginInvoke(Refresh); }

    private void Refresh()
    {
        var now = ThemeSetting.Resolve(_settings);
        if (now == Current) return;
        Current = now;
        var next = ThemePalette.Build(now);
        var all = _app.Resources.MergedDictionaries;
        all[all.IndexOf(_colors)] = next;
        _colors = next;
        foreach (var w in _app.Windows.OfType<ThemedWindow>()) w.PaintTitleBar(now);
    }

    public void Dispose()
    {
        _settings.Changed -= OnSetting;
        SystemEvents.UserPreferenceChanged -= OnSystem;
    }
}

/// <summary>普通窗口的基类：字体、背景和标题栏跟随主题。Assist 和设置窗口也用它。</summary>
public class ThemedWindow : Window
{
    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint h, int attribute, in int value, int size);
    [DllImport("user32")] private static extern nint SendMessageW(nint h, int message, nint w, nint l);
    [DllImport("user32")] private static extern nint GetForegroundWindow();

    public ThemedWindow()
    {
        SetResourceReference(BackgroundProperty, ThemeKeys.Window);
        SetResourceReference(ForegroundProperty, ThemeKeys.Text);
        FontFamily = new("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;
        SourceInitialized += (_, _) => PaintTitleBar(UiServices.Theme?.Current ?? ThemeName.Light);
    }

    internal void PaintTitleBar(ThemeName t)
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0) return;
        _ = DwmSetWindowAttribute(h, 20, t == ThemeName.Dark ? 1 : 0, 4);
        if (!IsVisible) return;
        // 已经显示的窗口不会因为属性改变而重画标题栏，换一次激活外观再换回来
        const int ncActivate = 0x86;
        int active = GetForegroundWindow() == h ? 1 : 0;
        _ = SendMessageW(h, ncActivate, 1 - active, 0);
        _ = SendMessageW(h, ncActivate, active, 0);
    }
}

/// <summary>20×20 的线条图标。</summary>
public static class Icons
{
    public const string Chat = "M3 4h14v10H9l-4 3v-3H3z";
    public const string Search = "M9 3a6 6 0 1 0 0 12a6 6 0 1 0 0-12M13.5 13.5L17.5 17.5";
    public const string History = "M10 3a7 7 0 1 0 7 7M10 6v4l3 2M17 3v4h-4";
    public const string Microphone = "M10 3a2.5 2.5 0 0 1 2.5 2.5v4a2.5 2.5 0 0 1-5 0v-4A2.5 2.5 0 0 1 10 3M5 9.5a5 5 0 0 0 10 0M10 14.5V17M7 17h6";
    public const string Eye = "M2 10C6 3.5 14 3.5 18 10C14 16.5 6 16.5 2 10M10 7.5a2.5 2.5 0 1 0 0 5a2.5 2.5 0 1 0 0-5";
    public const string Warning = "M10 3l8 14H2zM10 8v4M10 14v.6";
    public const string Switch = "M3 7h13M13 4l3 3l-3 3M17 13H4M7 10l-3 3l3 3";
    public const string Check = "M4 10.5l4 4l8-9";
    public const string Cross = "M5 5l10 10M15 5L5 15";
    public const string Circle = "M10 4a6 6 0 1 0 0 12a6 6 0 1 0 0-12";
    public const string Running = "M10 4a6 6 0 1 0 0 12a6 6 0 1 0 0-12M10 8.6a1.4 1.4 0 1 0 0 2.8a1.4 1.4 0 1 0 0-2.8";
}
