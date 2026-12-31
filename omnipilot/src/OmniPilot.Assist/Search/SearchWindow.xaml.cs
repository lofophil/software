using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OmniPilot.Assist.Solve;
using OmniPilot.Core.Contracts;
using OmniPilot.UI;

namespace OmniPilot.Assist.Search;

/// <summary>检索：答案带编号，来源在右侧。</summary>
public partial class SearchWindow : ThemedWindow
{
    private readonly AssistServices _assist;
    private Talk? _talk;
    private SourcedAnswer? _shown;
    private bool _queued;
    private static Texts T => Texts.Current;

    public SearchWindow(AssistServices assist)
    {
        _assist = assist;
        InitializeComponent();
        T.Changed += Draw;
        Closed += (_, _) => { T.Changed -= Draw; _talk?.Dispose(); };
        Draw();
    }

    public void FocusInput() => Query.Focus();

    private void QueryKey(object s, KeyEventArgs e) { if (e.Key == Key.Enter) Search(s, e); }
    private void MoreKey(object s, KeyEventArgs e) { if (e.Key == Key.Enter) FollowUp(s, e); }

    private void Search(object s, RoutedEventArgs e) { if (Query.Text.Trim() is { Length: > 0 } q) _ = AskAsync(q, true); }
    private void FollowUp(object s, RoutedEventArgs e)
    {
        if (_talk is not { Busy: false } || More.Text.Trim() is not { Length: > 0 } q) return;
        More.Text = "";
        _ = AskAsync(q, false);
    }

    /// <summary>fresh：新的问题，不接着前面的对话。</summary>
    internal async Task AskAsync(string question, bool fresh)
    {
        if (fresh || _talk is null)
        {
            _talk?.Dispose();
            var t = _talk = new(_assist.Engine, SourcedAnswer.Rules + (T.English ? "\n用英文回答，除非问题使用其他语言。" : "\n用中文回答，除非问题使用其他语言。")) { WebSearch = true };
            t.Changed += Later;
        }
        await _talk.AskAsync(question);
        Draw();
    }

    private void Later() => Dispatcher.BeginInvoke(() =>
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(() => { _queued = false; Draw(); }, DispatcherPriority.Background);
    });

    private void Draw()
    {
        var turns = _talk?.Turns ?? [];
        var last = turns.LastOrDefault();
        bool busy = last is { Ended: false };
        Answers.Children.Clear();
        _shown = null;
        SourcedAnswer? listed = null; // 追问没有来源时，右侧保留最近一次有来源的列表
        var asked = "";
        foreach (var t in turns)
        {
            var q = new TextBlock { Text = t.Shown, FontWeight = FontWeights.Bold, FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new(0, t == turns[0] ? 0 : 18, 0, 8) };
            Answers.Children.Add(q);
            var a = SourcedAnswer.From(t.Answer, t.Citations);
            if (t == last) _shown = a;
            if (a.Sources.Count > 0) (listed, asked) = (a, t.Shown);
            if (a.Text.Length > 0) Answers.Children.Add(Reading.Create(a.Text, _assist.OpenUrl));
            if (t.Ended && t.Ok && a.Sources.Count == 0) Answers.Children.Add(Muted(T["assist.search.none"], ThemeKeys.Warning));
            if (t.Ended && !t.Ok) Answers.Children.Add(Muted(t.Note.Length > 0 ? T.Again(t.Note) : T["assist.failed"], ThemeKeys.Danger));
        }
        Sources.ItemsSource = listed?.Sources;
        SourceNote.Text = listed is null ? "" : (listed == _shown ? "" : T.Format("assist.search.earlier", asked.Length > 40 ? asked[..40] + "…" : asked) + "\n")
            + T["assist.search.open"] + (listed.Reported ? "" : "\n" + T["assist.search.unreported"]);
        Status.Text = last is null ? "" : busy ? T["assist.search.busy"] : _assist.Meta(last, false);
        (CopyButton.Visibility, StopButton.Visibility) = (last is { Ok: true } ? Visibility.Visible : Visibility.Collapsed, busy ? Visibility.Visible : Visibility.Collapsed);
        Send.IsEnabled = last is { Ended: true };
        Browser.IsEnabled = true;
    }

    private static TextBlock Muted(string s, string color)
    {
        var t = new TextBlock { Text = s, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, color);
        return t;
    }

    private void OpenSource(object s, RoutedEventArgs e) { if (((FrameworkElement)s).DataContext is SourceItem i) _assist.OpenUrl(i.Url); }
    private void OpenBrowser(object s, RoutedEventArgs e) => _assist.SearchInBrowser(Query.Text.Trim().Length > 0 ? Query.Text.Trim() : _talk?.Turns.FirstOrDefault()?.Shown ?? "");
    private void Copy(object s, RoutedEventArgs e) { if (_shown is { } a) Screen.ClipText.SetText(a.ForCopy(T["assist.search.sources"])); }
    private void Stop(object s, RoutedEventArgs e) => _talk?.Stop();
}
