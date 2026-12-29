using System.Runtime.CompilerServices;
using OmniDeck.App.Shell;
using OmniDeck.App.Themes;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Settings;

/// <summary>Saves a changed setting and puts it into effect at once. There is one per <see cref="AppServices"/>.</summary>
public sealed class Preferences
{
    private static readonly ConditionalWeakTable<AppServices, Preferences> All = [];
    private readonly AppServices _services;
    private readonly AppSettings _saved;

    private Preferences(AppServices services)
    {
        _services = services;
        _saved = new AppSettings(services.Db);
    }

    public static Preferences Of(AppServices services) => All.GetValue(services, s => new Preferences(s));

    public string Language => _saved.Language;
    public AppTheme Theme => _saved.Theme;
    public bool CloseToTray => _saved.CloseToTray;

    /// <summary>See <see cref="AppSettings.CopiesWords"/>.</summary>
    public bool CopiesWords
    {
        get => _saved.CopiesWords;
        set => _saved.CopiesWords = value;
    }

    /// <summary>See <see cref="AppSettings.AddsArticles"/>.</summary>
    public bool AddsArticles
    {
        get => _saved.AddsArticles;
        set => _saved.AddsArticles = value;
    }

    public event Action? CloseToTrayChanged;

    /// <summary>For texts that were put together in code; the others change by themselves.</summary>
    public event Action? LanguageChanged;

    /// <summary>Before the first window and the first page exist.</summary>
    public void ApplyAtStart()
    {
        Texts.Apply(Language);
        _services.Web.Language = Language; // the browser takes its language only when it starts
        ThemeSwitch.Apply(_services, Theme);
    }

    public void SetLanguage(string language)
    {
        if (language == Language) return;
        _saved.Language = language;
        Texts.Apply(language);
        // Texts that were put together in code are made again.
        _services.RaiseAccountsChanged();
        WorkspaceManager.Of(_services).RaiseChanged();
        LanguageChanged?.Invoke();
    }

    public void SetTheme(AppTheme theme)
    {
        if (theme == Theme) return;
        _saved.Theme = theme;
        ThemeSwitch.Apply(_services, theme);
    }

    public void SetCloseToTray(bool on)
    {
        if (on == CloseToTray) return;
        _saved.CloseToTray = on;
        CloseToTrayChanged?.Invoke();
    }
}
