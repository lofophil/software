using System.Diagnostics;
using System.Windows;
using OmniPilot.App.Games;
using OmniPilot.Assist;
using OmniPilot.Assist.Voice;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Store;
using OmniPilot.Engine;
using OmniPilot.Engine.Sources;
using OmniPilot.Plugins;
using OmniPilot.UI;

namespace OmniPilot.App;

/// <summary>启动程序自己的设置键。</summary>
public static class AppKeys
{
    public const string AutoStart = "app.autostart";
    /// <summary>关闭主界面后留在托盘，默认是。</summary>
    public const string StayInTray = "app.stay_in_tray";
    /// <summary>历史保留天数，0 表示一直保留（默认）。</summary>
    public const string HistoryDays = "app.history_days";
    /// <summary>用户允许按住按键的游戏，保存程序名。</summary>
    public const string Games = "app.games";
    internal const string Welcomed = "app.welcomed";
}

/// <summary>测试用的替身。正式使用时不填。</summary>
public sealed record AppOptions
{
    public CoreOptions? Core { get; init; }
    public EngineOptions? Engine { get; init; }
    public AssistOptions? Assist { get; init; }
    public PluginOptions? Plugins { get; init; }
    public IAutoStart? AutoStart { get; init; }
    internal IGameDevice? GameKeys { get; init; }
    public bool Tray { get; init; } = true;
    /// <summary>false 时启动后不自动监听，设置不变；仍然可以按住说话和手动开始对话。</summary>
    public bool Listen { get; init; } = true;
}

/// <summary>组装全部模块。在界面线程创建，要先有 Application。</summary>
public sealed class AppHost : IAsyncDisposable
{
    private readonly Application _app = Application.Current;
    private readonly AppOptions _options;
    private readonly Tray? _tray;
    private readonly Timer _daily;
    private readonly ResourceDictionary _controls;
    private readonly Queue<long> _crashes = new();
    private SettingsWindow? _settings;
    private int _exiting, _preparing;
    internal bool Exiting => Volatile.Read(ref _exiting) != 0;
    private bool _started;

    public CoreServices Core { get; }
    public EngineServices Engine { get; }
    public UiServices Ui { get; }
    public AssistServices Assist { get; }
    public PluginManager Plugins { get; }
    public GameTool Games { get; }
    public AutoStartSetting AutoStart { get; }
    private ITextCatalog T => Core.Text;

    public AppHost(AppOptions? options = null)
    {
        var o = _options = options ?? new();
        Core = new(o.Core);
        CrashGuard.Install(Core.StopControl);
        _app.DispatcherUnhandledException += OnCrash;
        Core.Text.AddDictionary("zh", AppText.Zh);
        Core.Text.AddDictionary("en", AppText.En);
        Engine = new(Core, o.Engine);
        Ui = new(Engine);
        _controls = new() { Source = new("pack://application:,,,/OmniPilot.Plugins;component/Controls.xaml") };
        _app.Resources.MergedDictionaries.Add(_controls);
        Assist = new(Engine, Ui, o.Assist);
        Plugins = new(Core, o.Plugins);
        Games = new(Core, o.GameKeys);
        Games.Register();
        var dir = AppContext.BaseDirectory;
        AutoStart = new(Core.Settings, o.AutoStart ?? new RegistryAutoStart(), Environment.ProcessPath ?? Path.Combine(dir, "OmniPilot.exe"), File.Exists(Path.Combine(dir, AutoStartSetting.InstalledFlag)));
        Core.Ui.Add(new("settings", "app.settings", "M10 7a3 3 0 1 0 0 6a3 3 0 1 0 0-6M10 2.500v2M10 15.500v2M2.500 10h2M15.500 10h2M4.700 4.700l1.400 1.400M13.900 13.900l1.400 1.400M4.700 15.300l1.400-1.400M13.900 6.100l1.400-1.400", UiServices.BottomOrder, () => ShowSettings()));
        if (o.Tray) _tray = new(this);
        _daily = new(_ => TrimHistory(), null, Timeout.Infinite, Timeout.Infinite);
        Ui.MainClosed += OnMainClosed;
        if (Core.Floater is { } floater) floater.Command += OnFloater;
    }

    private void OnFloater(FloaterCommand c, long task) { if (c == FloaterCommand.Menu) _app.Dispatcher.BeginInvoke(ShowMenu); }

