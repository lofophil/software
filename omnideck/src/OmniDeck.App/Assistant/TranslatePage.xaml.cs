using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Library;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.WeChat;
using OmniDeck.Core.Assistant;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Assistant;

/// <summary>Translates a text into Chinese and explains its sentences. The text comes from the right-click menu of a page, or is typed or pasted.</summary>
public partial class TranslatePage : UserControl
{
    private readonly AppServices _services;
    private readonly Func<AiConnection?> _connection;
    private readonly AssistantWork _work = new();
    private readonly ObservableCollection<AnswerRow> _results = [];
    private (string Text, TextOrigin? Origin) _taken = ("", null);
    private (string Text, TextOrigin? Origin) _translated = ("", null);
    private Func<string>? _status;
    private bool _isProblem;
    private bool _needsService;

    internal TranslatePage(MainWindow window, AppServices services, Func<AiConnection?> connection)
    {
        InitializeComponent();
        (_services, _connection) = (services, connection);
        SourceBox.MaxLength = PageText.LongestPart;
        SourceBox.TextChanged += (_, _) => ShowOrigin();
        Results.ItemsSource = _results;
        _work.Changed += ShowButtons;

        var preferences = Preferences.Of(services);
        preferences.LanguageChanged += ShowLanguage;
        window.Closed += (_, _) =>
        {
            _work.Stop();
            preferences.LanguageChanged -= ShowLanguage;
        };
    }

    internal IReadOnlyList<AnswerRow> Answers => _results;

    /// <summary>The page the text in the field comes from. A text the user wrote or pasted belongs to no page.</summary>
    private TextOrigin? Origin => SourceBox.Text.Trim() is { Length: > 0 } text && _taken.Text.Contains(text, StringComparison.Ordinal) ? _taken.Origin : null;

    /// <summary>For a text from a page. An empty one means that nothing was found where the user clicked.</summary>
    internal Task TranslateAsync(string text, TextOrigin? origin)
    {
        text = PageText.Tidy(text);
        if (text.Length == 0)
        {
            ShowStatus(() => Texts.Get("Translate.NothingThere"), isProblem: true);
            return Task.CompletedTask;
        }
        var part = PageText.Shorten(text, PageText.LongestPart);
        SourceBox.Text = part.Text;
        _taken = (SourceBox.Text, origin);
        ShowOrigin();
        Scroll.ScrollToTop();
        return TranslateAsync(explain: true, isShortened: !part.IsWhole);
    }

    private async void OnExplain(object sender, RoutedEventArgs e) => await TranslateAsync(explain: true);
    private async void OnOnly(object sender, RoutedEventArgs e) => await TranslateAsync(explain: false);
    private void OnStop(object sender, RoutedEventArgs e) => _work.Stop();

    internal Task TranslateAsync(bool explain, bool isShortened = false)
    {
        var text = SourceBox.Text.Trim();
        var connection = _connection();
        var problem = text.Length == 0 ? "Translate.NeedsText" : connection is null ? "Assistant.NoService" : null;
        if (problem is not null)
        {
            ShowStatus(() => Texts.Get(problem), isProblem: true);
            _needsService = problem == "Assistant.NoService";
            return Task.CompletedTask;
        }
        ShowStatus(isShortened ? () => Texts.Format("Translate.Shortened", PageText.LongestPart) : null);
        var origin = Origin;
        return _work.RunAsync(async cancel =>
        {
            _results.Clear();
            After.Visibility = Visibility.Collapsed;
            var translation = new AnswerRow("", () => Texts.Get("Translate.Translation"));
            _results.Add(translation);
            translation.Say(() => Texts.Get(explain ? "Translate.Explaining" : "Translate.Translating"));
            try
            {
                var answer = await new AssistantRequests(AiAccess.Of(_services).Client).TranslateAsync(connection!, text, explain, cancel);
                translation.Answer(new AiAnswer(answer.Translation, answer.IsComplete || answer.Parts.Count > 0));
                foreach (var (part, words) in answer.Parts)
                {
                    var row = new AnswerRow("", () => TitleOf(part));
                    // Only the last part can be the one that was cut off.
                    row.Answer(new AiAnswer(words, answer.IsComplete || (part, words) != answer.Parts[^1]));
                    _results.Add(row);
                }
                _translated = (text, origin);
                SaveButton.Visibility = origin is null ? Visibility.Collapsed : Visibility.Visible;
                After.Visibility = Visibility.Visible;
            }
            catch (AiException problem)
            {
                translation.Fail(problem, _services.Log);
            }
            catch (OperationCanceledException)
            {
                translation.Say(() => Texts.Get("Assistant.Stopped"));
                throw;
            }
        });
    }

    private static string TitleOf(ExplanationPart part) => part switch
    {
        ExplanationPart.Structure => Texts.Get("Translate.Structure"),
        ExplanationPart.Grammar => Texts.Get("Translate.Grammar"),
        _ => Texts.Get("Translate.Words"),
    };

    private string Everything() => string.Join("\n\n", _results.Where(r => r.HasText).Select(r => $"{r.Title}\n{r.Text}"));

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        _services.System.CopyText($"{_translated.Text}\n\n{Everything()}".ReplaceLineEndings());
        ShowStatus(() => Texts.Get("Assistant.Copied"));
    }

    /// <summary>The original becomes the saved text and the explanation its note, so that both can be searched.</summary>
    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_translated.Origin is not { } origin) return;
        // The account may have been removed since. Then the favourite belongs to none.
        long? account = origin.AccountId is { } id && _services.Accounts.Find(id) is not null ? id : null;
        var favorites = FavoriteService.Of(_services);
        if (origin.Url is { } url) favorites.SaveWithNote(url, origin.Title, account, _translated.Text, Everything());
        else favorites.SaveWithNote(WeChatTools.Site, origin.Title, _translated.Text, Everything());
        ShowStatus(() => Texts.Get("Translate.Saved"));
    }

    // ---- Showing ----

    private void ShowOrigin() => OriginText.Text = Origin is { } origin ? Texts.Format("Translate.From", origin.Name) : "";

    private void ShowLanguage()
    {
        foreach (var row in _results) row.Refresh();
        ShowOrigin();
        var needsService = _needsService;
        ShowStatus(_status, _isProblem);
        _needsService = needsService;
    }

    /// <summary>The message that no service is set up is not true any more.</summary>
    internal void ServiceReady()
    {
        if (_needsService) ShowStatus(null);
    }

    private void ShowButtons()
    {
        ExplainButton.IsEnabled = OnlyButton.IsEnabled = !_work.IsRunning;
        StopButton.Visibility = _work.IsRunning ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowStatus(Func<string>? status, bool isProblem = false)
    {
        (_status, _isProblem, _needsService) = (status, isProblem, false);
        StatusText.Text = status?.Invoke() ?? "";
        StatusText.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
        StatusText.SetResourceReference(ForegroundProperty, isProblem ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }
}
