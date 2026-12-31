using System.Windows;
using System.Windows.Controls;
using OmniPilot.Assist.Screen;
using OmniPilot.Core.Contracts;
using OmniPilot.UI;

namespace OmniPilot.Assist.Translate;

/// <summary>翻译。原文和译文都可以修改；写回只替换原来选中的部分。</summary>
public partial class TranslateWindow : ThemedWindow
{
    private readonly AssistServices _assist;
    private readonly Translator _translator;
    private SelectedText? _origin;
    private CancellationTokenSource _cts = new();
    private bool _english, _busy;
    /// <summary>用户点过“交换方向”时的原文语言。原文还是这种语言时保留用户选的方向。</summary>
    private bool? _swapped;
    private Turn? _turn;
    private int _run;
    private static Texts T => Texts.Current;

    public TranslateWindow(AssistServices assist)
    {
        (_assist, _translator) = (assist, new(assist.Engine));
        InitializeComponent();
        T.Changed += Retranslate;
        Closed += (_, _) => { T.Changed -= Retranslate; _cts.Cancel(); };
        Draw();
    }

    private void Retranslate() { From.Text = T.Again(From.Text); Draw(); }

    internal void Draw()
    {
        Original.Tag = _assist.TranslateKeys is { Length: > 0 } keys ? T.Format("assist.translate.hint", keys) : T["assist.translate.hint_type"];
        string zh = T["assist.translate.zh"], en = T["assist.translate.en"];
        Direction.Content = _english ? $"{zh} → {en}" : $"{en} → {zh}";
        string Side(string key, string language) => T.English ? $"{T[key]} ({language})" : $"{T[key]}（{language}）";
        LeftTitle.Text = Side("assist.translate.original", _english ? zh : en);
        RightTitle.Text = Side("assist.translate.result", _english ? en : zh);
        bool done = Result.Text.Trim().Length > 0 && !_busy;
        (CopyButton.IsEnabled, Again.IsEnabled, BackButton.IsEnabled) = (done, Original.Text.Trim().Length > 0 && !_busy, done && _origin is not null);
        FromSelection.IsEnabled = FromRegion.IsEnabled = FromSpeech.IsEnabled = Direction.IsEnabled = !_busy;
        BackNote.Text = _origin is { } o ? T.Format("assist.translate.back_note", o.Window.Title) : "";
        Took.Text = _busy ? T["assist.translate.busy"] : _turn is { Ok: true } t ? _assist.Meta(t, false) : "";
    }

    private void Edited(object s, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        // 手工输入时按写的内容决定方向，按钮和标题跟着变
        if (s == Original && !_busy)
        {
            if (Original.Text.Trim().Length == 0) _swapped = null;
            else if (Translator.ToEnglish(Original.Text) is var chinese && _swapped != chinese) (_swapped, _english) = (null, chinese);
        }
        Draw();
    }

    private void Say(string s, bool bad = false)
    {
        From.Text = s;
        From.SetResourceReference(TextBlock.ForegroundProperty, bad ? ThemeKeys.Warning : ThemeKeys.TextMuted);
    }

    // ---------- 来源 ----------

    /// <summary>快捷键和“选中的文字”。先读取再显示窗口，否则焦点已经离开原来的软件。</summary>
    internal async Task SelectionAsync()
    {
        var r = await _assist.Screen.ReadSelectionAsync(_cts.Token);
        if (!IsVisible) _assist.Show(this);
        if (r.Value is not { } s) { _origin = null; Say(r.Error, true); Draw(); return; }
        _origin = s;
        Say(T.Format("assist.translate.from", s.Window.Title));
        await RunAsync(s.Text);
    }

    internal async Task RegionAsync()
    {
        var r = await _assist.Screen.PickRegionAsync(_cts.Token);
        if (r.Value is { } png) await ImageAsync(png); else if (r.Error.Length > 0) Say(r.Error, true);
    }

    internal async Task ImageAsync(byte[] png)
    {
        (_origin, _swapped) = (null, null);
        Say(T["assist.from.region"]);
        int run = Begin();
        // 方向未知：先按界面语言译；读出原文后发现已经是这种语言，就换一个方向
        bool english = T.English;
        var x = await _translator.ImageAsync(png, english);
        if (run != _run) return;
        if (x.Turn.Ok && x.Original.Length > 0 && Translator.ToEnglish(x.Original) != english) { _english = !english; Original.Text = x.Original; End(x); await RunAsync(x.Original); return; }
        _english = english;
        Original.Text = x.Original;
        End(x);
        if (x.Turn.Ok && x.Text.Length == 0) Say(T["assist.translate.no_text"], true);
    }

    internal async Task SpeechAsync()
    {
        _origin = null;
        Say(T["assist.translate.speak"]);
        var s = await _assist.Voice.DictateAsync(_cts.Token);
        if (s is null) { Say(_assist.Voice.Problem?.Message ?? T["assist.translate.no_speech"], true); return; }
        _assist.Voice.EndConversation();
        Say(T["assist.from.speech"]);
        await RunAsync(s);
    }

    private void TakeSelection(object s, RoutedEventArgs e) => _ = SelectionAsync();
    private void TakeRegion(object s, RoutedEventArgs e) => _ = RegionAsync();
    private void TakeSpeech(object s, RoutedEventArgs e) => _ = SpeechAsync();

    // ---------- 翻译 ----------

    private int Begin() { (_busy, _turn) = (true, null); Result.Text = ""; Draw(); return ++_run; }

    private void End(Translator.Result x)
    {
        (_busy, _turn) = (false, x.Turn);
        Result.Text = x.Text;
        // 模型有时按内容译成了另一种语言，标题要写实际的方向
        if (x.Turn.Ok && Translator.IsChinese(x.Original) is { } from && Translator.IsChinese(x.Text) is { } to && from != to) _english = from;
        if (!x.Turn.Ok) Say(x.Turn.Note.Length > 0 ? x.Turn.Note : T["assist.failed"], true);
        Draw();
    }

    internal Task RunAsync(string text) { (_swapped, _english) = (null, Translator.ToEnglish(text)); Original.Text = text; return RunAsync(); }

    private async Task RunAsync()
    {
        if (_swapped is null) _english = Translator.ToEnglish(Original.Text); // 翻译过程中改过原文时，方向也要重新判断
        int run = Begin();
        var x = await _translator.TextAsync(Original.Text, _english, s => Dispatcher.BeginInvoke(() => { if (run == _run && _busy) Result.Text = s; }));
        if (run == _run) End(x);
    }

    private void Swap(object s, RoutedEventArgs e)
    {
        _english = !_english;
        _swapped = Original.Text.Trim().Length > 0 ? Translator.ToEnglish(Original.Text) : null;
        Draw();
        if (_swapped is not null) _ = RunAsync();
    }

    private void TranslateAgain(object s, RoutedEventArgs e) => _ = RunAsync();

    private void Copy(object s, RoutedEventArgs e) => Say(T[ClipText.SetText(Result.Text) ? "assist.copied" : "assist.copy_failed"]);
    private void WriteBack(object s, RoutedEventArgs e) => _ = WriteBackAsync();

    internal async Task<string> WriteBackAsync()
    {
        if (_origin is not { } o) return "";
        BackButton.IsEnabled = false;
        var error = await _assist.Screen.WriteBackAsync(o, Result.Text, _cts.Token);
        if (error.Length == 0) _origin = null; // 选中的文字已经换掉，不能再写第二次
        Draw();
        Say(error.Length == 0 ? T.Format("assist.translate.written", o.Window.Title) : error, error.Length > 0);
        return error;
    }
}
