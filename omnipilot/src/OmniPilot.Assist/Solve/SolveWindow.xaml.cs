using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OmniPilot.Assist.Screen;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.UI;

namespace OmniPilot.Assist.Solve;

public sealed record ProblemView(Problem Problem, string Title, string State, string Color)
{
    public override string ToString() => Texts.Current.Join(Title, State);
}

/// <summary>解题和方案。关闭窗口不影响正在进行的解答。</summary>
public partial class SolveWindow : ThemedWindow
{
    private readonly AssistServices _assist;
    private readonly DispatcherTimer _timer;
    private Problem? _now;
    private byte[]? _png;
    private string _pngName = "";
    private bool _filling;
    private int _dirty;
    private static Texts T => Texts.Current;
    private Solver Solver => _assist.Solver;

    public SolveWindow(AssistServices assist)
    {
        _assist = assist;
        InitializeComponent();
        _timer = new(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => Flush(), Dispatcher);
        Solver.Changed += Mark;
        T.Changed += Retranslate;
        Closed += (_, _) => { Solver.Changed -= Mark; T.Changed -= Retranslate; _timer.Stop(); };
        New(this, new());
    }

    private void Retranslate() { EntryNote.Text = T.Again(EntryNote.Text); Redraw(); }

    private void Mark(Problem p) => Interlocked.Exchange(ref _dirty, 1);
    internal void Redraw() { _dirty = 1; Flush(); }

    /// <summary>正在显示的题目，窗口在前面时不用再弹出通知。</summary>
    internal bool IsShowing(Problem p) => IsActive && ReferenceEquals(_now, p);

    internal void Flush()
    {
        if (Interlocked.Exchange(ref _dirty, 0) == 0) return;
        _filling = true;
        List.ItemsSource = Solver.Recent.Select(p =>
        {
            var last = p.Turns.LastOrDefault();
            return last is { Ended: false } ? new ProblemView(p, p.Title, T["assist.solve.running"], ThemeKeys.Active)
                : last is { Ok: true } ? new(p, p.Title, T["assist.solve.done"], ThemeKeys.Success) : new(p, p.Title, T["assist.solve.unfinished"], ThemeKeys.Warning);
        }).ToList();
        List.SelectedItem = List.Items.OfType<ProblemView>().FirstOrDefault(v => ReferenceEquals(v.Problem, _now));
        _filling = false;
        Draw();
    }

