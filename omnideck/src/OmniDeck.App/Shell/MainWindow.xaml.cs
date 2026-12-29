using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using OmniDeck.App.Columns;
using OmniDeck.App.Settings;
using OmniDeck.App.Workspaces;

namespace OmniDeck.App.Shell;

public partial class MainWindow : Window
{
    private const string RuntimeDownloadPage = "https://developer.microsoft.com/microsoft-edge/webview2/";
    private readonly AppServices _services;

    public MainWindow(AppServices services, long workspaceId)
    {
        InitializeComponent();
        _services = services;
        Decks = new WindowDecks(this, services, workspaceId);
        Favorites = new Library.FavoritesDock(this, services);
        Assistant = new Assistant.AssistantDock(this, services);
        Trends = new Trends.TrendsDock(this, services); // after the assistant, whose summaries it draws
        WeChat = new WeChat.WeChatDock(this, services);
        Tray.Of(services).Attach(this);
        _ = new ClosingGuard(this, () => Decks.All.SelectMany(d => d.Creating)
            .Concat(services.Popups.Where(p => p.Owner == this).Select(p => p.Creating))); // they are closed together with this window

        PreviewKeyDown += (_, e) => e.Handled = Shortcuts.Run(services, this, e);
        _ = new MaximizeHotKey(services, this);
        StateChanged += (_, _) => KeepContentOnScreen();
        SizeChanged += (_, _) => KeepContentOnScreen();
    }

    /// <summary>The workspace on screen. It changes when the user switches.</summary>
    public DeckView Deck => Decks.Current;

    /// <summary>Opens the pages. The window is already usable while they load.</summary>
    public async Task LoadAsync()
    {
        if (!_services.Web.IsRuntimeInstalled())
        {
            _services.Log.Write("webview2-runtime-missing");
            AddButton.IsEnabled = false;
            DeckHost.Content = RuntimeMissingPanel();
            return;
        }
        await Decks.LoadAsync();
    }

    public void BringForward()
    {
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Show();
        Activate();
    }

    private UIElement RuntimeMissingPanel()
    {
        var download = new Button { Padding = new Thickness(14, 6, 14, 6), HorizontalAlignment = HorizontalAlignment.Center };
        download.SetResourceReference(StyleProperty, "AccentButtonStyle");
        download.SetResourceReference(ContentProperty, "Runtime.Download");
        download.Click += (_, _) => _services.System.OpenExternal(RuntimeDownloadPage);
        var title = new TextBlock { FontSize = 18, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
        title.SetResourceReference(TextBlock.TextProperty, "Runtime.Title");
        var body = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 12, 0, 20) };
        body.SetResourceReference(TextBlock.TextProperty, "Runtime.Body");
        return new StackPanel { Width = 420, VerticalAlignment = VerticalAlignment.Center, Children = { title, body, download } };
    }

    private async void OnAddColumn(object sender, RoutedEventArgs e) => await Deck.ShowAddDialogAsync();

    private void OnSettings(object sender, RoutedEventArgs e) => OpenSettings();

    /// <param name="showAi">Begins with the AI services instead of the basic settings.</param>
    internal void OpenSettings(bool showAi = false)
    {
        var settings = new SettingsWindow(_services) { Owner = this };
        if (showAi) settings.ShowAi();
        settings.ShowDialog();
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximizeRestore(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Windows lets a maximised window reach a few pixels past the screen and cuts that part off.
    /// With our own title bar the cut would go through the content, so the content moves inwards.
    /// </summary>
    private void KeepContentOnScreen()
    {
        var margin = new Thickness();
        var hwnd = new WindowInteropHelper(this).Handle;
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (WindowState == WindowState.Maximized && GetWindowRect(hwnd, out var window)
            && GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* nearest */), ref monitor))
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            margin = new Thickness(
                Math.Max(0, monitor.Work.Left - window.Left) / dpi.DpiScaleX, Math.Max(0, monitor.Work.Top - window.Top) / dpi.DpiScaleY,
                Math.Max(0, window.Right - monitor.Work.Right) / dpi.DpiScaleX, Math.Max(0, window.Bottom - monitor.Work.Bottom) / dpi.DpiScaleY);
        }
        Root.Margin = margin;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Int4 { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Int4 Monitor, Work; public int Flags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Int4 rect);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
