using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OmniDeck.App.Columns;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Assistant;
using OmniDeck.Core.Data;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Assistant;

/// <summary>The columns of one workspace.</summary>
public sealed record SourceGroup(string Workspace, IReadOnlyList<SourceRow> Rows)
{
    /// <summary>A screen reader reads this for the entry in the list.</summary>
    public override string ToString() => Workspace;
}

/// <summary>A column that can be searched and summarised, in any workspace. Its page may be closed.</summary>
public sealed class SourceRow(long columnId, Account account, string workspace, bool isChecked, Action<bool> remember) : ObservableObject
{
    private bool _isChecked = isChecked;

    public long ColumnId { get; } = columnId;
    public string Site { get; } = account.Site;
    public string Workspace { get; } = workspace;
    public string Title => $"{Texts.SiteName(Site)} · {account.Name}";
    public string FullTitle => Texts.Format("Ask.InWorkspace", Title, Workspace);

    /// <summary>Why the column is not chosen by itself.</summary>
    public string Note => HasNote ? Texts.Get(Platform.BySite(Site) is null ? "Ask.CustomSite" : "Ask.PrivateSite") : "";
    public bool HasNote { get; } = !SearchPages.Has(account.Site);

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (Set(ref _isChecked, value)) remember(value);
        }
    }

    /// <summary>A screen reader reads this for the entry in the list.</summary>
    public override string ToString() => FullTitle;
}

/// <summary>
/// A question for the platforms of all workspaces. A sentence becomes keywords first. Then the search pages of the platforms are opened
/// in the columns, their words are read, each platform is summarised, and the summaries are compared. Columns nobody sees are opened for it.
/// </summary>
public partial class AskPage : UserControl
{
    /// <summary>Some companies allow only a few requests at the same time.</summary>
    private const int AtTheSameTime = 3;

    /// <summary>The search begins with the question itself when the keywords take longer. Changed by tests.</summary>
    internal static TimeSpan WordsLimit { get; set; } = TimeSpan.FromSeconds(45);

    private readonly MainWindow _window;
    private readonly AppServices _services;
    private readonly WorkspaceManager _workspaces;
    private readonly Func<AiConnection?> _connection;
    private readonly CancellationTokenSource _closed = new();
    private readonly AssistantWork _work = new();
    private readonly Dictionary<long, bool> _checked = [];
    private readonly ObservableCollection<AnswerRow> _results = [];
    private string _asked = "";
    private string? _wordsOf; // the question the keywords on screen were made from
    private Func<Task>? _again; // the last search, with keywords from the AI instead of the text itself
    private Func<string>? _status;
    private bool _isProblem;
    private bool _needsService;

    internal AskPage(MainWindow window, AppServices services, Func<AiConnection?> connection)
    {
        InitializeComponent();
        (_window, _services, _workspaces, _connection) = (window, services, WorkspaceManager.Of(services), connection);
        Results.ItemsSource = _results;
        _work.Changed += ShowButtons;
        QuestionBox.TextChanged += OnQuestionChanged;
        ShowWords(null, null);

        var preferences = Preferences.Of(services);
        _workspaces.Changed += Fill;
        _workspaces.ColumnsChanged += Fill;
        preferences.LanguageChanged += ShowLanguage;
        IsVisibleChanged += (_, _) => Fill();
        window.Closed += (_, _) =>
        {
            _work.Stop();
            _closed.Cancel();
            _workspaces.Changed -= Fill;
            _workspaces.ColumnsChanged -= Fill;
            preferences.LanguageChanged -= ShowLanguage;
        };
    }

    internal IReadOnlyList<SourceGroup> Groups => (IReadOnlyList<SourceGroup>?)Sources.ItemsSource ?? [];
    internal IReadOnlyList<SourceRow> Rows => [.. Groups.SelectMany(g => g.Rows)];
    internal IReadOnlyList<AnswerRow> Answers => _results;

    /// <summary>Raised when a question is finished and at least one column was summarised. Not after a stop.</summary>
    internal event Action<AiProvider, Findings>? Summarized;

    // ---- Columns ----

