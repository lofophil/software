using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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
/// A question for the platforms of all workspaces. The first button opens their own search pages in the columns. The second reads the
/// words of these pages, has each platform summarised, and then compares the summaries. Columns nobody sees are opened for it.
/// </summary>
public partial class AskPage : UserControl
{
    /// <summary>Some companies allow only a few requests at the same time.</summary>
    private const int AtTheSameTime = 3;

    private readonly MainWindow _window;
    private readonly AppServices _services;
    private readonly WorkspaceManager _workspaces;
    private readonly Func<AiConnection?> _connection;
    private readonly CancellationTokenSource _closed = new();
    private readonly AssistantWork _work = new();
    private readonly Dictionary<long, bool> _checked = [];
    private readonly ObservableCollection<AnswerRow> _results = [];
    private string _asked = "";
    private Func<string>? _status;
    private bool _isProblem;
    private bool _needsService;

    internal AskPage(MainWindow window, AppServices services, Func<AiConnection?> connection)
    {
        InitializeComponent();
        (_window, _services, _workspaces, _connection) = (window, services, WorkspaceManager.Of(services), connection);
        Results.ItemsSource = _results;
        _work.Changed += ShowButtons;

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

    // ---- Searching ----

    private void OnSearch(object sender, RoutedEventArgs e) => Search();

    internal void Search()
    {
        var words = string.IsNullOrWhiteSpace(WordsBox.Text) ? QuestionBox.Text : WordsBox.Text;
        if (string.IsNullOrWhiteSpace(words))
        {
            ShowStatus(() => Texts.Get("Ask.NeedsQuestion"), isProblem: true);
            return;
        }
        var opened = 0;
        foreach (var row in Rows.Where(r => r.IsChecked))
        {
            if (SearchPages.For(row.Site, words) is not { } url || _workspaces.FindColumn(row.ColumnId, _window) is not { } column) continue;
            _ = SearchAsync(column, url);
            opened++;
        }
        if (opened == 0) ShowStatus(() => Texts.Get("Ask.NothingToSearch"), isProblem: true);
        else ShowStatus(() => Texts.Format("Ask.Searching", opened));
    }

    /// <summary>A page nobody sees is kept running until its results have arrived.</summary>
    private async Task SearchAsync(ColumnView column, string url)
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

    // ---- Summarising ----

    private async void OnSummarize(object sender, RoutedEventArgs e) => await SummarizeAsync();

    internal Task SummarizeAsync()
    {
        var question = QuestionBox.Text.Trim();
        var chosen = Rows.Where(r => r.IsChecked).ToList();
        var problem = question.Length == 0 ? "Ask.NeedsQuestion" : chosen.Count == 0 ? "Ask.NeedsSource" : null;
        var connection = _connection();
        problem ??= connection is null ? "Assistant.NoService" : null;
        ShowStatus(problem is null ? null : () => Texts.Get(problem), isProblem: true);
        _needsService = problem == "Assistant.NoService";
        return problem is null ? _work.RunAsync(cancel => SummarizeAsync(connection!, question, chosen, cancel)) : Task.CompletedTask;
    }

    private async Task SummarizeAsync(AiConnection connection, string question, List<SourceRow> chosen, CancellationToken cancel)
    {
        _asked = question;
        _results.Clear();
        After.Visibility = Visibility.Collapsed;
        var requests = new AssistantRequests(AiAccess.Of(_services).Client);
        var language = Texts.Language;
        var isOneWorkspace = chosen.DistinctBy(s => s.Workspace).Count() == 1;
        var rows = chosen.ConvertAll(s => (Source: s, Row: new AnswerRow(s.Site, () => isOneWorkspace ? s.Title : s.FullTitle)));
        foreach (var (_, row) in rows) _results.Add(row);
        ShowResults();
        try
        {
            using (var free = new SemaphoreSlim(AtTheSameTime))
                await Task.WhenAll(rows.Select(r => SummarizeOneAsync(r.Source, r.Row, free)));

            // An answer must not look as if it covered platforms that could not be read.
            var missing = rows.Where(r => !r.Row.HasText).Select(r => r.Row).ToList();
            ShowStatus(() => missing.Count == 0
                ? Texts.Format("Ask.Done", rows.Count)
                : Texts.Format("Ask.DoneExcept", rows.Count - missing.Count, missing.Count, string.Join(Texts.Get("Ask.Separator"), missing.Select(r => r.Title))));

            var summaries = rows.Where(r => r.Row.HasText).Select(r => new SourceSummary(r.Source.Title, r.Row.Text)).ToList();
            if (summaries.Count < 2) return; // the only summary is the answer already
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
        finally
        {
            // After a stop, nothing may look as if it were still going on.
            foreach (var row in _results.Where(r => cancel.IsCancellationRequested && r is { HasText: false, IsProblem: false })) row.Say(() => Texts.Get("Assistant.Stopped"));
            After.Visibility = _results.Any(r => r.HasText) ? Visibility.Visible : Visibility.Collapsed;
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
            return page is { Text.Length: > 0 } ? (page, "") : (null, page is null ? "Ask.NoReply" : "Ask.NoText");
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            _services.Log.Write("assistant-read-failed", source.ColumnId, e); // the page was closed or has failed meanwhile
            return (null, "Ask.NotOpen");
        }
    }

    private void OnStop(object sender, RoutedEventArgs e) => _work.Stop();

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
        Scroll.ScrollToVerticalOffset(Scroll.VerticalOffset + SummarizeButton.TranslatePoint(new Point(), Scroll).Y - 8);
    }

    private void ShowButtons()
    {
        SummarizeButton.IsEnabled = !_work.IsRunning;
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
