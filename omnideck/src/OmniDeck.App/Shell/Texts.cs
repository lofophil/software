using System.Windows;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Shell;

/// <summary>Interface texts. XAML uses DynamicResource with the same keys, so a switch shows at once.</summary>
public static class Texts
{
    public const string DefaultLanguage = AppSettings.DefaultLanguage;
    public static IReadOnlyList<string> Languages => AppSettings.Languages;

    private static ResourceDictionary? _current;

    public static string Language { get; private set; } = DefaultLanguage;

    public static void Apply(string language)
    {
        if (!Languages.Contains(language)) language = DefaultLanguage;
        var next = Load(language);
        var merged = Application.Current.Resources.MergedDictionaries;
        merged.Add(next);
        if (_current is not null) merged.Remove(_current);
        _current = next;
        Language = language;
    }

    public static ResourceDictionary Load(string language) =>
        new() { Source = new Uri($"/OmniDeck;component/Shell/Strings.{language}.xaml", UriKind.Relative) };

    public static string Get(string key) =>
        Application.Current.TryFindResource(key) as string ?? throw new KeyNotFoundException(key);

    public static string Format(string key, params object[] args) => string.Format(Get(key), args);
}
