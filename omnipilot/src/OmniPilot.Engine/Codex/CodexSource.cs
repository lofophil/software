using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Engine.Codex;

/// <summary>
/// 本机官方 codex app-server。接口按公开的官方文档编写；所有 Codex 调用都在这个文件夹中。
/// 只通过启动参数和会话参数关闭它自己的命令、改文件、插件和电脑操作功能，不修改用户的设置。
/// </summary>
public sealed class CodexSource(ISettings settings, ITextCatalog text, string workDir, Func<IReadOnlyList<string>> locate, TimeProvider time,
    IReadOnlyDictionary<string, string?>? env = null, Func<MissingReason>? why = null, StoreCopies? copies = null, Func<IReadOnlyList<string>?>? inStore = null) : ISubscriptionSource
{
    /// <summary>每次启动时关闭的功能。旧版本不认识的名称会被忽略。</summary>
    private static readonly string[] DisabledFeatures =
    [
        "shell_tool", "unified_exec", "view_image", "sleep_tool", "shell_snapshot", "apps", "plugins", "remote_plugin", "hooks", "multi_agent",
        "computer_use", "browser_use", "browser_use_external", "in_app_browser", "image_generation", "memories", "goals", "tool_suggest",
        "skill_search", "skill_mcp_dependency_install", "worktrees", "workspace_dependencies",
    ];
    private static readonly string[] Required = ["account/read", "account/rateLimits/read", "model/list"];
    private const int MaxSessions = 8;
    /// <summary>等额度的时间；要明显短于整个检查的时限，后面还要读模型、确认工具。</summary>
    private static readonly TimeSpan LimitsWait = TimeSpan.FromSeconds(8);

    private sealed class Session
    {
        public required string Thread;
        public required string Shape;
        public string? Turn, Old;
        public int Batch;
        /// <summary>有没有给模型工具；模型有没有用过。</summary>
        public bool Tools, Called;
        public long Used;
        public TurnFailed? Error;
        public Channel<ModelEvent>? Events;
        public Func<ToolCall, CancellationToken, Task<ToolResult>>? Invoke;
        public CancellationToken Ct;
        public readonly HashSet<string> Streamed = [];
        /// <summary>这一轮的回答，只用来核对引用了哪些网页。</summary>
        public readonly StringBuilder Answer = new();
        /// <summary>这一轮收到的条目类型，写进日志。读写时锁住它。</summary>
        public readonly List<string> Items = [];
        /// <summary>对方报告的结束状态；本软件先结束这一轮时为空。</summary>
        public string Status = "";
        public readonly List<(string Title, string Url, bool Opened)> Pages = [];

        public void Clear() { Streamed.Clear(); Answer.Clear(); Pages.Clear(); Status = ""; Called = false; lock (Items) Items.Clear(); }
        public void Note(string item) { lock (Items) Items.Add(item); }
        public string Summary()
        {
            lock (Items)
                return $"{(Status.Length > 0 ? Status : "由本软件结束")}，条目：{(Items.Count == 0 ? "没有" : string.Join("、", Items.GroupBy(x => x).Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key)))}";
        }
    }

    /// <summary>
    /// 模型目录可能规定某个模型只用“代码模式”：模型只看到 exec，本软件的工具要在 exec 里调用。
    /// 没有说明时，模型会以为没有工具，只用文字回答。
    /// </summary>
    private const string HowToCall = """
        本会话只使用提供给你的工具。工具有两种提供方式：能直接调用时就直接调用；只看到 exec 时，在 exec 里写 JavaScript，用 await tools.工具名({参数}) 调用同名工具，并按 exec 的说明输出你需要的结果。网页搜索也可能放在 exec 里。
        要求操作电脑时必须真正调用工具，不能只用文字说已经做了。这里没有命令行，也不能改文件。
        """;

    private readonly SemaphoreSlim _connect = new(1, 1);
    private readonly ConcurrentDictionary<string, Session> _sessions = new();
    private readonly ConcurrentDictionary<string, Func<ToolCall, CancellationToken, Task<ToolResult>>> _attached = new();
    private readonly object _limitLock = new();
    private CodexConnection? _conn;
    private SourceHealth? _health;
    public string Program => _health?.Program ?? "";
    private IReadOnlyList<string> _mcpNames = [];
    private Dictionary<string, LimitWindow> _limits = [];
    private bool _limitReached;
    private bool? _ordinaryAllowed;
    private long _uses;
    /// <summary>对方没有接受“只用本软件的工具”的会话，这次连接不再请求。</summary>
    private bool _noDirect;
    /// <summary>正在使用的程序，和实际启动的文件：商店版的程序要先复制，启动的是副本。</summary>
    private string _exe = "", _run = "";
    /// <summary>用户换了程序，或者找到了更合适的，等没有任务时换用。</summary>
    private volatile bool _moved;
    /// <summary>要重新启动才能读到现在的登录：运行中的 app-server 不会发现外面重新登录或换了账号（openai/codex #42771）。</summary>
    private volatile bool _renew;
    private string _account = "";
    /// <summary>不能用的程序和它的修改时间；文件更新后会再试。</summary>
    private readonly Dictionary<string, DateTime> _bad = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>这个进程有没有把工具直接提供给模型；没有试过时为 null。</summary>
    private bool? _direct;
    /// <summary>对方报告缺少 Code Mode 组件时完成：这样的程序不能让模型调用工具。</summary>
    private TaskCompletionSource _noTools = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Id => SourceIds.Codex;
    public bool CanSearch => true;
    public event Action? LimitsChanged;
    /// <summary>通知原样转发，语音模块用它接收 thread/realtime/*。</summary>
    public event Action<string, JsonElement>? Notified;
    public IReadOnlyList<LimitWindow> Limits { get { lock (_limitLock) return [.. _limits.Values]; } }

    // ---------- 连接 ----------

    private IEnumerable<string> Arguments()
    {
        foreach (var f in DisabledFeatures) { yield return "-c"; yield return $"features.{f}=false"; }
        foreach (var kv in new[] { "web_search=\"disabled\"", "notify=[]", "project_doc_max_bytes=0", "history.persistence=\"none\"" }) { yield return "-c"; yield return kv; }
        yield return "app-server";
    }

    /// <summary>设置中换了程序位置。没有任务时下一次使用就换；会话留在原来的进程中，所以都作废。</summary>
    public void Moved() => _moved = true;
    public void Renew() => _renew = true;

    private bool Busy => !_attached.IsEmpty || _sessions.Values.Any(s => s.Events is not null);

    private static DateTime Stamp(string exe) { try { return File.GetLastWriteTimeUtc(exe); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return default; } }

    private bool IsBad(string exe) { lock (_bad) return _bad.TryGetValue(exe, out var t) && t == Stamp(exe); }
    private void MarkBad(string exe) { lock (_bad) _bad[exe] = Stamp(exe); }

    /// <summary>
    /// 已连接时直接返回；断开后重新启动，前一个找到的程序不能用时换下一个。refresh 为 true 时重新读取登录和额度，并看有没有换程序。
    /// check 为 true 时还要确认模型能使用工具。失败时返回原因，不抛出异常。
    /// </summary>
    private async Task<SourceHealth> ConnectAsync(bool refresh, CancellationToken ct, bool check = false)
    {
        await _connect.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_conn is { Alive: true })
            {
                bool again = _renew || _health is { Problem: FailKind.LoginExpired };
                // 商店版更新后，原来的安装文件夹没有了
                if (ProgramLocator.IsProtected(_exe) && !File.Exists(_exe)) _moved = true;
                if (_health is { Ready: true } && !refresh && !_moved && !again) return _health;
                bool same = !refresh && !_moved || (await LocateAsync(ct).ConfigureAwait(false)).FirstOrDefault(e => !IsBad(e)) is { } first && first.Equals(_exe, StringComparison.OrdinalIgnoreCase);
                _moved = !same;
                if (same && !again || Busy)
                {
                    var h = await OpenAsync(check, ct).ConfigureAwait(false);
                    return _health = same && !again || !h.Ready ? h : h with { Note = text[same ? "engine.account.later" : "engine.program.later"] };
                }
                CoreLog.Info(same ? "重新启动 Codex，读取现在的登录" : "换用另一个 Codex 程序");
            }
            await DropAsync().ConfigureAwait(false);
            (_moved, _renew) = (false, false);
            var all = await LocateAsync(ct).ConfigureAwait(false);
            if (all.Count == 0) return _health = SourceHealth.Bad(FailKind.NotFound, text[(why?.Invoke() ?? MissingReason.NotFound) switch
            { MissingReason.NotInChosenPlace => "engine.codex.not_there", MissingReason.DesktopOnly => "engine.codex.desktop_only", _ => "engine.codex.not_found" }]);
            var good = all.Where(e => !IsBad(e)).ToList();
            // 都试过了：用户点“重新检查”时再试一遍，做任务时直接说明原因
            if (good.Count == 0 && !refresh && _health is { Ready: false }) return _health;
            if (good.Count == 0) good = [.. all];
            SourceHealth? reason = null;
            var indirect = new List<string>();
            foreach (var exe in good)
            {
                var h = _health = await StartAsync(exe, check || good.Count > 1, ct).ConfigureAwait(false);
                if (h.Ready && _direct == false && good.Count > 1) { indirect.Add(exe); await DropAsync().ConfigureAwait(false); continue; } // 后面可能有直接提供工具的
                if (h.Problem is not (FailKind.Incompatible or FailKind.Crashed)) { indirect.ForEach(MarkBad); Tidy(); return h; }
                if (h.Problem == FailKind.Incompatible || good.Count > 1) MarkBad(exe);
                reason ??= h;
                await DropAsync().ConfigureAwait(false);
                if (good.Count > 1) CoreLog.Warn("这个 Codex 不能使用，换下一个");
            }
            if (indirect.Count > 0) return _health = await StartAsync(indirect[0], true, ct).ConfigureAwait(false);
            // 只找到商店版，又不能准备它的副本：和没有安装一样，要用户先处理
            return _health = all.All(ProgramLocator.IsProtected) ? reason! with { Problem = FailKind.NotFound } : reason!;
        }
        finally { _connect.Release(); }
    }

    /// <summary>查找和复制都要读写文件，不能占用界面线程。</summary>
    private Task<IReadOnlyList<string>> LocateAsync(CancellationToken ct) => Task.Run(locate, ct);

    /// <summary>已经换用现在的程序，删除商店版旧版本的副本。原来的进程可能还没有完全退出，所以多试几次。</summary>
    private void Tidy()
    {
        if (copies is null || inStore is null) return;
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 4; i++)
            {
                if (inStore() is not { } now || copies.Tidy(now)) return; // 系统不能查询时不删除
                await Task.Delay(1500).ConfigureAwait(false);
            }
        });
    }

    private async Task<SourceHealth> StartAsync(string exe, bool check, CancellationToken ct)
    {
        (_exe, _run) = (exe, exe);
        try
        {
            if (copies is not null && ProgramLocator.IsProtected(exe)) _run = await Task.Run(() => copies.Get(exe), ct).ConfigureAwait(false);
            Directory.CreateDirectory(workDir);
            var c = new CodexConnection(_run, Arguments(), workDir, env);
            var signal = _noTools = new(TaskCreationOptions.RunContinuationsAsynchronously);
            (_noDirect, _direct) = (false, null);
            void Look(string line) { if (CodexDiagnostics.NoTools(line) && signal.TrySetResult()) OnNoTools(c); }
            c.Diagnosed += Look;
            c.Notified += (m, p) => { if (m == "warning") Look(Str(p, "message") ?? ""); };
            c.Notified += OnNotified;
            c.Garbled += () => FailAll(new(FailKind.ServerError, text["engine.garbled"]));
            c.ServerRequest = OnServerRequest;
            _conn = c;
            c.Listen();
            _ = c.Closed.ContinueWith(_ => { if (ReferenceEquals(_conn, c)) FailAll(new(FailKind.Crashed, text["engine.codex.exited"])); }, TaskScheduler.Default);
        }
        catch (CopyException e)
        {
            CoreLog.Error("不能准备商店版 Codex", e);
            return SourceHealth.Bad(FailKind.Crashed, text.Format("engine.codex.copy_failed", text["engine.codex.copy." + e.Problem.ToString().ToLowerInvariant()]));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            CoreLog.Error("Codex 不能启动", e);
            return SourceHealth.Bad(FailKind.Crashed, text.Format("engine.codex.start_failed",
                // 完整的说明里有本机的路径，只写进日志
                e is System.ComponentModel.Win32Exception w ? new System.ComponentModel.Win32Exception(w.NativeErrorCode).Message : Redactor.Clean(e.Message)));
        }
        return await OpenAsync(check, ct).ConfigureAwait(false);
    }

    /// <summary>在已经启动的进程上读取登录、模型和额度。</summary>
    private async Task<SourceHealth> OpenAsync(bool check, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        SourceHealth h;
        try
        {
            h = await HandshakeAsync(_conn!, _health is null or { Version: "" }, limit.Token).ConfigureAwait(false);
            if (h.Ready && check)
            {
                _health = h; // 选择模型时要用
                await TryToolsAsync(limit.Token).ConfigureAwait(false);
            }
            if (h.Ready && _noTools.Task.IsCompleted) h = SourceHealth.Bad(FailKind.Incompatible, text["engine.codex.no_tools"]);
            else if (h.Ready && _direct == false) h = h with { Note = text["engine.codex.indirect"] };
            else if (h.Ready && !_limitsRead) h = h with { Note = text["engine.codex.no_limits"] };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { await DropAsync().ConfigureAwait(false); h = SourceHealth.Bad(FailKind.Crashed, text["engine.codex.no_answer"]); }
        catch (IOException) { await DropAsync().ConfigureAwait(false); h = SourceHealth.Bad(FailKind.Crashed, text["engine.codex.exited"]); }
        catch (CodexRpcException e) when (e.Unsupported) { h = SourceHealth.Bad(FailKind.Incompatible, TooOld(e)); }
        catch (CodexRpcException e) when (IsLogin(e.Message)) { h = SourceHealth.Bad(FailKind.LoginExpired, Login(Redactor.Clean(e.Message))) with { Version = _version }; }
        catch (CodexRpcException e) { h = SourceHealth.Bad(FailKind.ServerError, Redactor.Clean(e.Message)); }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            CoreLog.Error("Codex 返回的内容和预期不同", e);
            h = SourceHealth.Bad(FailKind.Incompatible, text.Format("engine.codex.incompatible", "response"));
        }
        return h with { Program = ProgramLocator.Short(_run) };
    }

    /// <summary>给用户看的说明；对方的英文原文只写进日志。</summary>
    private string TooOld(CodexRpcException e)
    {
        CoreLog.Warn("Codex 接口不兼容：" + CodexDiagnostics.Warning(e.Message));
        return text.Format("engine.codex.incompatible", e.Method);
    }

    private static readonly ToolDef Sample = new("check", "check", JsonDocument.Parse("""{"type":"object"}""").RootElement, Risk.ReadOnly, "engine", (_, _, _) => Task.FromResult(ToolResult.Success(null)));

    /// <summary>建立一个带工具的会话再关闭，不发送模型请求：看工具能不能直接提供给模型，以及对方有没有报告缺少组件。</summary>
    private async Task TryToolsAsync(CancellationToken ct)
    {
        if (_direct is not null) return;
        try
        {
            var thread = await StartThreadAsync(Model(ModelTier.Fast).Id, "check", [Sample], false, null, ct).ConfigureAwait(false);
            // 提醒走另一条管道，可能比回答晚一点
            await Task.WhenAny(_noTools.Task, Task.Delay(300, ct)).ConfigureAwait(false);
            Unsubscribe(new() { Thread = thread, Shape = "" });
        }
        catch (CodexRpcException e) when (!e.Unsupported && !IsLogin(e.Message)) { CoreLog.Warn("没有确认 Codex 能不能使用工具：" + CodexDiagnostics.Warning(e.Message)); }
    }

    /// <summary>缺少组件的提醒可能在会话开始以后才到：正在等回答、还没有用过工具的会话换程序重来。</summary>
    private void OnNoTools(CodexConnection c)
    {
        CoreLog.Warn("Codex 缺少 Code Mode 组件，模型不能使用工具");
        if (ReferenceEquals(_conn, c)) foreach (var s in _sessions.Values.Where(s => s is { Tools: true, Called: false })) s.Events?.Writer.TryWrite(new ToolsMissing());
    }

    /// <summary>只在本文件内使用：这个程序不能让模型调用工具。</summary>
    private sealed record ToolsMissing : ModelEvent;

    /// <summary>不再用现在这个程序，下次连接时换下一个。</summary>
    private async Task GiveUpAsync()
    {
        await _connect.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_noTools.Task.IsCompleted || _conn is null) return; // 别的任务已经换过了
            MarkBad(_exe);
            _health = SourceHealth.Bad(FailKind.Incompatible, text["engine.codex.no_tools"]) with { Program = ProgramLocator.Short(_run) };
            FailAll(new(FailKind.Crashed, text["engine.codex.exited"]));
            await DropAsync().ConfigureAwait(false);
        }
        finally { _connect.Release(); }
    }

    private async Task DropAsync()
    {
        _sessions.Clear();
        if (_conn is { } c) { _conn = null; await c.DisposeAsync().ConfigureAwait(false); }
    }

    private CodexConnection? _greeted;
    private bool _limitsRead;
    private string _version = "";

    private async Task<SourceHealth> HandshakeAsync(CodexConnection c, bool first, CancellationToken ct)
    {
        if (!ReferenceEquals(_greeted, c))
        {
            var hello = await c.RequestAsync("initialize", new
            {
                clientInfo = new { name = "omnipilot", title = "OmniPilot", version = EngineServices.Version },
                capabilities = new { experimentalApi = true },
            }, ct).ConfigureAwait(false);
            await c.NotifyAsync("initialized", ct).ConfigureAwait(false);
            _version = Str(hello, "userAgent") ?? "";
            _greeted = c;
            // 只取出 MCP 插件的名称，用来逐个停用；其余设置不保存、不记录
            var config = Get(await c.RequestAsync("config/read", new { includeLayers = false }, ct).ConfigureAwait(false), "config");
            _mcpNames = Get(config, "mcp_servers") is { ValueKind: JsonValueKind.Object } servers ? [.. servers.EnumerateObject().Select(p => p.Name)] : [];
        }
        var account = await c.RequestAsync(Required[0], new { refreshToken = false }, ct).ConfigureAwait(false);
        var who = Get(account, "account");
        if (who.ValueKind != JsonValueKind.Object)
            return SourceHealth.Bad(FailKind.LoginExpired, text["engine.codex.login"]) with { Version = _version };
        // 用 API 密钥登录的 Codex 会另外收费，不能当作订阅额度使用
        if (Str(who, "type") != "chatgpt")
            return SourceHealth.Bad(FailKind.LoginExpired, text["engine.codex.not_subscription"]) with { Version = _version };
        var h = new SourceHealth(true, null, "") { Plan = Str(who, "planType") ?? "", Version = _version }.WithAccount(Str(who, "email"));
        if (h.AccountKey != _account)
        {
            // 换了账号，原来读到的额度不是它的
            if (_account.Length > 0) lock (_limitLock) (_limits, _limitReached, _ordinaryAllowed) = ([], false, null);
            _account = h.AccountKey;
        }
        try
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(LimitsWait);
            ReadLimits(await c.RequestAsync(Required[1], null, wait.Token).ConfigureAwait(false));
            _limitsRead = true;
        }
        // 读额度要联网，网络不通时可能一直没有回答
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            CoreLog.Warn("读不到 Codex 额度：没有回答");
            _limitsRead = false;
        }
        // 登录是好的，只是额度暂时读不到，例如网络不稳：仍然可以使用。真的用完时，对方会在回答时说明
        catch (CodexRpcException e) when (!e.Unsupported && !IsLogin(e.Message))
        {
            CoreLog.Warn("读不到 Codex 额度：" + CodexDiagnostics.Warning(e.Message));
            _limitsRead = false;
        }
        var models = (await c.RequestAsync(Required[2], new { limit = 100, includeHidden = false }, ct).ConfigureAwait(false))
            .GetProperty("data").EnumerateArray().Select(ReadModel).ToList();
        if (first) CoreLog.Info($"Codex 已连接，读到 {models.Count} 个模型");
        return h with { Models = models, Limits = Limits };
    }

    private static ModelInfo ReadModel(JsonElement m)
    {
        var efforts = Get(m, "supportedReasoningEfforts") is { ValueKind: JsonValueKind.Array } es
            ? es.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : Str(e, "reasoningEffort")).OfType<string>().ToList() : [];
        bool vision = Get(m, "inputModalities") is not { ValueKind: JsonValueKind.Array } mods || mods.EnumerateArray().Any(x => x.GetString() == "image");
        string? fast = Get(m, "serviceTiers") is { ValueKind: JsonValueKind.Array } tiers
            ? tiers.EnumerateArray().Where(t => $"{Str(t, "id")} {Str(t, "name")}".Contains("fast", StringComparison.OrdinalIgnoreCase)).Select(t => Str(t, "id")).FirstOrDefault() : null;
        var id = Str(m, "model") ?? m.GetProperty("id").GetString()!;
        return new(id, Str(m, "displayName") ?? id, vision, efforts, fast, Get(m, "isDefault").ValueKind == JsonValueKind.True);
    }

    public async Task<SourceHealth> CheckAsync(CancellationToken ct)
    {
        var h = await ConnectAsync(true, ct, check: true).ConfigureAwait(false);
        LimitsChanged?.Invoke();
        return h;
    }

    // ---------- 额度 ----------

    private void ReadLimits(JsonElement r)
    {
        var byId = Get(r, "rateLimitsByLimitId");
        var snap = byId.ValueKind == JsonValueKind.Object && byId.TryGetProperty("codex", out var own) && own.ValueKind == JsonValueKind.Object ? own : Get(r, "rateLimits");
        lock (_limitLock)
        {
            _limits = [];
            _ordinaryAllowed = Get(r, "ordinaryUsageAllowed").ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
            Merge(snap);
        }
    }

    private void Merge(JsonElement snap)
    {
        if (snap.ValueKind != JsonValueKind.Object) return;
        foreach (var name in new[] { "primary", "secondary" })
        {
            var w = Get(snap, name);
            if (w.ValueKind != JsonValueKind.Object || !w.TryGetProperty("usedPercent", out var used)) continue;
            // 按时长区分，不看放在哪个位置
            var kind = Get(w, "windowDurationMins") is { ValueKind: JsonValueKind.Number } m ? m.GetInt64() switch { 300 => "5h", 10080 => "week", _ => "other" }
                : name == "primary" ? "5h" : "week";
            DateTimeOffset? reset = Get(w, "resetsAt") is { ValueKind: JsonValueKind.Number } at ? DateTimeOffset.FromUnixTimeSeconds(at.GetInt64()) : null;
            _limits[kind] = new(kind, Math.Clamp(100 - used.GetDouble(), 0, 100), reset ?? _limits.GetValueOrDefault(kind)?.ResetsAt);
        }
        _limitReached = Get(snap, "rateLimitReachedType").ValueKind == JsonValueKind.String;
    }

    public async Task<bool> HasRecoveredAsync(double reserve, DateTimeOffset? resetsAt, CancellationToken ct)
    {
        var h = await ConnectAsync(true, ct).ConfigureAwait(false);
        if (!h.Ready) return false;
        LimitsChanged?.Invoke();
        lock (_limitLock)
        {
            if (_limits.Values.Any(l => l.RemainingPercent <= reserve) || _limitReached || _ordinaryAllowed == false) return false;
            return _ordinaryAllowed == true || resetsAt is null || time.GetUtcNow() >= resetsAt;
        }
    }

    public bool? HasRoom(double reserve)
    {
        lock (_limitLock)
        {
            if (_limits.Values.Any(l => l.RemainingPercent <= reserve) || _limitReached || _ordinaryAllowed == false) return false;
            return _limits.Count > 0 || _ordinaryAllowed == true ? true : null;
        }
    }

    /// <summary>只有额度用完时填写重置时间：取已经用完的窗口中最晚的一个。</summary>
    private DateTimeOffset? ResetTime()
    {
        lock (_limitLock)
        {
            var known = _limits.Values.Where(l => l.ResetsAt is not null).ToList();
            var spent = known.Where(l => l.RemainingPercent <= 0).ToList();
            return spent.Count > 0 ? spent.Max(l => l.ResetsAt) : known.OrderBy(l => l.RemainingPercent).FirstOrDefault()?.ResetsAt;
        }
    }

    // ---------- 会话 ----------

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];

    private string Shape(ModelRequest r) => Hash(string.Join('\n', r.Tools.Select(t => t.Name + t.Desc + t.Schema.GetRawText()))
        + r.Instructions + r.WebSearch + Model(r.Tier).Id);

    private ModelInfo Model(ModelTier tier)
    {
        var models = _health?.Models ?? [];
        var want = settings.Get(tier == ModelTier.Fast ? EngineKeys.CodexFast : EngineKeys.CodexStrong, "");
        ModelInfo? Named(string id) => models.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        return (want.Length > 0 ? Named(want) : null) ?? Named(tier == ModelTier.Fast ? "gpt-6-luna" : "gpt-6-sol")
            ?? models.FirstOrDefault(m => m.IsDefault) ?? models.FirstOrDefault() ?? new("", "", true, [], null, true);
    }

    private string? Effort(ModelTier tier)
    {
        var m = Model(tier);
        var want = settings.Get(tier == ModelTier.Fast ? EngineKeys.EffortFast : EngineKeys.EffortStrong, tier == ModelTier.Fast ? "low" : "high");
        return m.Efforts.Count == 0 || m.Efforts.Contains(want) ? want : null;
    }

    private async Task<Session> StartThreadAsync(ModelRequest r, CancellationToken ct)
    {
        var thread = await StartThreadAsync(Model(r.Tier).Id, r.Instructions, r.Tools, r.WebSearch, settings.Get(EngineKeys.FastMode, false) ? Model(r.Tier).FastTier : null, ct).ConfigureAwait(false);
        return new() { Thread = thread, Shape = Shape(r), Tools = r.Tools.Count > 0 };
    }

    private async Task<string> StartThreadAsync(string model, string instructions, IReadOnlyList<ToolDef> tools, bool webSearch, string? tier, CancellationToken ct)
    {
        // 直接把工具交给模型，不经过 exec，也没有 Codex 自己的工具；这样的会话不能搜索网页
        bool direct = tools.Count > 0 && !webSearch && !_noDirect;
        var config = new Dictionary<string, object> { ["web_search"] = webSearch ? "live" : "disabled" };
        if (_mcpNames.Count > 0) config["mcp_servers"] = _mcpNames.ToDictionary(n => n, _ => new { enabled = false });
        var args = new Dictionary<string, object?>
        {
            ["cwd"] = workDir, ["approvalPolicy"] = "never", ["sandbox"] = "read-only", ["ephemeral"] = true, ["serviceName"] = "omnipilot",
            ["baseInstructions"] = instructions, ["developerInstructions"] = HowToCall, ["config"] = config, ["environments"] = Array.Empty<object>(),
            ["dynamicTools"] = tools.Select(t => new { type = "function", name = t.Name, description = t.Desc, inputSchema = t.Schema }).ToList(),
        };
        if (model.Length > 0) args["model"] = model;
        if (tier is not null) args["serviceTier"] = tier;
        if (direct) args["isolatedDynamicTools"] = true;
        JsonElement res;
        try { res = await _conn!.RequestAsync("thread/start", args, ct).ConfigureAwait(false); }
        catch (CodexRpcException e) when (direct && !IsLogin(e.Message) && !(e.Unsupported && e.Message.Contains("thread/start")))
        {
            CoreLog.Warn("Codex 没有接受只用本软件工具的会话，改用普通会话：" + CodexDiagnostics.Warning(e.Message));
            _noDirect = true;
            args.Remove("isolatedDynamicTools");
            res = await _conn!.RequestAsync("thread/start", args, ct).ConfigureAwait(false);
        }
        bool isolated = Get(res, "isolatedDynamicTools").ValueKind == JsonValueKind.True;
        if (tools.Count > 0 && !webSearch) _direct = isolated;
        CoreLog.Info($"Codex 会话：模型 {CodexDiagnostics.Code(Str(res, "model") ?? model)}，工具 {tools.Count} 个，{(isolated ? "直接提供给模型" : "普通会话，工具可能放在 exec 里")}，网页搜索{(webSearch ? "打开" : "关闭")}");
        return res.GetProperty("thread").GetProperty("id").GetString()!;
    }

    private static string Warm(ModelTier t) => "warm:" + t;

    public async Task PrepareAsync(ModelRequest r, CancellationToken ct)
    {
        if (!(await ConnectAsync(false, ct).ConfigureAwait(false)).Ready) return;
        if (_sessions.TryGetValue(Warm(r.Tier), out var old) && old.Shape == Shape(r)) return;
        try
        {
            var s = await StartThreadAsync(r, ct).ConfigureAwait(false);
            if (_sessions.TryGetValue(Warm(r.Tier), out old)) Unsubscribe(old);
            _sessions[Warm(r.Tier)] = s;
        }
        catch (Exception e) when (e is CodexRpcException or IOException) { CoreLog.Warn("预建会话失败：" + e.Message); }
    }

    public bool HasSession(string session) => !_moved && !_renew && _conn is { Alive: true } && _sessions.ContainsKey(session);

    public void CloseSession(string session) { if (_sessions.TryRemove(session, out var s)) Unsubscribe(s); }

    private void Unsubscribe(Session s)
    {
        if (_conn is not { Alive: true } c) return;
        _ = Task.Run(async () =>
        {
            try { await c.RequestAsync("thread/unsubscribe", new { threadId = s.Thread }, new CancellationTokenSource(5000).Token).ConfigureAwait(false); }
            catch (Exception e) when (e is CodexRpcException or IOException or OperationCanceledException) { CoreLog.Info("关闭会话：" + e.Message); }
        });
    }

    private async Task<Session> SessionAsync(ModelRequest r, CancellationToken ct)
    {
        var shape = Shape(r);
        if (_sessions.TryGetValue(r.Session, out var s) && s.Shape == shape) { s.Used = ++_uses; return s; }
        if (s is not null) CloseSession(r.Session);
        if (_sessions.TryRemove(Warm(r.Tier), out var warm))
        {
            if (warm.Shape == shape) s = warm; else { Unsubscribe(warm); s = null; }
        }
        else s = null;
        s ??= await StartThreadAsync(r, ct).ConfigureAwait(false);
        s.Used = ++_uses;
        _sessions[r.Session] = s;
        foreach (var k in _sessions.Where(p => p.Value.Events is null && p.Key != r.Session && !p.Key.StartsWith("warm:")).OrderByDescending(p => p.Value.Used).Skip(MaxSessions - 1).Select(p => p.Key).ToList())
            CloseSession(k);
        return s;
    }

    private static List<object> Input(UserInput i)
    {
        var list = new List<object>();
        if (i.Text.Length > 0) list.Add(new { type = "text", text = i.Text, text_elements = Array.Empty<object>() });
        list.AddRange(i.Images.Select(p => (object)new { type = "image", url = "data:image/png;base64," + Convert.ToBase64String(p) }));
        return list;
    }

    // ---------- 一次回复 ----------

    public async IAsyncEnumerable<ModelEvent> RunAsync(ModelRequest r, [EnumeratorCancellation] CancellationToken ct)
    {
        while (true)
        {
            // 已经说过话的会话换程序后没有上文，要由任务中心带上全部内容重来
            bool begun = HasSession(r.Session), again = false;
            await foreach (var e in TurnAsync(r, ct).ConfigureAwait(false))
            {
                if (e is ToolsMissing) { again = true; break; }
                begun |= e is not ModelUsed;
                yield return e;
            }
            if (!again) yield break;
            await GiveUpAsync().ConfigureAwait(false);
            if (begun) { yield return new TurnFailed(FailKind.Crashed, text["engine.codex.exited"]); yield break; }
        }
    }

    private async IAsyncEnumerable<ModelEvent> TurnAsync(ModelRequest r, [EnumeratorCancellation] CancellationToken ct)
    {
        var health = await ConnectAsync(false, ct).ConfigureAwait(false);
        if (!health.Ready) { yield return new TurnFailed(health.Problem ?? FailKind.ServerError, health.Message); yield break; }
        var model = Model(r.Tier);
        yield return new ModelUsed(model.Name, model.Vision);

        Session? s = null;
        ModelEvent? failed = null;
        var events = Channel.CreateUnbounded<ModelEvent>();
        try
        {
            s = await SessionAsync(r, ct).ConfigureAwait(false);
            (s.Events, s.Invoke, s.Ct, s.Old, s.Turn, s.Error) = (events, r.Invoke, ct, s.Turn, null, null);
            s.Clear();
            if (s.Tools && _noTools.Task.IsCompleted) failed = new ToolsMissing();
            var args = new Dictionary<string, object?> { ["threadId"] = s.Thread, ["input"] = Input(r.Input) };
            if (Effort(r.Tier) is { } effort) args["effort"] = effort;
            // 打断时也要拿到回复编号，否则不能通知对方停止，所以这里不使用 ct
            if (failed is null)
            {
                var res = await _conn!.RequestAsync("turn/start", args, new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token).ConfigureAwait(false);
                s.Turn ??= Str(Get(res, "turn"), "id");
            }
        }
        catch (CodexRpcException e) when (IsLogin(e.Message)) { failed = new TurnFailed(FailKind.LoginExpired, Login(Redactor.Clean(e.Message))); }
        catch (CodexRpcException e) when (e.Unsupported) { failed = new TurnFailed(FailKind.Incompatible, TooOld(e)); }
        catch (CodexRpcException e) { failed = new TurnFailed(e.Code == -32001 ? FailKind.RateLimited : FailKind.ServerError, Redactor.Clean(e.Message)); }
        catch (IOException) { failed = new TurnFailed(FailKind.Crashed, text["engine.codex.exited"]); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { failed = new TurnFailed(FailKind.ServerError, text["engine.codex.no_answer"]); }
        if (failed is not null)
        {
            if (failed is TurnFailed { Kind: FailKind.LoginExpired }) _renew = true;
            if (s is not null) s.Events = null;
            yield return failed;
            yield break;
        }

        bool ended = false;
        try
        {
            await foreach (var e in events.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                ended = e is TurnCompleted or TurnFailed or ToolsMissing;
                if (e is TurnFailed { Kind: FailKind.LoginExpired }) _renew = true;
                yield return e;
                if (ended) yield break;
            }
        }
        finally
        {
            s!.Events = null;
            s.Invoke = null;
            CoreLog.Info("Codex 这一轮：" + s.Summary());
            if (!ended) Interrupt(s);
        }
    }

    /// <summary>通知对方停止，不等待结果。</summary>
    private void Interrupt(Session s)
    {
        if (_conn is not { Alive: true } c || s.Turn is not { } turn) return;
        _ = Task.Run(async () =>
        {
            try { await c.RequestAsync("turn/interrupt", new { threadId = s.Thread, turnId = turn }, new CancellationTokenSource(5000).Token).ConfigureAwait(false); }
            catch (Exception e) when (e is CodexRpcException or IOException or OperationCanceledException) { CoreLog.Info("打断回复：" + e.Message); }
        });
    }

    public async Task<bool> SteerAsync(string session, UserInput more, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(session, out var s) || s.Events is null || s.Turn is null || _conn is null) return false;
        try
        {
            await _conn.RequestAsync("turn/steer", new { threadId = s.Thread, input = Input(more), expectedTurnId = s.Turn }, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is CodexRpcException or IOException) { CoreLog.Info("补充要求没有送达，留到下一轮：" + e.Message); return false; }
    }

    private void FailAll(TurnFailed f)
    {
        foreach (var s in _sessions.Values) s.Events?.Writer.TryWrite(f);
    }

    private Session? ByThread(JsonElement p) => Str(p, "threadId") is { } id ? _sessions.Values.FirstOrDefault(s => s.Thread == id) : null;

    private void OnNotified(string method, JsonElement p)
    {
        switch (method)
        {
            case "account/rateLimits/updated":
                lock (_limitLock) Merge(Get(p, "rateLimits"));
                LimitsChanged?.Invoke();
                break;
            case "turn/started" when Current(p) is { } s: s.Turn ??= Str(Get(p, "turn"), "id"); break;
            case "item/agentMessage/delta" when Current(p) is { } s:
                var item = p.GetProperty("itemId").GetString()!;
                s.Streamed.Add(item);
                var piece = p.GetProperty("delta").GetString() ?? "";
                s.Answer.Append(piece);
                s.Events?.Writer.TryWrite(new TextDelta(item, piece));
                break;
            case "item/completed" when Current(p) is { } s && Get(p, "item") is { ValueKind: JsonValueKind.Object } it: OnItem(s, it); break;
            case "warning": CoreLog.Warn("Codex 提醒：" + CodexDiagnostics.Warning(Str(p, "message"))); break;
            case "configWarning": CoreLog.Warn("Codex 设置提醒：" + CodexDiagnostics.Warning(Str(p, "summary") + " " + Str(p, "details"))); break;
            case "thread/tokenUsage/updated" when Current(p) is { } s:
                s.Batch++; // 模型的一次回复结束，之后的工具调用属于下一次
                var last = Get(Get(p, "tokenUsage"), "last");
                s.Events?.Writer.TryWrite(new UsageReported("", Num(last, "inputTokens"), Num(last, "cachedInputTokens"), Num(last, "outputTokens"), 0, false));
                break;
            case "error" when Current(p) is { } s && Get(p, "willRetry").ValueKind != JsonValueKind.True: s.Error = Failure(Get(p, "error")); break;
            case "turn/completed" when Current(p) is { } s:
                var turn = Get(p, "turn");
                s.Status = CodexDiagnostics.Code(Str(turn, "status"));
                foreach (var c in Cited(s)) s.Events?.Writer.TryWrite(c);
                s.Events?.Writer.TryWrite(Str(turn, "status") switch
                {
                    "completed" => new TurnCompleted(),
                    "failed" => Get(turn, "error") is { ValueKind: JsonValueKind.Object } err ? Failure(err) : s.Error ?? new(FailKind.ServerError, "failed"),
                    _ => s.Error ?? new TurnFailed(FailKind.ServerError, text["engine.interrupted"]),
                });
                break;
        }
        Notified?.Invoke(method, p);
    }

    private static void OnItem(Session s, JsonElement it)
    {
        var type = Str(it, "type");
        var status = Str(it, "status") is { } st ? " " + CodexDiagnostics.Code(st) : "";
        switch (type)
        {
            case "agentMessage":
                if (Str(it, "id") is { } id && !s.Streamed.Contains(id) && Str(it, "text") is { Length: > 0 } full)
                {
                    s.Answer.Append(full);
                    s.Events?.Writer.TryWrite(new TextDelta(id, full));
                }
                s.Note(type);
                break;
            case "dynamicToolCall": s.Note($"dynamicToolCall({CodexDiagnostics.Code(Str(it, "tool"))}{status})"); break;
            case "webSearch":
                var action = Get(it, "action");
                if (Str(action, "url") is { } opened) AddPage(s, "", opened, true);
                int before = s.Pages.Count;
                if (Get(it, "results") is { ValueKind: JsonValueKind.Array } results) FindPages(s, results, 0);
                s.Note($"webSearch({CodexDiagnostics.Code(Str(action, "type"))}，网页 {s.Pages.Count - before})");
                break;
            default: s.Note(CodexDiagnostics.Code(type) + status); break;
        }
    }

    /// <summary>搜索结果的格式没有固定的定义，只取出其中的网址和标题。</summary>
    private static void FindPages(Session s, JsonElement e, int depth)
    {
        if (depth > 5 || s.Pages.Count >= 200) return;
        if (e.ValueKind == JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) FindPages(s, x, depth + 1); return; }
        if (e.ValueKind != JsonValueKind.Object) return;
        if ((Str(e, "url") ?? Str(e, "link")) is { } url) AddPage(s, Str(e, "title") ?? Str(e, "name") ?? "", url, false);
        foreach (var x in e.EnumerateObject()) if (x.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object) FindPages(s, x.Value, depth + 1);
    }

    private static void AddPage(Session s, string title, string url, bool opened)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return;
        int i = s.Pages.FindIndex(p => p.Url.TrimEnd('/') == url.TrimEnd('/'));
        if (i < 0) s.Pages.Add((title, url, opened));
        else s.Pages[i] = (s.Pages[i].Title.Length > 0 ? s.Pages[i].Title : title, s.Pages[i].Url, s.Pages[i].Opened || opened);
    }

    /// <summary>
    /// 答案的来源：文字里写出、并且搜索确实返回过的网页。文字里没有写网址时，用打开过的网页，没有打开过就用最前面的结果。
    /// 文字里的网址都对不上时不报告，界面会写明来源没有另外确认。
    /// </summary>
    private static IEnumerable<CitationFound> Cited(Session s)
    {
        var text = s.Answer.ToString();
        var pages = s.Pages.Where(p => text.Contains(p.Url.TrimEnd('/'), StringComparison.Ordinal)).ToList();
        if (pages.Count == 0 && !text.Contains("http://") && !text.Contains("https://"))
            pages = [.. (s.Pages.Any(p => p.Opened) ? s.Pages.Where(p => p.Opened) : s.Pages).Take(5)];
        return pages.Select(p => new CitationFound(p.Title.Length > 0 ? p.Title : p.Url, p.Url));
    }

    /// <summary>只接受正在进行的这一轮的通知；被打断的旧回复可能还会发来内容。</summary>
    private Session? Current(JsonElement p)
    {
        if (ByThread(p) is not { Events: not null } s) return null;
        var turn = Str(p, "turnId") ?? Str(Get(p, "turn"), "id");
        return turn is null || (s.Turn is null ? turn != s.Old : turn == s.Turn) ? s : null;
    }

    /// <summary>有的版本只在文字中写明登录失效，例如“401 Unauthorized”。</summary>
    private static bool IsLogin(string message) => message.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) || message.Contains("401 ", StringComparison.Ordinal)
        || message.Contains("authentication required", StringComparison.OrdinalIgnoreCase);

    /// <summary>给用户看怎样处理，对方的原文只写进日志。</summary>
    private string Login(string raw)
    {
        CoreLog.Warn("Codex 登录失效：" + raw);
        return text["engine.codex.login"];
    }

    internal TurnFailed Failure(JsonElement e)
    {
        var message = Redactor.Clean(Str(e, "message"));
        var info = Get(e, "codexErrorInfo");
        string? name = info.ValueKind == JsonValueKind.String ? info.GetString() : null;
        int? status = null;
        if (info.ValueKind == JsonValueKind.Object && info.EnumerateObject().FirstOrDefault() is { Name.Length: > 0 } v)
        {
            name = v.Name;
            if (Get(v.Value, "httpStatusCode") is { ValueKind: JsonValueKind.Number } sc) status = sc.GetInt32();
        }
        var kind = name switch
        {
            "usageLimitExceeded" => FailKind.QuotaExhausted,
            "unauthorized" => FailKind.LoginExpired,
            "rateLimitExceeded" => FailKind.RateLimited,
            "contextWindowExceeded" => FailKind.ContextTooLong,
            "httpConnectionFailed" or "responseStreamConnectionFailed" or "responseStreamDisconnected" or "responseTooManyFailedAttempts" =>
                status switch { null => FailKind.Offline, 401 => FailKind.LoginExpired, 429 => FailKind.RateLimited, _ => FailKind.ServerError },
            "badRequest" => FailKind.BadRequest,
            _ => IsLogin(message) ? FailKind.LoginExpired : FailKind.ServerError,
        };
        return new(kind, kind == FailKind.LoginExpired ? Login(message) : message, kind == FailKind.QuotaExhausted ? ResetTime() : null);
    }

    // ---------- 对方的请求 ----------

    private async Task<object> OnServerRequest(string method, JsonElement p)
    {
        switch (method)
        {
            case "item/tool/call": return await OnToolCall(p).ConfigureAwait(false);
            // 不执行模型写的命令，也不让它改文件
            case "item/commandExecution/requestApproval" or "item/fileChange/requestApproval":
                CoreLog.Warn("已拒绝 Codex 的请求：" + method);
                return new { decision = "decline" };
            case "execCommandApproval" or "applyPatchApproval":
                CoreLog.Warn("已拒绝 Codex 的请求：" + method);
                return new { decision = "denied" };
            default:
                CoreLog.Warn("不支持 Codex 的请求：" + method);
                throw new CodexRpcException(-32601, "OmniPilot does not allow " + method);
        }
    }

    private async Task<object> OnToolCall(JsonElement p)
    {
        var s = ByThread(p);
        var ct = s?.Ct ?? CancellationToken.None;
        var invoke = s?.Invoke ?? (Str(p, "threadId") is { } t ? _attached.GetValueOrDefault(t) : null);
        if (invoke is null || s is not null && s.Turn is not null && Str(p, "turnId") is { } turn && turn != s.Turn)
            return new { contentItems = new[] { new { type = "inputText", text = "已停止" } }, success = false };
        if (s is not null) s.Called = true;
        var args = Get(p, "arguments");
        if (args.ValueKind == JsonValueKind.String) args = Parse(args.GetString()!);
        var r = await invoke(new(p.GetProperty("tool").GetString()!, args, s is null ? "" : "c" + s.Batch), ct).ConfigureAwait(false);
        var items = new List<object> { new { type = "inputText", text = r.Json } };
        if (r.ImagePng is { } png) items.Add(new { type = "inputImage", imageUrl = "data:image/png;base64," + Convert.ToBase64String(png) });
        return new { contentItems = items, success = r.Ok };
    }

    internal static JsonElement Parse(string s)
    {
        try { return JsonDocument.Parse(s.Length == 0 ? "{}" : s).RootElement; }
        catch (JsonException) { return JsonDocument.Parse("null").RootElement; } // 工具会回答参数不对
    }

    // ---------- 语音模块使用 ----------

    /// <summary>直接调用接口，例如 thread/realtime/start。没有连接时抛出 IOException。</summary>
    public async Task<JsonElement> RequestAsync(string method, object? args, CancellationToken ct)
    {
        var h = await ConnectAsync(false, ct).ConfigureAwait(false);
        return h.Ready ? await _conn!.RequestAsync(method, args, ct).ConfigureAwait(false) : throw new IOException(h.Message);
    }

    /// <summary>建立一个由调用方自己管理的会话；这个会话中的工具调用交给 invoke。</summary>
    public async Task<string> OpenThreadAsync(ModelTier tier, string instructions, IReadOnlyList<ToolDef> tools, Func<ToolCall, CancellationToken, Task<ToolResult>> invoke, CancellationToken ct)
    {
        var h = await ConnectAsync(false, ct).ConfigureAwait(false);
        if (!h.Ready) throw new IOException(h.Message);
        var id = await StartThreadAsync(Model(tier).Id, instructions, tools, false, null, ct).ConfigureAwait(false);
        _attached[id] = invoke;
        return id;
    }

    public void CloseThread(string threadId)
    {
        if (_attached.TryRemove(threadId, out _)) Unsubscribe(new() { Thread = threadId, Shape = "" });
    }

    public async ValueTask DisposeAsync()
    {
        if (_conn is { } c) { _conn = null; await c.DisposeAsync().ConfigureAwait(false); }
    }

    private static JsonElement Get(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) ? v : default;
    private static string? Str(JsonElement e, string k) => Get(e, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    private static long Num(JsonElement e, string k) => Get(e, k) is { ValueKind: JsonValueKind.Number } v ? v.GetInt64() : 0;
}
