using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Columns;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.WeChat;
using OmniDeck.Core.Accounts;

namespace OmniDeck.App.Assistant;

/// <summary>
/// The articles of WeChat accounts. Their search address is opened once. When Sogou asks for a check or shows nothing, the user searches
/// by hand in the column: OmniDeck only opens the start page of Sogou, puts the keywords on the clipboard and says what to do. Nothing is
/// typed, clicked or tried again. All other platforms go on meanwhile, and this one is added when the user says so.
/// </summary>
public partial class AskPage
{
    /// <summary>What the user has to do in a column.</summary>
    /// <param name="Why">What the column has shown last.</param>
    /// <param name="IsCopied">The keywords were put on the clipboard.</param>
    /// <param name="IsAtStart">The start page of Sogou was opened.</param>
    private sealed record ByHand(ArticlePage Why, string Words, bool IsCopied, bool IsAtStart);

    private readonly Dictionary<long, ByHand> _byHand = []; // by column, until its articles were read
    private readonly Dictionary<long, Task> _visits = [];
    private Round? _round;
    private int _search; // counts the searches, so that a late page of an earlier one changes nothing
    private int _copiedFor;
    private bool _onlySearched; // nobody reads the pages, so the message is about the search

    /// <summary>Nothing that belongs to an earlier search may go on.</summary>
    private void BeginSearch()
    {
        _search++;
        _onlySearched = false;
        foreach (var row in _round?.Rows.Where(r => r.Answer.IsWaiting) ?? []) row.Answer.Say(() => Texts.Get("Ask.Replaced"), isProblem: true);
        _round = null;
        foreach (var column in _byHand.Keys.ToList()) Done(column);
    }

    /// <summary>The steps are not needed any more.</summary>
    private void Done(long columnId)
    {
        if (_byHand.Remove(columnId)) _workspaces.FindColumn(columnId, _window)?.ShowSteps(null);
    }

    private async Task FindArticlesAsync(SourceRow source, ColumnView column, string url, string words, int search)
    {
        using var use = column.Use();
        await VisitAsync(column, url);
        if (_search != search || column.HasFailed || column.Web?.CoreWebView2 is not { } core) return;
        try
        {
            if (await LookAsync(core) is not ({ } why and (ArticlePage.Captcha or ArticlePage.Blank or ArticlePage.Other)) || _search != search) return;
            _services.Log.Write($"articles-by-hand-{why}", column.Column.Id);
            _byHand[source.ColumnId] = new ByHand(why, words, CopyFor(search, words), IsAtStart: true);
            await column.VisitAsync(ArticleSearch.StartPage);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            _services.Log.Write("assistant-search-failed", column.Column.Id, e); // the page was closed or has failed; reading it says so
            return;
        }
        if (_search != search) return;
        ShowSteps(source.ColumnId);
        if (_onlySearched) ShowStatus(WithNote(_status, () => Texts.Format("Ask.WaitingSearch", source.Title)));
    }

    /// <returns>Null when the page does not answer.</returns>
    private static async Task<ArticlePage?> LookAsync(CoreWebView2 core) =>
        await PageText.ReadPageAsync(core) is { } page && await PageText.ReadArticlesAsync(core) is { } articles
            ? ArticleSearch.Judge(core.Source, page.Text, articles.Count)
            : null;

    /// <summary>Only a list of articles counts. What else stands there is looked at here and goes nowhere.</summary>
    private async Task<(ReadText? Page, string Problem, ByHand? Steps)> ReadArticlesAsync(SourceRow source, ColumnView column, CoreWebView2 core)
    {
        if (await PageText.ReadPageAsync(core) is not { } page || await PageText.ReadArticlesAsync(core) is not { } articles) return (null, "Ask.NoReply", null);
        switch (ArticleSearch.Judge(core.Source, page.Text, articles.Count))
        {
            case ArticlePage.Results:
                Done(source.ColumnId);
                return (PageText.Shorten(ArticleSearch.Write(articles), PageText.LongestPage), "", null);
            case ArticlePage.None:
                Done(source.ColumnId);
                return (null, "Ask.NoArticles", null);
            case var why:
                var words = SearchPages.Tidy((Typed?.Chinese ?? "") is { Length: > 0 } typed ? typed : Topic);
                var steps = _byHand.TryGetValue(source.ColumnId, out var before) ? before with { Why = why } : new ByHand(why, words, IsCopied: false, IsAtStart: false);
                _byHand[source.ColumnId] = steps;
                ShowSteps(source.ColumnId);
                return (null, "", steps);
        }
    }

