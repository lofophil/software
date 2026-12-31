using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OmniPilot.Core.Contracts;
using OmniPilot.UI;

namespace OmniPilot.Assist.Voice;

public sealed record LineView(string Who, string Text, string Note, string Color)
{
    public override string ToString() => $"{Who}{(Texts.Current.English ? ": " : "：")}{Texts.Current.Join(Text, Note)}";
}

/// <summary>连续对话和不能使用语音时的选择。</summary>
public partial class VoiceWindow : ThemedWindow
{
    private readonly AssistServices _assist;
    private readonly VoiceController _voice;
    private readonly DispatcherTimer _timer;
    private int _dirty = 1;
    private bool _drawing, _choosing;
    private static Texts T => Texts.Current;

    public VoiceWindow(AssistServices assist)
    {
        (_assist, _voice) = (assist, assist.Voice);
        InitializeComponent();
        // 音量每秒变化约 10 次，合并后再更新
        _timer = new(TimeSpan.FromMilliseconds(80), DispatcherPriority.Background, (_, _) => Flush(), Dispatcher);
        _voice.Changed += Mark;
        T.Changed += Mark;
        Closed += (_, _) => { _voice.Changed -= Mark; T.Changed -= Mark; _timer.Stop(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) _timer.Start(); else _timer.Stop(); };
        Closing += (_, _) => _voice.EndConversation();
        Flush();
    }

    /// <summary>只能由这台电脑识别时，直接显示其他方式。</summary>
    internal void Choose() { _choosing = true; Mark(); }

    private void Mark() => Interlocked.Exchange(ref _dirty, 1);

    internal void Flush()
    {
        if (Interlocked.Exchange(ref _dirty, 0) == 0) return;
        var s = _voice.State;
        bool live = s is VoiceState.Connecting or VoiceState.Live, basic = _voice.Limited is not null;
        if (!basic) _choosing = false;
        var problem = _voice.Problem ?? (_choosing ? _voice.Limited : null);
        bool blocked = problem is not null;
        (Conversation.Visibility, Trouble.Visibility) = (blocked ? Visibility.Collapsed : Visibility.Visible, blocked ? Visibility.Visible : Visibility.Collapsed);

        Status.Text = T[s switch
        {
            VoiceState.Connecting => "assist.voice.connecting", VoiceState.Live => _voice.Basic ? _voice.Muted ? "assist.voice.muted" : "assist.voice.local.live" : _voice.Muted ? "assist.voice.muted" : _voice.Uploading ? "assist.voice.uploading" : "assist.voice.not_uploading",
            VoiceState.Standby => _voice.Waiting ? "assist.voice.waiting" : "assist.voice.standby", _ => "assist.voice.off",
        }];
        bool strong = live && _voice.Uploading;
        StatusBar.SetResourceReference(Border.BackgroundProperty, strong ? ThemeKeys.ActiveSoft : ThemeKeys.Panel);
        StatusBar.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, strong ? ThemeKeys.Active : ThemeKeys.Text);
        From.Text = live && _voice.Source.Length > 0 ? T[_voice.Source switch { "codex" => "assist.voice.from_codex", VoiceController.LocalSource => "assist.voice.from_local", _ => "assist.voice.from_api" }] : "";
        Level.Visibility = live || s == VoiceState.Standby ? Visibility.Visible : Visibility.Collapsed;
        Level.Value = _voice.Level * 100;

        (Start.Visibility, End.Visibility, MuteButton.Visibility) = (live || _voice.HoldMode ? Visibility.Collapsed : Visibility.Visible, live ? Visibility.Visible : Visibility.Collapsed, live && !_voice.HoldMode ? Visibility.Visible : Visibility.Collapsed);
        MuteButton.Content = T[_voice.Muted ? "assist.voice.unmute" : "assist.voice.mute"];
        bool hold = _voice.HoldMode;
        _drawing = true;
        (hold ? HoldMode : TalkMode).IsChecked = true;
        _drawing = false;
        HoldButton.Visibility = _voice.HoldMode ? Visibility.Visible : Visibility.Collapsed;
        HoldButton.Content = T[_voice.Holding ? "assist.voice.holding" : "assist.voice.hold_button"];