    private TrayMenu? _menu;
    /// <summary>托盘图标和浮标的右键菜单。</summary>
    internal void ShowMenu()
    {
        if (_exiting != 0) return;
        _menu?.Close();
        _menu = new(this);
        _menu.Closed += (s, _) => { if (ReferenceEquals(_menu, s)) _menu = null; };
        _menu.ShowNearCursor();
    }

    /// <summary>
    /// 开始工作：登记开机启动、连接插件、准备模型会话、开始监听。不发送模型请求。
    /// 不打开主界面，桌面上只有浮标；再次启动、点托盘图标或浮标的菜单可以打开主界面。
    /// </summary>
    public void Start()
    {
        _started = true;
        AutoStart.Sync();
        _daily.Change(TimeSpan.FromSeconds(20), TimeSpan.FromHours(6));
        Plugins.ToolsChanged += Prepare;
        _ = Task.Run(async () =>
        {
            // 插件的功能要在准备会话之前注册；很慢的插件不等，连上后再准备一次
            try { await Task.WhenAny(Plugins.StartAsync(), Task.Delay(TimeSpan.FromSeconds(4))); }
            finally { Prepare(); }
        });
        Assist.Start(_options.Listen);
        if (Core.Settings.Get(AppKeys.Welcomed, false)) return;
        Core.Settings.Set(AppKeys.Welcomed, true);
        _ = WelcomeAsync();
    }

    private async Task WelcomeAsync()
    {
        // 麦克风打开需要一点时间；等到知道结果再说明，不能在没有麦克风时说“已打开”
        var voice = Assist.Voice;
        bool expected = _options.Listen && Core.Settings.Get(AssistKeys.Listen, true) && Core.Settings.Get(AssistKeys.VoiceSource, "codex") != "text";
        SourceHealth? Codex() => Engine.Router.Health(SourceIds.Codex);
        for (int i = 0; expected && i < 80 && voice.Problem is null && (voice.State == VoiceState.Off || VoiceUsesCodex && Codex() is null); i++) await Task.Delay(100);
        if (expected && VoiceUsesCodex) await Task.Delay(300); // 语音模块收到检查结果后，才决定要不要改由这台电脑识别
        if (_exiting != 0) return;
        // 没有 Codex，这台电脑也不能识别：麦克风虽然开着，说话没有用
        bool useless = VoiceUsesCodex && !voice.Basic && Codex() is { Ready: false, Problem: FailKind.NotFound or FailKind.LoginExpired or FailKind.Incompatible or FailKind.Crashed };
        var listening = voice.State is VoiceState.Standby or VoiceState.Connecting or VoiceState.Live ? voice.Basic ? "app.welcome.voice_local" : useless ? "app.welcome.voice_none" : "app.welcome.voice" : voice.Problem is { NoMicrophone: true } ? "app.welcome.no_mic" : "app.welcome.voice_off";
        // 快捷键被其他软件占用时，不能让用户去按它
        var actions = new List<NoticeAction> { new("ok", T["ui.ok"], () => { }, true), new("voice", T["app.welcome.settings"], () => ShowSettings("voice")) };
        if (!Ui.HotkeyReady) actions.Insert(1, new("hotkey", T["app.welcome.hotkey"], () => ShowSettings("general")));
        Core.Notifier.Show(new(NoticeKind.Info, T["app.welcome.title"], T.Format(Ui.HotkeyReady ? "app.welcome.text" : "app.welcome.text_taken", Core.Settings.Get(UiServices.HotkeySetting, UiServices.DefaultHotkey)),
            [T["app.welcome.floater"], T[listening]], actions));
    }

    /// <summary>重新准备会话。短时间内多次改变只做一次。</summary>
    private void Prepare()
    {
        if (Interlocked.Exchange(ref _preparing, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            Volatile.Write(ref _preparing, 0);
            if (_exiting == 0) await Engine.StartAsync(CancellationToken.None);
            if (_exiting == 0) await CheckVoiceSourceAsync();
        });
    }

    private bool VoiceUsesCodex => Core.Settings.Get(AssistKeys.VoiceSource, "codex") is not ("api" or "text");

    /// <summary>
    /// 模型选用 Claude Code 或 API 时，引擎不检查 Codex，但语音默认使用它。先检查一次，没有 Codex 时语音马上改由这台电脑识别，不会等到第一句话才发现。
    /// </summary>
    private async Task CheckVoiceSourceAsync()
    {
        if (!VoiceUsesCodex || Engine.Router.Health(SourceIds.Codex) is not null) return;
        try { await Engine.Router.CheckAsync(SourceIds.Codex, CancellationToken.None); }
        catch (Exception e) { CoreLog.Error("检查来源出错", e); }
    }