    private void Draw()
    {
        (Entry.Visibility, Detail.Visibility) = (_now is null ? Visibility.Visible : Visibility.Collapsed, _now is null ? Visibility.Collapsed : Visibility.Visible);
        PictureBox.Visibility = _png is null ? Visibility.Collapsed : Visibility.Visible;
        Go.IsEnabled = _png is not null || Question.Text.Trim().Length > 0;
        if (_now is not { } p) return;
        var turns = p.Turns;
        var last = turns.LastOrDefault();
        bool busy = last is { Ended: false }, any = turns.Any(t => t.Ended && t.Answer.Length > 0);
        bool bottom = Scroll.VerticalOffset > 0 && Scroll.VerticalOffset >= Scroll.ScrollableHeight - 40;
        Answers.Children.Clear();
        foreach (var t in turns)
        {
            var title = new TextBlock { Text = T[t == turns[0] ? "assist.solve.question" : "assist.solve.follow"], FontSize = 13, Margin = new(0, t == turns[0] ? 0 : 20, 0, 6) };
            title.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextMuted);
            Answers.Children.Add(title);
            var q = new Border { CornerRadius = new(7), Padding = new(16, 12, 16, 12), Margin = new(0, 0, 0, 14), Child = new TextBox { Text = t.Shown, Style = (Style)FindResource("Omni.Reading") } };
            q.SetResourceReference(Border.BackgroundProperty, ThemeKeys.Panel);
            Answers.Children.Add(q);
            if (t.Answer.Length > 0) Answers.Children.Add(Reading.Create(t.Answer, _assist.OpenUrl));
            if (t.Ended && !t.Ok)
            {
                var bad = new TextBlock { Text = t.Note.Length > 0 ? T.Again(t.Note) : T["assist.failed"], TextWrapping = TextWrapping.Wrap };
                bad.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.Danger);
                Answers.Children.Add(bad);
            }
        }
        if (bottom) Scroll.ScrollToEnd();
        Status.Text = busy ? T["assist.solve.busy"] : last is { Ok: true } ? _assist.Meta(last, true) : "";
        StopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CopyButton.IsEnabled = MarkdownButton.IsEnabled = WordButton.IsEnabled = any;
        Send.IsEnabled = !busy;
    }

    // ---------- 新问题 ----------

    private void New(object s, RoutedEventArgs e)
    {
        (_now, _png, _pngName) = (null, null, "");
        (Question.Text, EntryNote.Text, Picture.Source) = ("", "", null);
        Redraw();
    }

    private void Edited(object s, TextChangedEventArgs e) => Go.IsEnabled = _png is not null || Question.Text.Trim().Length > 0;

    internal void Take(Got<Material> r)
    {
        EntryNote.Text = r.Error;
        if (r.Value is not { } m) return;
        if (m.Png is { } png)
        {
            (_png, _pngName) = (png, m.Name);
            var img = new BitmapImage();
            img.BeginInit();
            (img.CacheOption, img.StreamSource) = (BitmapCacheOption.OnLoad, new MemoryStream(png));
            img.EndInit();
            Picture.Source = img;
        }
        else Question.Text = Question.Text.Trim().Length > 0 ? $"{Question.Text.TrimEnd()}\n\n{m.Text}" : m.Text;
        Draw();
    }

    internal async Task SelectionAsync()
    {
        var r = await _assist.Screen.ReadSelectionAsync(CancellationToken.None);
        Take(r.Value is { } v ? new(new Material(v.Text)) : new(null, r.Error));
    }

    private void TakeSelection(object s, RoutedEventArgs e) => _ = SelectionAsync();
    private async void TakeRegion(object s, RoutedEventArgs e)
    {
        var r = await _assist.Screen.PickRegionAsync(CancellationToken.None);
        if (r.Value is not null || r.Error.Length > 0) Take(r.Value is { } png ? new(new Material("", png)) : new(null, r.Error));
    }

    private void TakeFile(object s, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = T["assist.from.file"], Filter = $"{T["assist.solve.files"]}|{Solver.FileTypes}" };
        if (d.ShowDialog(this) == true) Take(Solver.Read(d.FileName));
    }

    private void Submit(object s, RoutedEventArgs e) => Submit();
    internal Problem Submit()
    {
        var p = _now = Solver.Start(new("", _png, _pngName), Question.Text);
        (_png, _pngName) = (null, "");
        (Question.Text, Picture.Source) = ("", null);
        Redraw();
        return p;
    }

    // ---------- 答案 ----------

    public void Reveal(Problem p) { _now = p; Redraw(); }
    private void Select(object s, SelectionChangedEventArgs e) { if (!_filling && List.SelectedItem is ProblemView v) Reveal(v.Problem); }
    private void MoreKey(object s, KeyEventArgs e) { if (e.Key == Key.Enter) FollowUp(s, e); }
    private void FollowUp(object s, RoutedEventArgs e)
    {
        if (_now is not { Talk.Busy: false } p || More.Text.Trim() is not { Length: > 0 } q) return;
        More.Text = "";
        _ = Solver.FollowUpAsync(p, q);
        Redraw();
        Scroll.ScrollToEnd();
    }

    private void Stop(object s, RoutedEventArgs e) => _now?.Talk.Stop();
    private void Copy(object s, RoutedEventArgs e) { if (_now?.Turns.LastOrDefault(t => t.Answer.Length > 0) is { } t) Status.Text = T[ClipText.SetText(MarkdownText.Plain(t.Answer)) ? "assist.copied" : "assist.copy_failed"]; }
    private void SaveMarkdown(object s, RoutedEventArgs e) => Ask(".md", "Markdown|*.md");
    private void SaveWord(object s, RoutedEventArgs e) => Ask(".docx", "Word|*.docx");

    private void Ask(string ext, string filter)
    {
        if (_now is not { } p) return;
        var name = string.Concat(p.Title.TrimEnd('…').Split(Path.GetInvalidFileNameChars()));
        var d = new SaveFileDialog { FileName = (name.Length > 40 ? name[..40] : name).Trim(' ', '.'), DefaultExt = ext, Filter = filter, InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) };
        if (d.ShowDialog(this) == true) Save(d.FileName);
    }

    /// <summary>按扩展名保存。不能保存时说明原因，答案仍在窗口中。</summary>
    internal bool Save(string path)
    {
        if (_now is not { } p) return false;
        try
        {
            if (path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)) Export.SaveWord(path, p.Title, Solver.Document(p));
            else Export.SaveMarkdown(path, $"# {p.Title}\n\n{Solver.Document(p)}");
            Status.Text = T.Format("assist.solve.saved", Path.GetFileName(path));
            Status.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextMuted);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            CoreLog.Warn("保存失败：" + e.Message);
            Status.Text = T.Format(e is UnauthorizedAccessException ? "assist.solve.no_access" : e is IOException && File.Exists(path) ? "assist.solve.in_use" : "assist.solve.not_saved", Path.GetFileName(path));
            Status.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.Danger);
            return false;
        }
    }
}
