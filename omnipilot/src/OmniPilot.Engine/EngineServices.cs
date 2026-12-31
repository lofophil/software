using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Api;
using OmniPilot.Engine.Claude;
using OmniPilot.Engine.Codex;
using OmniPilot.Engine.Direct;
using OmniPilot.Engine.Quota;
using OmniPilot.Engine.Secrets;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;

namespace OmniPilot.Engine;

/// <summary>测试用的替身。正式使用时全部不填。</summary>
public sealed record EngineOptions
{
    public TimeProvider Time { get; init; } = TimeProvider.System;
    /// <summary>模拟程序的路径，优先于设置。</summary>
    public string? CodexPath { get; init; }
    public string? ClaudePath { get; init; }
    /// <summary>自动查找程序时用的文件夹。</summary>
    public ProgramPlaces? Places { get; init; }
    public IReadOnlyDictionary<string, string?>? CodexEnv { get; init; }
    public IReadOnlyDictionary<string, string?>? ClaudeEnv { get; init; }
    /// <summary>模拟 API 的地址，参数为 openai、claude、qwen 或 deepseek。不做成设置，避免密钥发到别处。</summary>
    public Func<string, Uri>? ApiBase { get; init; }
    public IKeyVault? Vault { get; init; }
    public IAppIndex? Apps { get; init; }
    public IFileIndex? Files { get; init; }
    public ILauncher? Launcher { get; init; }
    /// <summary>打开以后怎样找到窗口并切换过去；测试用替身时不碰真实的窗口。</summary>
    public IWindowDesk? Desk { get; init; }
    public IVolume? Volume { get; init; }
    public IPowerControl? Power { get; init; }
    public IReadOnlyList<TimeSpan>? RetryDelays { get; init; }
}

/// <summary>语音模块提供给输入条的“按住说话”。</summary>
public interface IVoiceEntry
{
    bool Available { get; }
    void Press();
    void Release();
    event Action? Changed;
}

/// <summary>组装引擎。在 CoreServices 之后创建，在它之前释放。</summary>
public sealed class EngineServices : IAsyncDisposable
{
    internal static string Version { get; } = typeof(EngineServices).Assembly.GetName().Version!.ToString(3);
    private readonly HttpClient _http;
    private IVoiceEntry? _voice;
    /// <summary>打开软件、文件和网页；界面中的链接也从这里打开。</summary>
    public ILauncher Launcher { get; }

    public CoreServices Core { get; }
    public IKeyVault Vault { get; }
    public Budget Budget { get; }
    public SourceRouter Router { get; }
    public TaskCenter Tasks { get; }
    public DirectRules Direct { get; }
    /// <summary>语音模块用它的 RequestAsync、OpenThreadAsync 和 Notified。</summary>
    public CodexSource Codex { get; }
    /// <summary>自动查找程序的位置；正式使用时为 null，用这台电脑真实的位置。</summary>
    public ProgramPlaces? Places { get; }
    public IVoiceEntry? Voice { get => _voice; set { _voice = value; VoiceChanged?.Invoke(); } }
    public event Action? VoiceChanged;

    public EngineServices(CoreServices core, EngineOptions? options = null)
    {
        var o = options ?? new();
        Core = core;
        core.Text.AddDictionary("zh", EngineText.Zh);
        core.Text.AddDictionary("en", EngineText.En);
        Vault = o.Vault ?? new KeyVault();
        Budget = new(core.History, core.Settings, o.Time);

        string Work(string name) => Path.Combine(core.Db.DataDir, "work", name);
        string? Setting(string key) => core.Settings.Get(key, "") is { Length: > 0 } s ? s : null;
        Places = o.Places;
        Codex = new(core.Settings, core.Text, Work("codex"), () => o.CodexPath is { } c ? [c] : ProgramLocator.Codex(Setting(EngineKeys.CodexPath), o.Places), o.Time, o.CodexEnv,
            () => ProgramLocator.WhyNoCodex(Setting(EngineKeys.CodexPath), o.Places), new(Path.Combine(core.Db.DataDir, "programs", "codex-store"), o.Places?.Publisher), () => ProgramLocator.StoreCodex(o.Places));
        var claude = new ClaudeCodeSource(core.Settings, core.Text, Work("claude"), () => o.ClaudePath is { } c ? [c] : ProgramLocator.Claude(Setting(EngineKeys.ClaudePath), o.Places), o.Time, o.ClaudeEnv);
        // 密钥只发给官方地址，不跟随跳转
        _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = Timeout.InfiniteTimeSpan };
        var apis = SourceIds.Apis.Select(id => id[4..]).Select(p =>
            (IModelSource)new ApiSource(p, () => o.ApiBase?.Invoke(p) ?? ApiSource.Official(p, core.Settings), _http, Vault, core.Settings, Budget, core.Text));
        Router = new([Codex, claude, .. apis], core.Settings, Vault, core.Notifier, core.Text, o.Time);

