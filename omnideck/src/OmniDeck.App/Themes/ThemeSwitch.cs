using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Shell;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Themes;

/// <summary>Light or dark for the windows of the app, and the matching preference for web pages.</summary>
public static class ThemeSwitch
{
    private static ResourceDictionary? _light;
    private static bool _isDark;

    /// <summary>Also for windows that are opened later.</summary>
    static ThemeSwitch() =>
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((window, _) => ColorTitleBar((Window)window)));

    /// <summary>The windows only. Setting Application.ThemeMode directly would leave out the changes in Light.xaml.</summary>
    public static void ShowWindows(bool dark)
    {
        Application.Current.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        var merged = Application.Current.Resources.MergedDictionaries;
        if (_light is not null) merged.Remove(_light);
        _light = dark ? null : new ResourceDictionary { Source = new Uri("/OmniDeck;component/Themes/Light.xaml", UriKind.Relative) };
        // The theme of Windows is the first dictionary, and the last one counts.
        if (_light is not null) merged.Add(_light);

        _isDark = dark;
        foreach (Window window in Application.Current.Windows) ColorTitleBar(window);
    }

    /// <summary>
    /// Panels in windows of their own and sign-in windows have the title bar of Windows. WPF changes its colour only on
    /// Windows 11; Windows Server 2022 can do it as well. Versions that cannot ignore this.
    /// </summary>
    private static void ColorTitleBar(Window window)
    {
        if (window.WindowStyle == WindowStyle.None || WindowChrome.GetWindowChrome(window) is not null) return; // draws its own
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return; // not shown yet
        var dark = _isDark ? 1 : 0;
        if (DwmSetWindowAttribute(handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int)) != 0) return;
        // Before Windows 11 the bar keeps its old colour until it is drawn for the other state. Nothing is really activated.
        var active = window.IsActive ? 1 : 0;
        SendMessage(handle, 0x0086 /* WM_NCACTIVATE */, 1 - active, 0);
        SendMessage(handle, 0x0086, active, 0);
    }

    public static void Apply(AppServices services, AppTheme theme)
    {
        var dark = theme == AppTheme.Dark;
        ShowWindows(dark);

        // Sites that offer a dark version follow this. The app does not change any page itself.
        var scheme = dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
        services.Web.ColorScheme = scheme;
        var open = services.Decks.SelectMany(d => d.Views).Select(v => v.Web).Concat(services.Popups.Select(p => p.Web));
        foreach (var web in open)
            if (web?.CoreWebView2 is { } core) core.Profile.PreferredColorScheme = scheme;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(IntPtr hwnd, int message, nint w, nint l);
}
