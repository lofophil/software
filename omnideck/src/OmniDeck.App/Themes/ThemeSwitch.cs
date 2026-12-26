using System.Windows;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Shell;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Themes;

/// <summary>Light or dark for the windows of the app, and the matching preference for web pages.</summary>
public static class ThemeSwitch
{
    private static ResourceDictionary? _light;

    /// <summary>The windows only. Setting Application.ThemeMode directly would leave out the changes in Light.xaml.</summary>
    public static void ShowWindows(bool dark)
    {
        Application.Current.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        var merged = Application.Current.Resources.MergedDictionaries;
        if (_light is not null) merged.Remove(_light);
        _light = dark ? null : new ResourceDictionary { Source = new Uri("/OmniDeck;component/Themes/Light.xaml", UriKind.Relative) };
        // The theme of Windows is the first dictionary, and the last one counts.
        if (_light is not null) merged.Add(_light);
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
}
