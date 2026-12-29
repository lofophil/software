using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Assistant;

/// <summary>A company in the list. Its name depends on the language.</summary>
internal sealed record ServiceChoice(AiProvider Provider, string Name)
{
    /// <summary>The list shows this, and a screen reader reads it.</summary>
    public override string ToString() => Name;
}

/// <summary>
/// Questions about what the platforms show, and translations with grammar. It stands beside the columns and never covers a page.
/// Nothing is read or sent before the user presses a button or chooses the entry in the right-click menu.
/// </summary>
public partial class AssistantPanel : UserControl
{
    private readonly MainWindow _window;
    private readonly AiAccess _ai;
    private AiProvider? _chosen; // for this window, until the program ends
    private bool _filling;

    public AssistantPanel(MainWindow window, AppServices services)
    {
        InitializeComponent();
        _window = window;
        _ai = AiAccess.Of(services);
        AskHost.Content = Ask = new AskPage(window, services, () => Connection);
        TranslateHost.Content = Translate = new TranslatePage(window, services, () => Connection);

        var preferences = Preferences.Of(services);
        _ai.Settings.Changed += Fill;
        preferences.LanguageChanged += Fill;
        window.Closed += (_, _) =>
        {
            _ai.Settings.Changed -= Fill;
            preferences.LanguageChanged -= Fill;
        };
        Fill();
    }

    public event Action? CloseRequested;

    internal AskPage Ask { get; }
    internal TranslatePage Translate { get; }

    /// <summary>The service picked here, or null as long as none is set up.</summary>
    internal AiConnection? Connection => Services.SelectedItem is ServiceChoice choice ? _ai.Settings.Connect(choice.Provider) : null;

    internal Task TranslateAsync(string text, TextOrigin? origin)
    {
        TranslateTab.IsChecked = true;
        return Translate.TranslateAsync(text, origin);
    }

    internal Task SummarizeAsync(string text, string source, string site)
    {
        AskTab.IsChecked = true;
        return Ask.SummarizeTextAsync(text, source, site);
    }

    private void Fill()
    {
        _filling = true;
        var choices = _ai.Settings.Ready.Select(p => new ServiceChoice(p, AiAccess.NameOf(p))).ToList();
        var shown = _chosen ?? _ai.Settings.Default;
        Services.ItemsSource = choices;
        Services.SelectedItem = choices.Find(c => c.Provider == shown) ?? choices.Find(c => c.Provider == _ai.Settings.Default);
        _filling = false;
        ServiceRow.Visibility = choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoServiceText.Visibility = choices.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (choices.Count == 0) return;
        Ask.ServiceReady();
        Translate.ServiceReady();
    }

    private void OnService(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && Services.SelectedItem is ServiceChoice choice) _chosen = choice.Provider;
    }

    private void OnSetup(object sender, RoutedEventArgs e) => _window.OpenSettings(showAi: true);

    private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