        var index = o.Apps ?? new AppIndex();
        var files = o.Files ?? new FileIndex();
        var desk = o.Desk ?? new WindowDesk(core);
        Direct = new(index, files, core.Settings, core.Text, n => WindowService.Find(n, core.CurrentWindow()), desk);
        Launcher = o.Launcher ?? new ShellLauncher();
        new DirectTools(core, index, files, Launcher, desk, o.Volume ?? new SystemVolume(), o.Power ?? new PowerControl()).Register();
        Tasks = new(core, Router, Direct, o.Time, o.RetryDelays) { Budget = Budget };
        core.Settings.Changed += k =>
        {
            if (k == EngineKeys.Source) _ = StartAsync(CancellationToken.None);
            if (k == EngineKeys.CodexPath) { Codex.Moved(); Recheck(SourceIds.Codex); }
            if (k == EngineKeys.ClaudePath) { claude.Moved(); Recheck(SourceIds.ClaudeCode); }
        };
    }

    /// <summary>选好位置后立即检查，不用再点“重新检查”，主界面也马上更新。</summary>
    private void Recheck(string id) => _ = Task.Run(async () =>
    {
        try { await Router.CheckAsync(id, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception e) { CoreLog.Error("检查来源出错", e); }
    });

    /// <summary>
    /// 用户没有选过来源，电脑上又没有 Codex：装了 Claude Code 并且已经登录时就用它。只在没有选过时这样做，也不改用会收费的 API。
    /// </summary>
    private async Task<bool> UseWhatIsInstalledAsync(CancellationToken ct)
    {
        if (Core.Settings.Get(EngineKeys.Source, "").Length > 0) return false;
        if (!(await Router.CheckAsync(SourceIds.ClaudeCode, ct).ConfigureAwait(false)).Ready || Core.Settings.Get(EngineKeys.Source, "").Length > 0) return false;
        CoreLog.Info("没有 Codex，改用已经登录的 Claude Code");
        Core.Settings.Set(EngineKeys.Source, SourceIds.ClaudeCode); // 会再次调用 StartAsync
        Core.Notifier.Show(new(NoticeKind.Info, Core.Text["engine.auto_source.title"], Core.Text["engine.auto_source.text"], [], []));
        return true;
    }

    /// <summary>
    /// 所有模块注册完工具以后调用：读软件索引、检查用户选择的来源并预建快速会话。不发送模型请求，失败时只更新状态。
    /// </summary>
    public async Task StartAsync(CancellationToken ct)
    {
        try
        {
            // 先读好软件名单、文件夹和磁盘，第一次说“打开……”时不用等
            _ = Task.Run(() => { Direct.Suggest("a"); Direct.Match(Core.Text.Language == "en" ? "open this pc" : "打开我的电脑"); }, ct);
            var state = Router.State;
            if (state.Selected != "api" && (await Router.CheckAsync(state.Selected, ct).ConfigureAwait(false)).Problem == FailKind.NotFound
                && await UseWhatIsInstalledAsync(ct).ConfigureAwait(false)) return;
            if (Router.State.Active is { Length: > 0 } active) await Router.Get(active).PrepareAsync(Tasks.Template(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { CoreLog.Error("准备来源时出错", e); }
    }

    public async ValueTask DisposeAsync()
    {
        Tasks.Dispose();
        await Router.DisposeAsync().ConfigureAwait(false);
        _http.Dispose();
    }
}
