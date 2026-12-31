using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine;
using OmniPilot.Engine.Tasks;
using Path = System.Windows.Shapes.Path;

namespace OmniPilot.UI;

internal sealed record HistoryItem(TaskRecord Task, string Day, string Text, string Summary, string State, string Color)
{
    public override string ToString() => Texts.Current.Join(Text, State, Summary);
}

/// <summary>历史。</summary>
public partial class HistoryWindow : ThemedWindow
{
    private static readonly TaskState?[] States = [null, TaskState.Completed, TaskState.Unfinished, TaskState.Stopped, TaskState.Running];
    private static readonly (string Key, int Days)[] Ranges = [("ui.history.days30", 30), ("ui.history.days7", 7), ("ui.history.days1", 1), ("ui.history.any", 0)];

    private readonly EngineServices _engine;
    private readonly DispatcherTimer _later;
    private bool _filling;

    internal HistoryWindow(EngineServices engine)
    {
        _engine = engine;
        InitializeComponent();
        _later = new() { Interval = TimeSpan.FromMilliseconds(250) };
        _later.Tick += (_, _) => { _later.Stop(); if (IsVisible) Load(); };
        engine.Core.History.Changed += _ => Dispatcher.BeginInvoke(() => { if (!_later.IsEnabled) _later.Start(); });
        IsVisibleChanged += (_, _) => { if (IsVisible) Load(); };
        Texts.Current.Changed += Labels;
        Labels();
    }

    private void Labels()
    {
        _filling = true;
        var (s, d) = (Math.Max(0, State.SelectedIndex), Math.Max(0, Days.SelectedIndex));
        State.ItemsSource = States.Select(x => x is { } v ? Say.State(v) : Texts.Current["ui.history.all"]).ToList();
        Days.ItemsSource = Ranges.Select(r => Texts.Current[r.Key]).ToList();
        (State.SelectedIndex, Days.SelectedIndex) = (s, d);
        _filling = false;
        if (IsVisible) Load();
    }

    private void Search(object s, TextChangedEventArgs e) { _later.Stop(); _later.Start(); }
    private void Filter(object s, SelectionChangedEventArgs e) { if (!_filling && IsInitialized) Load(); }

    internal void Load()
    {
        var keep = (List.SelectedItem as HistoryItem)?.Task.Id;
        var state = States[Math.Max(0, State.SelectedIndex)];
        int days = Ranges[Math.Max(0, Days.SelectedIndex)].Days;
        var from = days == 0 ? DateTime.MinValue : DateTime.Today.AddDays(1 - days);
        var items = _engine.Core.History.Search(Query.Text, 500)
            .Where(t => (state is null || t.Status == state || state == TaskState.Running && t.Status is TaskState.WaitingConfirm or TaskState.Paused) && t.Started.LocalDateTime >= from)
            .Select(Item).ToList();
        var view = new ListCollectionView(items);
        view.GroupDescriptions!.Add(new PropertyGroupDescription(nameof(HistoryItem.Day)));
        _filling = true;
        List.ItemsSource = view;
        List.SelectedItem = items.FirstOrDefault(i => i.Task.Id == keep) ?? items.FirstOrDefault();
        _filling = false;
        Empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowDetail();
    }

    private HistoryItem Item(TaskRecord t)
    {
        var tt = Texts.Current;
        var local = t.Started.LocalDateTime;
        var day = local.Date == DateTime.Today ? tt["ui.history.days1"] : local.ToString(tt.English ? "d MMM yyyy" : "yyyy 年 M 月 d 日", tt.English ? System.Globalization.CultureInfo.GetCultureInfo("en-AU") : null);
        var steps = _engine.Core.History.Steps(t.Id);
        return new(t, day, t.Text.ReplaceLineEndings(" "), tt.Format("ui.history.summary", local.ToString("HH:mm"), steps.Count(s => s.Tool != TaskCenter.SourceStep), Say.Ms(steps.Sum(s => s.MsDecide + s.MsAct + s.MsVerify))), Say.State(t.Status), Say.StateColor(t.Status));
    }

