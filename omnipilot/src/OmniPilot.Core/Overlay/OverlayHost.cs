using System.Windows.Threading;
using Microsoft.Win32;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;

namespace OmniPilot.Core.Overlay;

/// <summary>act 使用的浮标接口。</summary>
internal interface IOverlay
{
    void SetTarget(WindowRef? w);
    void SetStep(string text);
    /// <summary>浮标挡住这一点时先移开，返回后才点击。</summary>
    void KeepClear(PixelPoint p);
}

/// <summary>
/// 浮标、窗口边框、确认卡和标注。使用单独的界面线程，主界面繁忙时停止按钮仍然有效。
/// </summary>
public sealed class OverlayHost : IOverlay, IFloater, IConfirmView, IAnnotator, IDisposable
{
    private readonly ITextCatalog _text;
    private readonly ISettings _settings;
    private readonly ISensing _sensing;
    private readonly IStopSignal _stop;
    private readonly Observer _observer;
    private readonly Dispatcher _ui;
    private Floater? _floater;
    private WindowBorder? _border;
    private ConfirmStrip? _card;
    private readonly List<MarkWindow> _marks = [];
    private WindowRef? _target;
    private string _step = "";
    private string? _work;
    private bool _speaking, _noMicrophone;
    private LocalVoice _local;
    private enum Say { Result, Problem, Hint }
    private (string Title, string Text, long Task, Say Kind)? _result, _next;
    private DateTime _resultUntil, _openUntil, _hintAt;
    private readonly DispatcherTimer _collapse;
    private Func<ConfirmRequest, ConfirmStrip>? _makeCard;

    /// <summary>结果显示多久后收起。</summary>
    private static readonly TimeSpan KeepResult = TimeSpan.FromSeconds(8), KeepProblem = TimeSpan.FromSeconds(5), HintAtLeast = TimeSpan.FromSeconds(4);

    public event Action<FloaterCommand, long>? Command;
    public event Action? Moved;

    public IReadOnlyList<ScreenMark> Current { get; private set; } = [];

