using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OmniPilot.Core.Contracts;
using OmniPilot.UI;
using Forms = System.Windows.Forms;

namespace OmniPilot.App;

/// <summary>托盘图标。左键打开主界面，右键显示菜单；鼠标停留时写明有没有在听。</summary>
internal sealed class Tray : IDisposable
{
    private readonly AppHost _host;
    private readonly Forms.NotifyIcon _icon;
    private readonly System.Drawing.Icon _image;

    public Tray(AppHost host)
    {
        _host = host;
        using (var s = Application.GetResourceStream(new("pack://application:,,,/OmniPilot;component/Assets/OmniPilot.ico")).Stream)
            _image = new(s, Forms.SystemInformation.SmallIconSize);
        _icon = new() { Icon = _image, Text = "OmniPilot", Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) host.Ui.ShowMain(); };
        _icon.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Right) host.ShowMenu(); };
        host.Core.Sensing.Changed += OnSensing;
        Texts.Current.Changed += Update;
        Update();
    }

    private void OnSensing(SensingState s) => Application.Current?.Dispatcher.BeginInvoke(Update);

    private void Update()
    {
        var s = _host.Core.Sensing.State;
        var t = "OmniPilot\n" + _host.Core.Text[s.Hearing ? s.Uploading ? "core.status.mic_upload" : "core.status.mic_local" : "core.status.mic_off"];
        _icon.Text = t.Length > 127 ? t[..127] : t;
    }


    public void Dispose()
    {
        _host.Core.Sensing.Changed -= OnSensing;
        Texts.Current.Changed -= Update;
        _icon.Visible = false;
        _icon.Dispose();
        _image.Dispose();
    }
}

/// <summary>托盘图标和浮标的菜单。点别处或按 Esc 关闭。</summary>
internal sealed class TrayMenu : Window
{
    private bool _closing;

    public TrayMenu(AppHost host)
    {
        (WindowStyle, AllowsTransparency, Background, Topmost, ShowInTaskbar, ResizeMode) = (WindowStyle.None, true, System.Windows.Media.Brushes.Transparent, true, false, ResizeMode.NoResize);
        (SizeToContent, UseLayoutRounding, FontFamily, FontSize, Title) = (SizeToContent.WidthAndHeight, true, new("Microsoft YaHei UI, Microsoft YaHei, Segoe UI"), 14, host.Core.Text["app.tray"]);
        var list = new StackPanel { MinWidth = 220 };
        KeyboardNavigation.SetDirectionalNavigation(list, KeyboardNavigationMode.Cycle);
        void Item(string key, Action run)
        {
            var b = new Button { Content = host.Core.Text[key], Margin = new(0), MinHeight = 38 };
            b.SetResourceReference(StyleProperty, "Omni.Nav");
            b.Click += (_, _) => { Dismiss(); run(); };
            list.Children.Add(b);
        }
        void Line() { var l = new Border { Height = 1, Margin = new(0, 4, 0, 4) }; l.SetResourceReference(Border.BackgroundProperty, ThemeKeys.Border); list.Children.Add(l); }
        Item("app.tray.main", () => host.Ui.ShowMain());
        Item("app.tray.bar", host.Ui.ShowBar);
        Item("app.tray.stop", host.StopAll);
        Item("app.settings", () => host.ShowSettings());
        Line();
        Item("app.tray.exit", () => _ = host.ExitAsync());
        var box = new Border { CornerRadius = new(8), BorderThickness = new(1), Padding = new(6), Margin = new(6), Child = list };
        box.SetResourceReference(Border.BackgroundProperty, ThemeKeys.Window);
        box.SetResourceReference(Border.BorderBrushProperty, ThemeKeys.TextMuted);
        box.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, ThemeKeys.Text);
        Content = box;
        Deactivated += (_, _) => Dismiss();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Dismiss(); };
        Closing += (_, _) => _closing = true;
    }

    private void Dismiss() { if (!_closing) Close(); }

    public void ShowNearCursor()
    {
        Show();
        // 紧挨着鼠标，向上展开；在屏幕上边时放不下，就向下展开
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        var (p, a) = (Forms.Cursor.Position, Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea);
        double left = a.Left / scale, top = a.Top / scale, right = a.Right / scale, bottom = a.Bottom / scale, y = p.Y / scale;
        Left = Math.Clamp(p.X / scale - ActualWidth / 2, left, Math.Max(left, right - ActualWidth));
        Top = Math.Clamp(y - ActualHeight >= top ? y - ActualHeight : y, top, Math.Max(top, bottom - ActualHeight));
        Activate();
    }
}