    // ---------- 检查来源 ----------

    private readonly HashSet<string> _checking = [];
    internal bool IsChecking(string id) => _checking.Contains(id);

    /// <summary>检查登录、模型和额度，不发送模型请求。id 为空时只检查还没有检查过的订阅。在界面线程调用。</summary>
    internal async Task CheckSourcesAsync(string? id = null, bool again = false)
    {
        var ids = SourceIds.Subscriptions.Where(s => (id is null || s == id) && (again || Engine.Router.Health(s) is null) && !_checking.Contains(s)).ToList();
        await Task.WhenAll(ids.Select(async s =>
        {
            _checking.Add(s);
            _settings?.Refresh();
            try { await Task.Run(() => Engine.Router.CheckAsync(s, CancellationToken.None, again)); }
            catch (Exception e) { CoreLog.Error("检查来源出错", e); }
            _checking.Remove(s);
            _settings?.Refresh();
        }));
    }

    internal void TrimHistory()
    {
        try { if (Core.Settings.Get(AppKeys.HistoryDays, 0) is > 0 and var days) Core.History.DeleteBefore(DateTimeOffset.Now.AddDays(-days)); }
        catch (Exception e) { CoreLog.Error("清理历史出错", e); }
    }

    // ---------- 窗口 ----------

    /// <summary>page 为 general、quota、model、voice、permission、game、privacy 或 about。</summary>
    public SettingsWindow ShowSettings(string? page = null)
    {
        if (_settings is null) { _settings = new(this); _settings.Closed += (_, _) => _settings = null; }
        if (page is not null) _settings.Go(page);
        _settings.Show();
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        _settings.Activate();
        return _settings;
    }

    private void OnMainClosed() { if (_started && _exiting == 0 && !Core.Settings.Get(AppKeys.StayInTray, true)) _ = ExitAsync(); }

    /// <summary>停止屏幕操作和全部任务，包括后台任务。</summary>
    public void StopAll()
    {
        Core.Stop.Stop(StopReason.StopButton);
        foreach (var t in Engine.Tasks.Active) Engine.Tasks.Stop(t.Id);
        Assist.Voice.EndConversation();
    }

    // ---------- 出错和退出 ----------

    /// <summary>CrashGuard 已经停止操作并写了日志。界面偶尔出错时继续运行；一分钟内出错 5 次就退出。</summary>
    private void OnCrash(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        long now = Environment.TickCount64;
        while (_crashes.TryPeek(out var t) && now - t > 60_000) _crashes.Dequeue();
        _crashes.Enqueue(now);
        if (_crashes.Count >= 5) return;
        e.Handled = true;
        if (_crashes.Count == 1) Core.Notifier.Show(new(NoticeKind.Warning, T["app.crash.title"], T["app.crash.text"], [], []));
    }

    /// <summary>从托盘退出：停止任务，结束自己启动的进程，然后关闭程序。</summary>
    public async Task ExitAsync()
    {
        if (Interlocked.Exchange(ref _exiting, 1) == 1) return;
        // 万一有部分不能正常结束，也要退出；子进程由系统随主程序一起结束
        using var limit = new Timer(_ => { CoreLog.Warn("没有在 10 秒内正常退出"); Process.GetCurrentProcess().Kill(); }, null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
        try { await DisposeAsync(); }
        catch (Exception e) { CoreLog.Error("退出时出错", e); }
        _app.Shutdown();
    }

    public async ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _exiting, 1);
        Ui.MainClosed -= OnMainClosed;
        if (Core.Floater is { } floater) floater.Command -= OnFloater;
        _menu?.Close();
        Plugins.ToolsChanged -= Prepare;
        await _daily.DisposeAsync();
        _tray?.Dispose();
        _settings?.Close();
        Core.Stop.Stop(StopReason.AppExit);
        Assist.Dispose();
        Games.Dispose();
        await Plugins.DisposeAsync();
        Ui.Dispose();
        await Engine.DisposeAsync();
        Core.Dispose();
        _app.DispatcherUnhandledException -= OnCrash;
        _app.Resources.MergedDictionaries.Remove(_controls);
    }
}