        BasicNote.Visibility = basic ? Visibility.Visible : Visibility.Collapsed;
        bool model = _assist.Engine.Router.Usable;
        Idle.Text = T[basic ? "assist.voice.local.idle" : "assist.voice.idle"];
        TextWorks.Text = T[model ? "assist.voice.text_works" : "assist.voice.local.text_basic"];
        TextNote.Text = T[model ? "assist.voice.choose_text_note" : "assist.voice.local.text_note"];
        BasicText.Text = T[model ?"assist.voice.local.with_model" : "assist.voice.local.basic"];
        BasicReason.Text = _voice.Limited is { } why ? T.Format("assist.voice.local.why", T.Again(why.Message)) : "";

        var lines = _voice.Lines.Select(l => new LineView(T["assist.voice.who." + l.Who], l.Who switch { "note" => T.Again(l.Text), "me" or "cut" => MarkdownText.ToPlain(l.Text), _ => l.Text }, T.Again(l.Note), l.Who switch { "you" => ThemeKeys.Accent, "talking" => ThemeKeys.Active, "cut" => ThemeKeys.Warning, _ => ThemeKeys.TextMuted })).ToList();
        if (List.ItemsSource is not List<LineView> old || !old.SequenceEqual(lines))
        {
            bool bottom = Scroll.VerticalOffset >= Scroll.ScrollableHeight - 40;
            List.ItemsSource = lines;
            if (bottom) Dispatcher.BeginInvoke(Scroll.ScrollToEnd, DispatcherPriority.Loaded);
        }
        Empty.Visibility = lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (problem is not { } p) return;
        Back.Visibility = p.Basic ? Visibility.Visible : Visibility.Collapsed;
        TroubleTitle.Text = T[p.Basic ? "assist.voice.local.choose" : p.CanChoose ? "assist.voice.blocked" : "assist.voice.blocked_mic"];
        Reason.Text = T.Again(p.Message);
        Choices.Visibility = p.CanChoose ? Visibility.Visible : Visibility.Collapsed;
        Download.Visibility = p.Link.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadLink.Tag = p.Link;
        var b = _assist.Engine.Budget.Read(0);
        string Money(double v) => v > 0 ? "$" + v.ToString("0.00", CultureInfo.InvariantCulture) : T["assist.voice.no_limit"];
        ApiNote.Text = T.Format(_assist.Engine.Vault.Has("openai") ? "assist.voice.choose_api_note" : "assist.voice.choose_api_key", Money(b.TaskLimit), Money(b.DayLimit));
        ApiButton.IsEnabled = _assist.Engine.Vault.Has("openai");
    }

    private void StartTalk(object s, RoutedEventArgs e) => _voice.StartConversation();
    private void EndTalk(object s, RoutedEventArgs e) => _voice.EndConversation();
    private void ToggleMute(object s, RoutedEventArgs e) => _voice.Mute(!_voice.Muted);
    /// <summary>鼠标、键盘和辅助功能都会走到这里。</summary>
    private void ChooseMode(object s, RoutedEventArgs e) { if (!_drawing) _voice.SetHoldMode(s == HoldMode); }
    private void ChooseText(object s, RoutedEventArgs e) { _choosing = false; _voice.UseTextOnly(); }
    private void ChooseApi(object s, RoutedEventArgs e) { _choosing = false; _voice.UseApi(); }
    private void Retry(object s, RoutedEventArgs e) { _choosing = false; _voice.Retry(); }
    private void ShowChoices(object s, RoutedEventArgs e) => Choose();
    private void KeepBasic(object s, RoutedEventArgs e) { _choosing = false; Mark(); }
    private void OpenDownload(object s, RoutedEventArgs e) { if (DownloadLink.Tag is string { Length: > 0 } url) _assist.OpenUrl(url); }

    private void HoldDown(object s, MouseButtonEventArgs e) => _voice.Press();
    private void HoldUp(object s, MouseButtonEventArgs e) => _voice.Release();
    private void HoldLost(object s, MouseEventArgs e) => _voice.Release();
    private void HoldKeyDown(object s, KeyEventArgs e) { if (e.Key is Key.Space or Key.Enter && !e.IsRepeat) { _voice.Press(); e.Handled = true; } }
    private void HoldKeyUp(object s, KeyEventArgs e) { if (e.Key is Key.Space or Key.Enter) { _voice.Release(); e.Handled = true; } }
}