    // ---- What the user has to do ----

    private Func<string> StepsOf(long columnId, string goOn) => () =>
    {
        if (!_byHand.TryGetValue(columnId, out var steps)) return "";
        var title = _services.Columns.Column(columnId) is { } column && _services.Accounts.Find(column.AccountId) is { } account ? ColumnNames.Of(account, column.HomeUrl) : "";
        return string.Join(Environment.NewLine, Texts.Get($"Ask.ByHand.{steps.Why}"), Texts.Format(steps.IsCopied ? "Ask.ByHand.Copied" : "Ask.ByHand.NotCopied", steps.Words),
            Texts.Format("Ask.ByHand.Steps", title, Texts.Get(goOn), ArticleSearch.TabName));
    };

    private void ShowWaiting(Round round, RoundRow row, ByHand steps)
    {
        var column = row.Source.ColumnId;
        row.Answer.Wait(StepsOf(column, "Ask.GoOn"), () => _ = GoOnAsync(round, row), () => _ = ShowColumnAsync(column), () =>
        {
            if (Copy(steps.Words)) ShowStatus(() => Texts.Get("Assistant.Copied"));
        });
        ShowSteps(column);
    }

    /// <summary>Above the page, where it is done.</summary>
    private void ShowSteps(long columnId)
    {
        if (!_byHand.ContainsKey(columnId) || _workspaces.FindColumn(columnId, _window) is not { } column) return;
        var (round, row) = (_round, _round?.Rows.FirstOrDefault(r => r.Source.ColumnId == columnId));
        if (row is null) column.ShowSteps(StepsOf(columnId, "Ask.Summarize"));
        else
            column.ShowSteps(StepsOf(columnId, "Ask.GoOn"), () =>
            {
                _window.Assistant.Show(); // the answer appears there
                _ = GoOnAsync(round!, row);
            });
    }

    private void ShowAllSteps()
    {
        foreach (var column in _byHand.Keys.ToList()) ShowSteps(column);
    }

    /// <summary>
    /// The user says that the list of articles is there. Only this column is read. Its summary is added to the others, and then the
    /// overall answer and the diagrams are made again.
    /// </summary>
    private async Task GoOnAsync(Round round, RoundRow row)
    {
        if (_round != round || row.Answer.HasText || round.Ready.Contains(row)) return;
        // The key may have been removed or changed since.
        if (AiAccess.Of(_services).Settings.Connect(round.Connection.Provider) is not { } connection)
        {
            ShowStatus(() => Texts.Get("Assistant.NoService"), isProblem: true);
            _needsService = true;
            return;
        }
        round.Connection = connection;
        round.Ready.Enqueue(row);
        row.Answer.Say(() => Texts.Get("Ask.Queued"));
        if (!round.IsAtWork) await RunAsync(cancel => FinishAsync(round, () => Task.FromResult(false), cancel));
    }

    private async Task ShowColumnAsync(long columnId)
    {
        if (_services.Columns.Column(columnId) is not { } saved || _workspaces.FindColumn(columnId, _window) is not { } column) return;
        await _workspaces.ShowAsync(saved.WorkspaceId, _window);
        column.ShowInDeck();
        if (_byHand.TryGetValue(columnId, out var steps) && steps is { Why: ArticlePage.Blank, IsAtStart: false })
        {
            // There is nothing on the page to search with.
            _byHand[columnId] = steps with { IsAtStart = true };
            await column.VisitAsync(ArticleSearch.StartPage);
        }
    }

    // ---- Clipboard ----

    /// <summary>Once for each search, however many places need the words.</summary>
    /// <returns>Whether the keywords of this search are on the clipboard.</returns>
    private bool CopyFor(int search, string words)
    {
        if (_copiedFor == search) return true;
        if (!Preferences.Of(_services).CopiesWords || !Copy(words)) return false;
        _copiedFor = search;
        return true;
    }

    private bool Copy(string words)
    {
        try
        {
            _services.System.CopyText(words);
            return true;
        }
        catch (ExternalException e)
        {
            _services.Log.Write("copy-words-failed", error: e); // another program holds the clipboard; the words are on screen too
            return false;
        }
    }

    /// <summary>The user can search in the docked WeChat with the same words. OmniDeck does nothing in it.</summary>
    private void OfferToWeChat(string words)
    {
        if (words.Length > 0 && WeChatDock.DockedNow(_services) is { } dock && CopyFor(_search, words)) dock.OfferSearch();
    }
}