    /// <summary>All saved columns, in the order of the side rail. Workspaces that were not opened yet are included.</summary>
    private void Fill()
    {
        if (!IsVisible) return;
        var groups = _services.Columns.Workspaces().ConvertAll(w => new SourceGroup(w.Name, _services.Columns.Columns(w.Id).ConvertAll(c => Row(w, c))));
        groups.RemoveAll(g => g.Rows.Count == 0);
        // The name is part of the comparison, because a workspace can be renamed.
        if (!Keys(groups).SequenceEqual(Keys(Groups))) Sources.ItemsSource = groups;
        NoSources.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowAll();

        static IEnumerable<(long, string)> Keys(IEnumerable<SourceGroup> groups) => groups.SelectMany(g => g.Rows).Select(r => (r.ColumnId, r.Workspace));

        // A platform with a search page is meant by "ask the platforms". Private messages and other sites only when the user says so.
        SourceRow Row(Workspace workspace, DeckColumn column)
        {
            var account = _services.Accounts.Find(column.AccountId)!;
            return new SourceRow(column.Id, account, workspace.Name, _checked.GetValueOrDefault(column.Id, SearchPages.Has(account.Site)), isChecked =>
            {
                _checked[column.Id] = isChecked;
                ShowAll();
            });
        }
    }

    private void OnAll(object sender, RoutedEventArgs e)
    {
        var rows = Rows;
        var check = !rows.All(r => r.IsChecked);
        foreach (var row in rows) row.IsChecked = check;
        ShowAll(); // also when nothing has changed, because the click has changed the box itself
    }

    /// <summary>The box for all columns is filled when only some of them are chosen.</summary>
    private void ShowAll()
    {
        var rows = Rows;
        var chosen = rows.Count(r => r.IsChecked);
        AllBox.IsChecked = chosen == 0 ? false : chosen == rows.Count ? true : null;
        AllBox.Content = Texts.Format("Ask.All", chosen, rows.Count);
        AllBox.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowLanguage()
    {
        Sources.ItemsSource = null;
        Fill();
        foreach (var row in _results) row.Refresh();
        var needsService = _needsService;
        ShowStatus(_status, _isProblem);
        _needsService = needsService;
    }

    /// <summary>The message that no service is set up is not true any more.</summary>
    internal void ServiceReady()
    {
        if (_needsService) ShowStatus(null);
    }

    // ---- Words ----

    /// <summary>What is in the boxes for keywords. Null when they are empty.</summary>
    private SearchWords? Typed
    {
        get
        {
            var words = WordsBox.Text.Trim();
            var others = OtherWords.Visibility == Visibility.Visible ? OtherWordsBox.Text.Trim() : words;
            return words.Length + others.Length == 0 ? null : new SearchWords(words.Length > 0 ? words : others, others.Length > 0 ? others : words);
        }
    }

    /// <summary>What the summary is about. Keywords alone are enough.</summary>
    private string Topic => QuestionBox.Text.Trim() is { Length: > 0 } question ? question : Typed?.Chinese ?? "";

    /// <param name="question">What the words were made from. Null without words.</param>
    private void ShowWords(SearchWords? words, string? question)
    {
        _wordsOf = null;
        var differ = words is not null && words.Chinese != words.International;
        (WordsBox.Text, OtherWordsBox.Text) = (words?.Chinese ?? "", differ ? words!.International : "");
        OtherWords.Visibility = differ ? Visibility.Visible : Visibility.Collapsed;
        WordsLabel.SetResourceReference(TextBlock.TextProperty, differ ? "Ask.WordsChinese" : "Ask.Words");
        _wordsOf = question;
    }

    /// <summary>Words made from one question do not belong to the next. Those the user has typed stay.</summary>
    private void OnQuestionChanged(object sender, TextChangedEventArgs e)
    {
        if (_wordsOf is not null && _wordsOf != QuestionBox.Text.Trim()) ShowWords(null, null);
        OfferWords(null);
    }

    private void OnWordsChanged(object sender, TextChangedEventArgs e) => OfferWords(null);

    /// <param name="again">What the button does. Null when the last search had keywords from the AI, or its text is not in the boxes any more.</param>
    private void OfferWords(Func<Task>? again)
    {
        _again = again;
        MakeWordsButton.Visibility = again is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnMakeWords(object sender, RoutedEventArgs e)
    {
        if (_again is { } again) await again();
    }

    private async void OnWordsKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _work.IsRunning) return;
        e.Handled = true;
        await GoAsync();
    }

