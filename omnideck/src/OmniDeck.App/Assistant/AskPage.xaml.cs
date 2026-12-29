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
/// <param name="homeUrl">The start address of the column.</param>
public sealed class SourceRow(long columnId, Account account, string homeUrl, string workspace, bool isChecked, Action<bool> remember) : ObservableObject
{
    private bool _isChecked = isChecked;

    public long ColumnId { get; } = columnId;
    public string Site { get; } = account.Site;
    public string Workspace { get; } = workspace;
    public string Title => ColumnNames.Of(account, homeUrl);
    public string FullTitle => Texts.Format("Ask.InWorkspace", Title, Workspace);

    /// <summary>Why the column is not chosen by itself.</summary>
    public string Note => HasNote ? Texts.Get(Platform.BySite(Site) is null ? "Ask.CustomSite" : Site == Platform.WeChatArticles ? "Ask.ArticleSite" : "Ask.PrivateSite") : "";
    public bool HasNote => !CanSearch;

    public bool CanSearch { get; } = IsSearched(account.Site, homeUrl);

    /// <summary>It searches for articles of WeChat accounts, which sometimes needs the help of the user.</summary>
    internal bool FindsArticles => CanSearch && Site == Platform.WeChatArticles;

    /// <summary>A single article belongs to the platform it was found with, but it must stay on screen when that platform is searched.</summary>
    internal static bool IsSearched(string site, string homeUrl) =>
        SearchPages.Has(site) && (site != Platform.WeChatArticles || ArticleSearch.IsSearchColumn(site, homeUrl));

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
    private SearchWords? _made; // these keywords, before the user has changed any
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
        ArticlesBox.Visibility = Rows.Any(r => r.FindsArticles) ? Visibility.Collapsed : Visibility.Visible;
        ArticlesBox.IsChecked = Preferences.Of(_services).AddsArticles;
        ShowAll();

        static IEnumerable<(long, string)> Keys(IEnumerable<SourceGroup> groups) => groups.SelectMany(g => g.Rows).Select(r => (r.ColumnId, r.Workspace));