    public OverlayHost(ITextCatalog text, ISettings settings, ISensing sensing, IStopSignal stop, Observer observer)
    {
        (_text, _settings, _sensing, _stop, _observer) = (text, settings, sensing, stop, observer);
        var ready = new TaskCompletionSource<Dispatcher>();
        var t = new Thread(() =>
        {
            Dpi.EnsureThread();
            var d = Dispatcher.CurrentDispatcher;
            d.UnhandledException += (_, e) => { CoreLog.Error("浮标或确认卡出错", e.Exception); _stop.Stop(StopReason.AppError); e.Handled = true; };
            ready.SetResult(d);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "OmniPilot overlay" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        _ui = ready.Task.Result;
        _collapse = new(TimeSpan.FromMilliseconds(500), DispatcherPriority.Normal, (_, _) => Collapse(), _ui);
        _sensing.Changed += OnSensing;
        _text.Changed += Rebuild;
        _settings.Changed += OnSetting;
        OnSensing(_sensing.State);
    }

    private ThemeName Theme => ThemeSetting.Resolve(_settings);

    private void OnSetting(string key) { if (key == SettingKeys.Theme) Rebuild(); }

    /// <summary>语言或主题改变时重建窗口。</summary>
    private void Rebuild() => _ui.BeginInvoke(() =>
    {
        _floater?.Close();
        _floater = null;
        if (_border is not null) { foreach (var h in _border.Handles) _observer.HarmlessWindows.TryRemove(h, out _); _border.Close(); _border = null; }
        Apply(_sensing.State);
        if (_card is null || _makeCard is null) return;
        // 具体内容是要确认的对象，保持原样，只换固定的说明文字
        var r = _card.Request;
        string A(string s) => _text.Again(s);
        r = r with { Title = A(r.Title), Where = A(r.Where), Note = A(r.Note), ConfirmText = A(r.ConfirmText), CancelText = A(r.CancelText), Items = [.. r.Items.Select(i => i with { Label = A(i.Label) })],
            Brief = r.Brief is { } b ? b with { Action = A(b.Action), Tail = A(b.Tail), Detail = A(b.Detail) } : null };
        _card.Close();
        _card = _makeCard(r);
        PlaceCard();
    });

    /// <summary>紧贴浮标；用户拖过时用拖过的位置。挡住要操作的窗口时换到同一屏幕的其他角落。</summary>
    private void PlaceCard()
    {
        if (_card is null) return;
        var target = WindowService.Get(_card.Request.TargetWindow) is { Minimized: false } w ? w.Bounds : default;
        _card.Place(FloaterSpot.Parse(_settings.Get(ConfirmStrip.Setting, "")), _floater is { IsVisible: true } f ? f.PixelBounds : default, target);
    }

    private void OnSensing(SensingState s) => _ui.BeginInvoke(() => Apply(s));

    private void Apply(SensingState s)
    {
        _floater ??= new(_text, Theme, FloaterSpot.Parse(_settings.Get(FloaterSpot.Setting, "")), c => Command?.Invoke(c, c == FloaterCommand.OpenResult ? _result?.Task ?? 0 : 0),
            spot => _settings.Set(FloaterSpot.Setting, spot.ToString()), () => _stop.Stop(StopReason.StopButton));
        _floater.Placed -= OnPlaced;
        _floater.Placed += OnPlaced;
        _floater.Update(View(_text, s, _work, _speaking, _noMicrophone, _step, _result is { } r ? (r.Title, r.Text) : null, _local) with { Problem = _result is { Kind: Say.Problem }, Hint = _result is { Kind: Say.Hint } });
        if (s.Seeing && _target is { } now) _floater.Avoid(WindowService.Get(now.Hwnd) is { Minimized: false } w ? w.Bounds : default);

        if (s.Seeing && _target is not null)
        {
            if (_border is null)
            {
                _border = new WindowBorder(_text, Theme);
                _border.Attach(_target);
                foreach (var h in _border.Handles) _observer.HarmlessWindows[h] = 0;
            }
            else _border.Attach(_target);
        }
        else _border?.Attach(null);
    }

    private void OnPlaced() => Moved?.Invoke();

    internal static FloaterView View(ITextCatalog t, SensingState s, string? work, bool speaking, bool noMicrophone, string step, (string Title, string Text)? result, LocalVoice local = LocalVoice.None)
    {
        var mode = FloaterView.Choose(s, work is not null, speaking);
        // 声音正在上传或麦克风关闭时，显示真实情况，不显示“基本操作”
        if (mode != FloaterMode.Standby) local = LocalVoice.None;
        var title = mode switch
        {
            FloaterMode.Operating => t.Format("core.status.acting", s.Window), FloaterMode.Speaking => t["core.floater.speaking"], FloaterMode.Processing => t["core.floater.working"],
            FloaterMode.Uploading => t["core.status.mic_upload"], FloaterMode.Standby => t[local switch { LocalVoice.None => "core.status.mic_local", LocalVoice.Named => "core.floater.named", _ => "core.floater.local" }], _ => t[noMicrophone ? "core.floater.no_mic" : "core.status.mic_off"],
        };
        var label = mode switch
        {
            FloaterMode.Operating => t.Format("core.floater.short.acting", s.Window), FloaterMode.Speaking => t["core.floater.short.speaking"], FloaterMode.Processing => t["core.floater.short.working"],
            FloaterMode.Uploading => t["core.floater.short.upload"], FloaterMode.Standby => t[local switch { LocalVoice.Ready => "core.floater.short.local", LocalVoice.Hearing => "core.floater.short.local_hearing", LocalVoice.Named => "core.floater.short.named", _ => "core.floater.short.standby" }], _ => t[noMicrophone ? "core.floater.no_mic" : "core.floater.short.mic_off"],
        };
        bool busy = mode is FloaterMode.Operating or FloaterMode.Speaking or FloaterMode.Processing;
        var now = mode == FloaterMode.Operating && step.Length > 0 ? t.Again(step) : mode == FloaterMode.Speaking ? "" : work ?? "";
        // 处理时上传声音也要看得到
        var mic = s.Hearing ? t[s.Uploading ? "core.status.mic_upload" : "core.status.mic_local"] : "";
        return new(mode, label, title, now, mic, busy, result is { } r ? t.Again(r.Title) : "", result?.Text ?? "") { Waves = local == LocalVoice.Hearing };
    }

    /// <summary>朗读时、鼠标放在上面时和详情展开时，结果不收起。没有事情做以后，详情过一会儿自己收起。</summary>
    private void Collapse()
    {
        if (_floater is null) return;
        var now = DateTime.Now;
        if (_floater.Expanded)
        {
            if (_work is not null || _speaking || _sensing.State.Seeing || _floater.IsMouseOver || _openUntil == default) _openUntil = now + KeepResult;
            else if (now >= _openUntil) _floater.Expanded = false;
        }
        else _openUntil = default;
        if (_next is { } next && now >= _hintAt + HintAtLeast && !_floater.Expanded && !_floater.IsMouseOver) { _next = null; Tell(next, true); return; }
        if (_result is null) return;
        if (_speaking || _floater.IsMouseOver || _floater.Expanded) { _resultUntil = now + TimeSpan.FromSeconds(3); return; }
        if (now < _resultUntil) return;
        _result = null;
        Apply(_sensing.State);
    }

    // ---------- 浮标 ----------

    public void SetWork(string? text) => _ui.BeginInvoke(() =>
    {
        if (_work == text) return;
        // 开始做新的事：上一次的结果不用再看；刚改用 API 等提示要留够时间
        if (_work is null) { (_next, _step) = (null, ""); if (_result is not { Kind: Say.Hint }) { _result = null; if (_floater is not null) _floater.Expanded = false; } }
        _work = text;
        Apply(_sensing.State);
    });

    public void SetSpeaking(bool on) => _ui.BeginInvoke(() => { if (_speaking == on) return; _speaking = on; Apply(_sensing.State); });
    public void SetMicrophone(bool missing) => _ui.BeginInvoke(() => { if (_noMicrophone == missing) return; _noMicrophone = missing; Apply(_sensing.State); });
    public void SetLocalVoice(LocalVoice v) => _ui.BeginInvoke(() => { if (_local == v) return; _local = v; Apply(_sensing.State); });

    public void ShowResult(string title, string text, long taskId) => _ui.BeginInvoke(() => Tell((title, text, taskId, Say.Result)));
    public void ShowProblem(string title, string text, long taskId) => _ui.BeginInvoke(() => Tell((title, text, taskId, Say.Problem)));
    public void ShowHint(string title, string text) => _ui.BeginInvoke(() => Tell((title, text, 0, Say.Hint)));

    private void Tell((string Title, string Text, long Task, Say Kind) what, bool now = false)
    {
        // 提示刚出现时任务就做完了：先让提示显示够 4 秒，再显示结果
        if (!now && what.Kind != Say.Hint && _result is { Kind: Say.Hint } && DateTime.Now < _hintAt + HintAtLeast) { _next = what; return; }
        if (what.Kind == Say.Hint) _hintAt = DateTime.Now;
        (_result, _resultUntil) = (what, DateTime.Now + (what.Kind == Say.Problem ? KeepProblem : KeepResult));
        Apply(_sensing.State);
    }

    public PixelRect Bounds => _ui.Invoke(() => _floater is { IsVisible: true } f ? f.PixelBounds : default);

    /// <summary>测试用：小条的位置，不包括展开的详情。</summary>
    internal PixelRect PillForTest => _ui.Invoke(() => _floater?.PillBounds ?? default);

    void IOverlay.SetTarget(WindowRef? w) => _ui.BeginInvoke(() => { _target = w; Apply(_sensing.State); });
    void IOverlay.SetStep(string text) => _ui.BeginInvoke(() => { _step = text; Apply(_sensing.State); });
    void IOverlay.KeepClear(PixelPoint p) => _ui.Invoke(() => _floater?.KeepClear(p), DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromMilliseconds(500));

    void IConfirmView.Show(ConfirmRequest r, DateTimeOffset deadline, Action<ConfirmAnswer, ConfirmBy> answer) => _ui.Invoke(() =>
    {
        _card?.Close();
        _makeCard = x => new ConfirmStrip(_text, Theme, x, deadline, answer, spot => _settings.Set(ConfirmStrip.Setting, spot.ToString()));
        _card = _makeCard(r);
        PlaceCard();
    });

    void IConfirmView.Again(string id) => _ui.BeginInvoke(() => { if (_card?.Request.Id == id) _card.Again(); });

    /// <summary>等卡片真正消失再返回，避免挡住接下来要点的位置。</summary>
    void IConfirmView.Close(string id) => _ui.Invoke(() =>
    {
        if (_card?.Request.Id != id) return;
        _card.Close();
        (_card, _makeCard) = (null, null);
    });

    public void Show(IReadOnlyList<ScreenMark> marks) => _ui.Invoke(() =>
    {
        ClearMarks();
        Current = [.. marks];
        var d = VirtualDesktop.Current();
        foreach (var g in marks.GroupBy(m => d.MonitorOf(m.Rect.Center).Bounds))
        {
            var w = new MarkWindow(_text, Theme, g.Key, [.. g]);
            w.Place();
            _observer.HarmlessWindows[w.Hwnd] = 0;
            _marks.Add(w);
        }
    });

    public void Clear() => _ui.Invoke(ClearMarks);

    private void ClearMarks()
    {
        foreach (var w in _marks) { _observer.HarmlessWindows.TryRemove(w.Hwnd, out _); w.Close(); }
        _marks.Clear();
        Current = [];
    }

    public void Dispose()
    {
        _sensing.Changed -= OnSensing;
        _text.Changed -= Rebuild;
        _settings.Changed -= OnSetting;
        _ui.Invoke(() => { _collapse.Stop(); ClearMarks(); _card?.Close(); _border?.Close(); _floater?.Close(); });
        _ui.InvokeShutdown();
    }
}

/// <summary>主题设置：light、dark 或 system（默认，跟随 Windows）。</summary>
public static class ThemeSetting
{
    public static ThemeName Resolve(ISettings s) => s.Get(SettingKeys.Theme, "system") switch
    {
        "light" => ThemeName.Light,
        "dark" => ThemeName.Dark,
        _ => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0 ? ThemeName.Dark : ThemeName.Light,
    };
}
