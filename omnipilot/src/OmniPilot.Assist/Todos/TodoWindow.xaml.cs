using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OmniPilot.Core.Contracts;
using OmniPilot.UI;

namespace OmniPilot.Assist.Todos;

/// <summary>整理结果中的一行，可以修改。Who：0 我，1 后台强模型。</summary>
public sealed class DraftItem
{
    public string Text { get; set; } = "";
    public string Due { get; set; } = "";
    public int Who { get; set; }
    /// <summary>日期按原话改正过，或者需要检查。</summary>
    public string Hint { get; set; } = "";
    public bool HasHint => Hint.Length > 0;
    public override string ToString() => Text;
}

public sealed record TodoRow(Todo Todo, string Text, string Due, string Who, string State, string Color, string Action)
{
    public bool HasAction => Action.Length > 0;
    public override string ToString() => Texts.Current.Join(Text, Due, Who, State);
}

/// <summary>任务清单。</summary>
public partial class TodoWindow : ThemedWindow
{
    private readonly AssistServices _assist;
    private readonly DispatcherTimer _timer;
    private string _source = "";
    private bool _busy;
    private static Texts T => Texts.Current;
    private TodoService Todos => _assist.Todos;
    internal ObservableCollection<DraftItem> Drafts { get; } = [];

    public TodoWindow(AssistServices assist)
    {
        _assist = assist;
        InitializeComponent();
        Items.ItemsSource = Drafts;
        Drafts.CollectionChanged += (_, _) => ShowDraft();
        Todos.Store.Changed += Later;
        T.Changed += Retranslate;
        // 后台任务的用时
        _timer = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => { if (IsVisible && Todos.Store.All.Any(t => t.State == TodoState.Running)) Redraw(); }, Dispatcher);
        Closed += (_, _) => { Todos.Store.Changed -= Later; T.Changed -= Retranslate; _timer.Stop(); };
        Redraw();
    }

    private void Retranslate() { Note.Text = T.Again(Note.Text); Redraw(); }

    private void Later() => Dispatcher.BeginInvoke(Redraw);

    private void ShowDraft()
    {
        Draft.Visibility = Drafts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DraftTitle.Text = T.Format("assist.todo.draft", Drafts.Count);
    }

    internal void Redraw()
    {
        ShowDraft();
        var rows = Todos.Store.All.Select(t =>
        {
            var (state, color, action) = t.State switch
            {
                TodoState.Done => ("assist.todo.done", ThemeKeys.Success, t.TaskId > 0 ? "assist.todo.view" : "assist.todo.reopen"),
                TodoState.Running => ("", ThemeKeys.Active, "assist.todo.view"),
                TodoState.Failed => ("assist.todo.failed", ThemeKeys.Danger, "assist.todo.again"),
                _ => ("assist.todo.open", ThemeKeys.TextMuted, "assist.todo.finish"),
            };
            var took = t.State == TodoState.Running && _assist.Engine.Core.History.Get(t.TaskId) is { } r ? AssistServices.Duration(DateTimeOffset.Now - r.Started) : "";
            return new TodoRow(t, t.Text, t.Due is { } d ? Todos.Say(d) : T["assist.todo.no_reminder"], T[t.By == TodoBy.Strong ? "assist.todo.strong" : "assist.todo.me"], state.Length > 0 ? T[state] : T.Format("assist.todo.running", took), color, T[action]);
        }).ToList();
        List.ItemsSource = rows;
        (Empty.Visibility, Header.Visibility) = (rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed, rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible);
        PlanButton.IsEnabled = !_busy;
    }

    private void InputKey(object s, KeyEventArgs e) { if (e.Key == Key.Enter) Plan(s, e); }
    private void Plan(object s, RoutedEventArgs e) => _ = PlanAsync(Input.Text);

    private void Say(string s, bool bad = false) { Note.Text = s; Note.SetResourceReference(TextBlock.ForegroundProperty, bad ? ThemeKeys.Danger : ThemeKeys.TextMuted); }

    internal async Task PlanAsync(string text)
    {
        if (_busy || text.Trim().Length == 0) return;
        _busy = true;
        PlanButton.IsEnabled = false;
        Say(T["assist.todo.planning"]);
        var p = await Todos.PlanAsync(text.Trim());
        _busy = false;
        PlanButton.IsEnabled = true;
        if (p.Items.Count == 0) { Say(p.Error, true); return; }
        _source = p.Source;
        Drafts.Clear();
        foreach (var t in p.Items) Drafts.Add(new() { Text = t.Text, Due = Todos.Show(t.Due), Who = t.By == TodoBy.Strong ? 1 : 0, Hint = t.Hint });
        Say("");
    }

    private void RemoveDraft(object s, RoutedEventArgs e) => Drafts.Remove((DraftItem)((FrameworkElement)s).DataContext);
    private void Discard(object s, RoutedEventArgs e) { Drafts.Clear(); Say(T["assist.todo.discarded"]); }
    private void Save(object s, RoutedEventArgs e) => SaveDrafts();

    internal bool SaveDrafts()
    {
        var list = new List<Todo>();
        foreach (var d in Drafts.Where(d => d.Text.Trim().Length > 0))
        {
            DateTimeOffset? due = null;
            if (d.Due.Trim().Length > 0 && (due = Todos.When(d.Due)) is null) { Say(T.Format("assist.todo.bad_time", d.Due), true); return false; }
            list.Add(new(d.Text, due, d.Who == 1 ? TodoBy.Strong : TodoBy.Me));
        }
        Todos.Save(new(_source, list));
        Drafts.Clear();
        Input.Text = "";
        Say(T.Format("assist.todo.saved", list.Count));
        return true;
    }

    private void Act(object s, RoutedEventArgs e)
    {
        var t = ((TodoRow)((FrameworkElement)s).DataContext).Todo;
        switch (t.State)
        {
            case TodoState.Done when t.TaskId == 0: Todos.Reopen(t.Id); break;
            case TodoState.Failed: _ = Todos.RunAsync(t); break;
            case TodoState.Open: Todos.Finish(t.Id); break;
            default: _assist.Ui?.ShowMain(t.TaskId); break;
        }
    }

    private void Delete(object s, RoutedEventArgs e)
    {
        var t = ((TodoRow)((FrameworkElement)s).DataContext).Todo;
        if (IsVisible && !AskWindow.Ask(this, T["assist.todo.delete"], T.Format("assist.todo.delete_ask", t.Text), T["assist.todo.delete"])) return;
        if (t.State == TodoState.Running) _assist.Engine.Tasks.Stop(t.TaskId);
        Todos.Store.Delete(t.Id);
    }
}