        // A platform with a search page is meant by "ask the platforms". Private messages and other sites only when the user says so.
        SourceRow Row(Workspace workspace, DeckColumn column)
        {
            var account = _services.Accounts.Find(column.AccountId)!;
            return new SourceRow(column.Id, account, column.HomeUrl, workspace.Name, _checked.GetValueOrDefault(column.Id, SourceRow.IsSearched(account.Site, column.HomeUrl)), isChecked =>
            {
                _checked[column.Id] = isChecked;
                ShowAll();
            });
        }
    }

    private void OnArticles(object sender, RoutedEventArgs e) => Preferences.Of(_services).AddsArticles = ArticlesBox.IsChecked == true;

    /// <summary>
    /// The articles of WeChat accounts came with a later version, so the columns of many users do not hold them. The first search adds
    /// the column, unless the user has unchecked the box. Nothing else changes.
    /// </summary>
    private void AddArticles()
    {
        if (ArticlesBox.Visibility != Visibility.Visible || ArticlesBox.IsChecked != true || Rows.Any(r => r.FindsArticles)) return;
        var account = _services.Accounts.ForSite(Platform.WeChatArticles).FirstOrDefault() ?? _services.Accounts.Create(Platform.WeChatArticles, Texts.Get("Default.Account"));
        _window.Deck.AddAtEnd(account, new Uri(ArticleSearch.StartPage));
        Fill();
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
        ShowAllSteps();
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
        (_wordsOf, _made) = (null, null);
        var differ = words is not null && words.Chinese != words.International;
        (WordsBox.Text, OtherWordsBox.Text) = (words?.Chinese ?? "", differ ? words!.International : "");
        OtherWords.Visibility = differ ? Visibility.Visible : Visibility.Collapsed;
        WordsLabel.SetResourceReference(TextBlock.TextProperty, differ ? "Ask.WordsChinese" : "Ask.Words");
        (_wordsOf, _made) = (question, question is null ? null : words);
    }

    /// <summary>
    /// Words made from one question do not belong to the next. Those the user has typed stay, also when the words in the box were made
    /// from the question at first.
    /// </summary>
    private void OnQuestionChanged(object sender, TextChangedEventArgs e)
    {
        if (_wordsOf is not null && _wordsOf != QuestionBox.Text.Trim())
        {
            var areTwo = OtherWords.Visibility == Visibility.Visible;
            var (first, second) = (OfUser(WordsBox.Text, _made?.Chinese), areTwo ? OfUser(OtherWordsBox.Text, _made?.International) : "");
            if (first.Length > 0 && second.Length > 0) (_wordsOf, _made) = (null, null); // both stay as they are
            else ShowWords(first.Length + second.Length > 0 ? new SearchWords(first + second) : null, null);
        }
        OfferWords(null);

        static string OfUser(string typed, string? made) => typed.Trim() is var words && words != made?.Trim() ? words : "";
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
        AddArticles();
        return RunAsync(async cancel =>
        {
            var (words, note, isMade) = await WordsAsync(topic, makeWords, cancel);
            var opened = OpenSearchPages(words);
            if (opened > 0 && !isMade) OfferWords(() => SearchAsync(makeWords: true));
            if (opened == 0) ShowStatus(() => Texts.Get("Ask.NothingToSearch"), isProblem: true);
            else ShowStatus(WithNote(note, () => Texts.Format("Ask.Searching", opened)));
            _onlySearched = opened > 0;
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
        BeginSearch();
        var opened = 0;
        foreach (var row in Rows.Where(r => r is { IsChecked: true, CanSearch: true }))
        {
            if (SearchPages.For(row.Site, words.For(row.Site)) is not { } url || _workspaces.FindColumn(row.ColumnId, _window) is not { } column) continue;
            if (row.FindsArticles) _visits[row.ColumnId] = FindArticlesAsync(row, column, url, SearchPages.Tidy(words.For(row.Site)), _search);
            else _ = VisitAsync(column, url);
            opened++;
        }
        if (opened > 0) OfferToWeChat(SearchPages.Tidy(words.Chinese));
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
        var topic = Topic;
        if (topic.Length > 0) AddArticles();
        var chosen = Rows.Where(r => r.IsChecked).ToList();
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
        _onlySearched = false;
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
        var isOneWorkspace = chosen.DistinctBy(s => s.Workspace).Count() == 1;
        var round = _round = new Round(connection, question, chosen.ConvertAll(s => new RoundRow(s, new AnswerRow(s.Site, () => isOneWorkspace ? s.Title : s.FullTitle))), note);
        foreach (var row in round.Rows) _results.Add(row.Answer);
        ShowAllSteps();
        ShowResults();
        await FinishAsync(round, async () =>
        {
            await Task.WhenAll(round.Rows.Select(r => SummarizeOneAsync(round, r, cancel)));
            return true;
        }, cancel);
    }

    /// <summary>
    /// One question and all its answers. It is kept after the first overall answer, because a platform that needs the help of the user can
    /// still be added to it.
    /// </summary>
    /// <param name="note">What the user should know about the search.</param>
    private sealed class Round(AiConnection connection, string question, IReadOnlyList<RoundRow> rows, Func<string>? note)
    {
        public AiConnection Connection { get; set; } = connection;
        public string Question => question;
        public IReadOnlyList<RoundRow> Rows => rows;
        public Func<string>? Note => note;
        public DateTime ReadAt { get; } = DateTime.Now;

        /// <summary>The overall answer on screen.</summary>
        public AnswerRow? Combined { get; set; }

        /// <summary>Columns the user has made ready.</summary>
        public Queue<RoundRow> Ready { get; } = [];

        /// <summary>Whatever is put into <see cref="Ready"/> now will be read without starting anything.</summary>
        public bool IsAtWork { get; set; }
        public SemaphoreSlim Free { get; } = new(AtTheSameTime);
    }

    private sealed record RoundRow(SourceRow Source, AnswerRow Answer)
    {
        /// <summary>What the summary was made from.</summary>
        public string Page { get; set; } = "";
    }

    /// <summary>
    /// Compares the platforms, again after each column the user has made ready meanwhile.
    /// </summary>
    /// <param name="begin">Done first. Says whether there is anything new to compare.</param>
    private async Task FinishAsync(Round round, Func<Task<bool>> begin, CancellationToken cancel)
    {
        round.IsAtWork = true;
        try
        {
            var isNew = await begin();
            while (true)
            {
                while (round.Ready.TryDequeue(out var row)) isNew |= await SummarizeOneAsync(round, row, cancel);
                ShowCount(round);
                if (isNew) await CompareAsync(round, cancel);
                isNew = false;
                if (round.Ready.Count == 0) break;
            }
        }
        catch (OperationCanceledException)
        {
            // Nothing may look as if it were still going on. What the user has to do stays on offer.
            round.Ready.Clear();
            foreach (var row in round.Rows.Where(r => r.Answer is { HasText: false, IsProblem: false }))
                if (_byHand.TryGetValue(row.Source.ColumnId, out var steps)) ShowWaiting(round, row, steps);
                else row.Answer.Say(() => Texts.Get("Assistant.Stopped"));
            if (round.Combined is { HasText: false, IsProblem: false } combined) combined.Say(() => Texts.Get("Assistant.Stopped"));
            throw;
        }
        finally
        {
            round.IsAtWork = false;
            if (_round == round) After.Visibility = _results.Any(r => r.HasText) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>An answer must not look as if it covered platforms that could not be read.</summary>
    private void ShowCount(Round round)
    {
        var missing = MissingIn(round);
        var waiting = round.Rows.Where(r => r.Answer.IsWaiting).Select(r => r.Answer).ToList();
        ShowStatus(WithNote(round.Note, () => (missing.Count == 0
                ? Texts.Format("Ask.Done", round.Rows.Count)
                : Texts.Format("Ask.DoneExcept", round.Rows.Count - missing.Count, missing.Count, Join(missing)))
            + (waiting.Count == 0 ? "" : Environment.NewLine + Texts.Format("Ask.Waiting", Join(waiting)))));

        static string Join(IEnumerable<AnswerRow> rows) => string.Join(Texts.Get("Ask.Separator"), rows.Select(r => r.Title));
    }

    private static List<AnswerRow> MissingIn(Round round) => [.. round.Rows.Where(r => !r.Answer.HasText).Select(r => r.Answer)];

    /// <summary>The overall answer, and then the diagrams. Both replace those that were made before the last platform was added.</summary>
    private async Task CompareAsync(Round round, CancellationToken cancel)
    {
        if (round.Combined is { } before) _results.Remove(before);
        round.Combined = null;
        var read = round.Rows.Where(r => r.Answer.HasText).ToList();
        if (read.Count >= 2) // the only summary is the answer already
        {
            var all = round.Combined = new AnswerRow("", () => Texts.Get("Ask.Combined"));
            _results.Insert(0, all);
            all.Say(() => Texts.Get("Ask.Combining"));
            try
            {
                var summaries = read.ConvertAll(r => new SourceSummary(r.Source.Title, r.Answer.Text));
                all.Answer(await new AssistantRequests(AiAccess.Of(_services).Client).CombineAsync(round.Connection, round.Question, summaries, Texts.Language, cancel));
            }
            catch (AiException problem)
            {
                all.Fail(problem, _services.Log);
            }
        }
        cancel.ThrowIfCancellationRequested();
        if (read.Count == 0) return;
        TrendsButton.Visibility = Visibility.Visible;
        Summarized?.Invoke(round.Connection.Provider, new Findings(round.Question, round.ReadAt,
            [.. read.Select(r => new Finding(r.Source.Site, r.Source.Title, r.Answer.Text, r.Page))], [.. MissingIn(round).Select(r => r.Title)]));
    }

    /// <returns>True when there is a summary now.</returns>
    private async Task<bool> SummarizeOneAsync(Round round, RoundRow row, CancellationToken cancel)
    {
        var (source, answer) = (row.Source, row.Answer);
        answer.Say(() => Texts.Get("Ask.Reading"));
        var (page, problem, byHand) = await ReadAsync(source, cancel);
        cancel.ThrowIfCancellationRequested();
        if (byHand is not null)
        {
            ShowWaiting(round, row, byHand);
            return false;
        }
        if (page is null)
        {
            answer.Say(() => Texts.Get(problem), isProblem: true);
            return false;
        }
        row.Page = page.Text;
        answer.Say(() => Texts.Format(page.IsWhole ? "Ask.Summarizing" : "Ask.SummarizingStart", page.Text.Length));
        await round.Free.WaitAsync(cancel);
        try
        {
            answer.Answer(await new AssistantRequests(AiAccess.Of(_services).Client).SummarizeAsync(round.Connection, round.Question, source.Title, page.Text, Texts.Language, cancel));
        }
        catch (AiException failure)
        {
            answer.Fail(failure, _services.Log);
        }
        finally
        {
            round.Free.Release();
        }
        return answer.HasText;
    }

    /// <summary>
    /// Summarises a text the user has copied and agreed to send. The diagrams are not made by themselves then, because that would send it again.
    /// </summary>
    internal Task SummarizeTextAsync(string text, string source, string site)
    {
        if (_connection() is not { } connection)
        {
            ShowStatus(() => Texts.Get("Assistant.NoService"), isProblem: true);
            _needsService = true;
            return Task.CompletedTask;
        }
        ShowStatus(null);
        return RunAsync(async cancel =>
        {
            _asked = Texts.Get("WeChat.SummaryOf");
            _round = null;
            ShowAllSteps();
            _results.Clear();
            After.Visibility = TrendsButton.Visibility = Visibility.Collapsed;
            var row = new AnswerRow(site, () => source);
            _results.Add(row);
            row.Say(() => Texts.Format("Ask.Summarizing", text.Length));
            ShowResults();
            try
            {
                row.Answer(await new AssistantRequests(AiAccess.Of(_services).Client).SummarizeTextAsync(connection, text, Texts.Language, cancel));
                After.Visibility = Visibility.Visible;
            }
            catch (AiException problem)
            {
                row.Fail(problem, _services.Log);
            }
            catch (OperationCanceledException)
            {
                row.Say(() => Texts.Get("Assistant.Stopped"));
                throw;
            }
        });
    }

    /// <summary>The words of a column. A closed page is opened first, and a paused one goes on.</summary>
    /// <returns>Either the text, or the key of the reason why there is none, or what the user has to do first.</returns>
    private async Task<(ReadText? Page, string Problem, ByHand? Steps)> ReadAsync(SourceRow source, CancellationToken cancel)
    {
        if (_visits.TryGetValue(source.ColumnId, out var visit) && !visit.IsCompleted)
        {
            await visit.WaitAsync(cancel);
            if (_byHand.TryGetValue(source.ColumnId, out var steps)) return (null, "", steps); // Sogou shows its start page now
        }
        if (_workspaces.FindColumn(source.ColumnId, _window) is not { } column) return Problem("Ask.NotOpen");
        using var use = column.Use();
        try
        {
            await column.ArriveAsync(cancel);
            if (column.HasFailed) return Problem("Ask.CannotOpen");
            if (column.Web?.CoreWebView2 is not { } core) return Problem("Ask.NotOpen");
            if (AssistantMenu.IsSignInPage(core.Source)) return Problem("Ask.SignInPage");
            if (source.FindsArticles && !ArticleSearch.IsArticle(core.Source)) return await ReadArticlesAsync(source, column, core);
            var page = await PageText.ReadPageAsync(core);
            // The words of such a page are about the check only. Where nothing is searched, a post may well contain them.
            if (ArticleSearch.IsCaptcha(core.Source, source.Site == Platform.WeChatArticles ? page?.Text ?? "" : "")) return Problem("Ask.Captcha");
            if (page is not { Text.Length: > 0 }) return Problem(page is null ? "Ask.NoReply" : "Ask.NoText");
            var asksForPassword = await PageText.AsksForPasswordAsync(core);
            var isPlatform = Platform.BySite(source.Site) is not null;
            // Many platforms ask visitors to sign in at the address of the search itself.
            if ((asksForPassword || isPlatform) && SignInPages.IsOnlyRequest(page.Text, asksForPassword)) return Problem("Ask.SignInPage");
            if (isPlatform && ErrorPages.IsOnlyError(page.Text)) return Problem("Ask.PlatformError");
            return (page, "", null);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            _services.Log.Write("assistant-read-failed", source.ColumnId, e); // the page was closed or has failed meanwhile
            return Problem("Ask.NotOpen");
        }

        static (ReadText?, string, ByHand?) Problem(string key) => (null, key, null);
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        _search++; // pages still on their way arrive, but nothing follows from them
        _work.Stop();
    }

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