    private void Select(object s, SelectionChangedEventArgs e) { if (!_filling) ShowDetail(); }

    private void ShowDetail()
    {
        var item = List.SelectedItem as HistoryItem;
        Detail.Visibility = item is null ? Visibility.Collapsed : Visibility.Visible;
        if (item is null) return;
        var (t, tt) = (item.Task, Texts.Current);
        Title1.Text = t.Text;
        Source.Text = tt.Format("ui.history.source", t.Source.Length == 0 ? tt["ui.history.no_model"] : string.Join(" → ", Sources(t)), Say.Cost(t.Usd));
        Reading.SetText(Result, t.ResultMd.Length == 0 ? item.State : t.Status == TaskState.Completed ? t.ResultMd : tt.Again(t.ResultMd));

        StepTable.Children.Clear();
        StepTable.RowDefinitions.Clear();
        Row("", null, true, tt["ui.history.step"], tt["ui.history.confirm"], tt["ui.history.decide"], tt["ui.history.act"], tt["ui.history.verify"]);
        foreach (var s in _engine.Core.History.Steps(t.Id))
            Row(s.State switch { StepState.Verified => Icons.Check, StepState.Failed => Icons.Cross, _ => Icons.Circle },
                s.State switch { StepState.Verified => ThemeKeys.Success, StepState.Failed => ThemeKeys.Danger, _ => ThemeKeys.Warning }, false,
                Say.Step(s), Say.Confirm(s.Confirm), Say.Ms(s.MsDecide), Say.Ms(s.MsAct), Say.Ms(s.MsVerify));
    }

    /// <summary>这个任务先后用过的来源。</summary>
    private IEnumerable<string> Sources(TaskRecord t)
    {
        var moves = _engine.Core.History.Steps(t.Id).Where(s => s.Tool == TaskCenter.SourceStep).ToList();
        return moves.Count == 0 ? [_engine.Router.Name(t.Source)] : moves.Select(s => s.Target).Prepend(moves[0].ArgsRedacted).Select(_engine.Router.Name);
    }

    private void Row(string icon, string? color, bool header, params string[] cells)
    {
        int row = StepTable.RowDefinitions.Count;
        StepTable.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var line = new Border { BorderThickness = new(0, 0, 0, 1) };
        line.SetResourceReference(Border.BorderBrushProperty, ThemeKeys.Border);
        Grid.SetColumnSpan(line, 6);
        Add(line, row, 0);
        if (color is not null)
        {
            var p = new Path { Data = Geometry.Parse(icon), HorizontalAlignment = HorizontalAlignment.Left };
            p.SetResourceReference(StyleProperty, "Omni.Icon");
            p.SetResourceReference(Shape.StrokeProperty, color);
            Add(p, row, 0);
        }
        for (int i = 0; i < cells.Length; i++)
        {
            var c = new TextBlock { Text = cells[i], FontSize = header ? 13 : 14, Margin = new(0, 12, 10, 12), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = i == 0 && !header ? cells[i] : null };
            if (header || i > 0) c.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextMuted);
            Add(c, row, i + 1);
        }
    }

    private void Add(UIElement e, int row, int column) { Grid.SetRow(e, row); Grid.SetColumn(e, column); StepTable.Children.Add(e); }

    private void AskDelete(object s, RoutedEventArgs e)
    {
        var t = Texts.Current;
        if (List.SelectedItem is HistoryItem i && AskWindow.Ask(this, t["ui.history.ask_one"], t["ui.history.ask_text"], t["ui.history.delete"])) { _engine.Core.History.Delete(i.Task.Id); Load(); }
    }

    private void AskDeleteAll(object s, RoutedEventArgs e)
    {
        var t = Texts.Current;
        if (AskWindow.Ask(this, t["ui.history.ask_all"], t["ui.history.ask_text"], t["ui.history.delete_all"])) { _engine.Core.History.DeleteBefore(DateTimeOffset.UtcNow.AddMinutes(1)); Load(); }
    }
}