    /// <summary>
    /// The words to search for. Keywords are used as they were typed and are sent to nobody. Only a sentence is turned into keywords by
    /// the AI service; when that is not possible, the sentence itself is searched. The note says what was done.
    /// </summary>
    /// <param name="always">The user wants keywords from the AI, whatever the text looks like.</param>
    /// <returns>IsMade is true when the words are from the AI, also after the user has changed them.</returns>
    private async Task<(SearchWords Words, Func<string>? Note, bool IsMade)> WordsAsync(string topic, bool always, CancellationToken cancel)
    {
        OfferWords(null);
        var plain = Typed ?? new SearchWords(topic);
        if (!always)
        {
            if (_wordsOf is not null && Typed is not null) return (plain, null, true);
            if (Typed is not null || !SearchWords.IsSentence(topic)) return (plain, () => Texts.Get("Ask.WordsAsTyped"), false);
        }
        if (_connection() is not { } connection) return (plain, () => Texts.Get("Ask.WordsNoService"), false);

        ShowStatus(() => Texts.Get("Ask.MakingWords"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(WordsLimit);
        try
        {
            if (await new AssistantRequests(AiAccess.Of(_services).Client).WordsAsync(connection, topic, limit.Token) is { } words)
            {
                if (Topic == topic) ShowWords(words, topic); // the user may be typing the next question already
                return (words, () => Texts.Get("Ask.WordsMade"), true);
            }
            _services.Log.Write("assistant-words-not-understood");
        }
        catch (AiException problem)
        {
            _services.Log.Write("assistant-words-failed", error: problem);
            return (plain, () => Texts.Get("Ask.WordsFailed") + Environment.NewLine + AiAccess.Explain(problem), false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            _services.Log.Write("assistant-words-too-slow");
        }
        return (plain, () => Texts.Get("Ask.WordsFailed"), false);
    }

    // ---- Searching ----

    private async void OnSearch(object sender, RoutedEventArgs e) => await SearchAsync();

    /// <summary>Opens the search pages. Completes when they are on their way, not when they have arrived.</summary>
    internal Task SearchAsync(bool makeWords = false)
    {
        var topic = Topic;
        if (topic.Length == 0)
        {
            ShowStatus(() => Texts.Get("Ask.NeedsQuestion"), isProblem: true);
            return Task.CompletedTask;
        }
        return RunAsync(async cancel =>
        {
            var (words, note, isMade) = await WordsAsync(topic, makeWords, cancel);
            var opened = OpenSearchPages(words);
            if (opened > 0 && !isMade) OfferWords(() => SearchAsync(makeWords: true));
            if (opened == 0) ShowStatus(() => Texts.Get("Ask.NothingToSearch"), isProblem: true);
            else ShowStatus(WithNote(note, () => Texts.Format("Ask.Searching", opened)));
        });
    }

    private static Func<string> WithNote(Func<string>? note, Func<string> text) => note is null ? text : () => note() + Environment.NewLine + text();

    /// <summary>After a stop, no message may say that something is still going on.</summary>
    private Task RunAsync(Func<CancellationToken, Task> work) => _work.RunAsync(async cancel =>
    {
        try
        {
            await work(cancel);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            ShowStatus(() => Texts.Get("Assistant.Stopped"));
            throw;
        }
    });

    /// <returns>Number of columns that show a search page now.</returns>
    private int OpenSearchPages(SearchWords words)
    {
        var opened = 0;
        foreach (var row in Rows.Where(r => r.IsChecked))
        {
            if (SearchPages.For(row.Site, words.For(row.Site)) is not { } url || _workspaces.FindColumn(row.ColumnId, _window) is not { } column) continue;
            _ = VisitAsync(column, url);
            opened++;
        }
        return opened;
    }

    /// <summary>A page nobody sees is kept running until its results have arrived.</summary>
    private async Task VisitAsync(ColumnView column, string url)
    {
        using var use = column.Use();
        try
        {
            await column.VisitAsync(url);
            await column.ArriveAsync(_closed.Token);
        }
        catch (OperationCanceledException)
        {
            // The window was closed.
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            _services.Log.Write("assistant-search-failed", column.Column.Id, e); // the page was closed or has failed; reading it says so
        }
    }

    // ---- Searching and summarising in one go ----

    private async void OnGo(object sender, RoutedEventArgs e) => await GoAsync();

    internal Task GoAsync(bool makeWords = false)
    {
        var (topic, chosen) = (Topic, Rows.Where(r => r.IsChecked).ToList());
        if ((topic.Length == 0 ? "Ask.NeedsQuestion" : chosen.Count == 0 ? "Ask.NeedsSource" : null) is { } problem)
        {
            ShowStatus(() => Texts.Get(problem), isProblem: true);
            return Task.CompletedTask;
        }
        return RunAsync(async cancel =>
        {
            var (words, note, isMade) = await WordsAsync(topic, makeWords, cancel);
            var opened = OpenSearchPages(words);
            if (opened > 0 && !isMade) OfferWords(() => GoAsync(makeWords: true));
            if (_connection() is not { } connection)
            {
                // The search pages are of use also without a summary.
                ShowStatus(WithNote(opened == 0 ? null : note, () => Texts.Get("Assistant.NoService")), isProblem: true);
                _needsService = true;
                return;
            }
            if (opened > 0) ShowStatus(WithNote(note, () => Texts.Format("Ask.Going", opened)));
            await SummarizeAsync(connection, topic, chosen, isMade || opened == 0 ? null : note, cancel);
        });
    }

    // ---- Summarising ----

    private async void OnSummarize(object sender, RoutedEventArgs e) => await SummarizeAsync();

    /// <summary>Reads what the columns show now, without searching.</summary>
    internal Task SummarizeAsync()
    {
        var question = Topic;
        var chosen = Rows.Where(r => r.IsChecked).ToList();
        var problem = question.Length == 0 ? "Ask.NeedsQuestion" : chosen.Count == 0 ? "Ask.NeedsSource" : null;
        var connection = _connection();
        problem ??= connection is null ? "Assistant.NoService" : null;
        ShowStatus(problem is null ? null : () => Texts.Get(problem), isProblem: true);
        _needsService = problem == "Assistant.NoService";
        return problem is null ? RunAsync(cancel => SummarizeAsync(connection!, question, chosen, null, cancel)) : Task.CompletedTask;
    }

    /// <param name="note">What the user should know about the search, also at the end.</param>
    private async Task SummarizeAsync(AiConnection connection, string question, List<SourceRow> chosen, Func<string>? note, CancellationToken cancel)
    {
        _asked = question;
        _results.Clear();
        After.Visibility = TrendsButton.Visibility = Visibility.Collapsed;
        var requests = new AssistantRequests(AiAccess.Of(_services).Client);
        var language = Texts.Language;
        var isOneWorkspace = chosen.DistinctBy(s => s.Workspace).Count() == 1;
        var rows = chosen.ConvertAll(s => (Source: s, Row: new AnswerRow(s.Site, () => isOneWorkspace ? s.Title : s.FullTitle)));
        var pages = new Dictionary<AnswerRow, string>();
        var readAt = DateTime.Now;
        foreach (var (_, row) in rows) _results.Add(row);
        ShowResults();
        try
        {
            using (var free = new SemaphoreSlim(AtTheSameTime))
                await Task.WhenAll(rows.Select(r => SummarizeOneAsync(r.Source, r.Row, free)));

            // An answer must not look as if it covered platforms that could not be read.
            var missing = rows.Where(r => !r.Row.HasText).Select(r => r.Row).ToList();
            ShowStatus(WithNote(note, () => missing.Count == 0
                ? Texts.Format("Ask.Done", rows.Count)
                : Texts.Format("Ask.DoneExcept", rows.Count - missing.Count, missing.Count, string.Join(Texts.Get("Ask.Separator"), missing.Select(r => r.Title)))));

            var summaries = rows.Where(r => r.Row.HasText).Select(r => new SourceSummary(r.Source.Title, r.Row.Text)).ToList();
            if (summaries.Count >= 2) await CombineAsync(summaries); // the only summary is the answer already
            cancel.ThrowIfCancellationRequested();
            if (summaries.Count == 0) return;
            TrendsButton.Visibility = Visibility.Visible;
            Summarized?.Invoke(connection.Provider, new Findings(question, readAt,
                [.. rows.Where(r => r.Row.HasText).Select(r => new Finding(r.Source.Site, r.Source.Title, r.Row.Text, pages[r.Row]))], [.. missing.Select(r => r.Title)]));
        }
        finally
        {
            // After a stop, nothing may look as if it were still going on.
            foreach (var row in _results.Where(r => cancel.IsCancellationRequested && r is { HasText: false, IsProblem: false })) row.Say(() => Texts.Get("Assistant.Stopped"));
            After.Visibility = _results.Any(r => r.HasText) ? Visibility.Visible : Visibility.Collapsed;
        }

        async Task CombineAsync(List<SourceSummary> summaries)
        {
            var all = new AnswerRow("", () => Texts.Get("Ask.Combined"));
            _results.Insert(0, all);
            all.Say(() => Texts.Get("Ask.Combining"));
            try
            {
                all.Answer(await requests.CombineAsync(connection, question, summaries, language, cancel));
            }
            catch (AiException problem)
            {
                all.Fail(problem, _services.Log);
            }
        }

        async Task SummarizeOneAsync(SourceRow source, AnswerRow row, SemaphoreSlim free)
        {
            row.Say(() => Texts.Get("Ask.Reading"));
            var (page, problem) = await ReadAsync(source, cancel);
            cancel.ThrowIfCancellationRequested();
            if (page is null)
            {
                row.Say(() => Texts.Get(problem), isProblem: true);
                return;
            }
            pages[row] = page.Text;
            row.Say(() => Texts.Format(page.IsWhole ? "Ask.Summarizing" : "Ask.SummarizingStart", page.Text.Length));
            await free.WaitAsync(cancel);
            try
            {
                row.Answer(await requests.SummarizeAsync(connection, question, source.Title, page.Text, language, cancel));
            }
            catch (AiException failure)
            {
                row.Fail(failure, _services.Log);
            }
            finally
            {
                free.Release();
            }
        }
    }

    /// <summary>The words of a column. A closed page is opened first, and a paused one goes on.</summary>
    /// <returns>Either the text, or the key of the reason why there is none.</returns>
    private async Task<(ReadText? Page, string Problem)> ReadAsync(SourceRow source, CancellationToken cancel)
    {
        if (_workspaces.FindColumn(source.ColumnId, _window) is not { } column) return (null, "Ask.NotOpen");
        using var use = column.Use();
        try
        {
            await column.ArriveAsync(cancel);
            if (column.HasFailed) return (null, "Ask.CannotOpen");
            if (column.Web?.CoreWebView2 is not { } core) return (null, "Ask.NotOpen");
            if (AssistantMenu.IsSignInPage(core.Source)) return (null, "Ask.SignInPage");
            var page = await PageText.ReadPageAsync(core);
            if (page is not { Text.Length: > 0 }) return (null, page is null ? "Ask.NoReply" : "Ask.NoText");
            var asksForPassword = await PageText.AsksForPasswordAsync(core);
            // Many platforms ask visitors to sign in at the address of the search itself.
            if ((asksForPassword || Platform.BySite(source.Site) is not null) && SignInPages.IsOnlyRequest(page.Text, asksForPassword)) return (null, "Ask.SignInPage");
            return (page, "");
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            _services.Log.Write("assistant-read-failed", source.ColumnId, e); // the page was closed or has failed meanwhile
            return (null, "Ask.NotOpen");
        }
    }

    private void OnStop(object sender, RoutedEventArgs e) => _work.Stop();

    private void OnTrends(object sender, RoutedEventArgs e) => _window.Trends.Show();

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        // What could not be read is part of the result.
        var parts = _results.Select(r => $"{r.Title}\n{(r.HasText ? r.Text : r.State)}").Prepend(_asked);
        _services.System.CopyText(string.Join("\n\n", parts).ReplaceLineEndings());
        ShowStatus(() => Texts.Get("Assistant.Copied"));
    }

    // ---- Showing ----

    /// <summary>With many columns the answers would begin below the edge of the window.</summary>
    private void ShowResults()
    {
        UpdateLayout();
        Scroll.ScrollToVerticalOffset(Scroll.VerticalOffset + Results.TranslatePoint(new Point(), Scroll).Y - 4);
    }

    private void ShowButtons()
    {
        GoButton.IsEnabled = SearchButton.IsEnabled = SummarizeButton.IsEnabled = MakeWordsButton.IsEnabled = !_work.IsRunning;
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
