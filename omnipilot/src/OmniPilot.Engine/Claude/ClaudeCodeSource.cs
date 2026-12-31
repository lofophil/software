using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Codex;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Engine.Claude;

/// <summary>
/// 本机官方 Claude Code（claude -p，流式 JSON）。关闭它自己的全部工具，只提供 OmniPilot 的工具；
/// 不读取它的登录文件，不修改用户的设置。只接受 claude.ai 订阅登录，避免按 API 收费。
/// </summary>
public sealed partial class ClaudeCodeSource(ISettings settings, ITextCatalog text, string workDir, Func<IReadOnlyList<string>> locate, TimeProvider time,
    IReadOnlyDictionary<string, string?>? env = null) : ISubscriptionSource
{
    private const int MaxSessions = 3;
    private const string Prefix = "mcp__omnipilot__";
    private static readonly TimeSpan MissingCall = TimeSpan.FromSeconds(15);

    private sealed class Session
    {
        public required Process Process;
        public required ToolServer.Endpoint Endpoint;
        public required string Shape;
        public readonly SemaphoreSlim Write = new(1, 1);
        /// <summary>调用编号对应的消息；Order 为模型给出的顺序，Queued 为已经开始排队的调用。</summary>
        public readonly ConcurrentDictionary<string, string> Calls = new();
        public readonly ConcurrentQueue<string> Order = new();
        public readonly ConcurrentDictionary<string, byte> Queued = new();
        public Channel<JsonElement>? Lines;
        public Func<ToolCall, CancellationToken, Task<ToolResult>>? Invoke;
        public CancellationToken Ct;
        public string Message = "";
        public long Used;
        public bool Closed;
        /// <summary>用户换了程序位置：正在进行的回复做完，之后不再使用。</summary>
        public volatile bool Stale;
        public Task Ending = Task.CompletedTask;
    }

    private readonly SemaphoreSlim _start = new(1, 1);
    private readonly ConcurrentDictionary<string, Session> _sessions = new();
    private readonly Dictionary<string, LimitWindow> _limits = [];
    private readonly Lazy<ToolServer> _server = new(() => new ToolServer());
    private SourceHealth? _health;
    public string Program => _health?.Program ?? "";
    private string? _exe;
    private string _account = "";
    private long _uses;

    public string Id => SourceIds.ClaudeCode;
    public bool CanSearch => true;
    public event Action? LimitsChanged;
    public IReadOnlyList<LimitWindow> Limits { get { lock (_limits) return [.. _limits.Values]; } }

    private Dictionary<string, string?> Environment(string? token)
    {
        var e = new Dictionary<string, string?>
        {
            // 这些变量会让它改用按量收费的接口或别的地址
            ["ANTHROPIC_API_KEY"] = null, ["ANTHROPIC_AUTH_TOKEN"] = null, ["ANTHROPIC_BASE_URL"] = null, ["CLAUDE_CODE_USE_BEDROCK"] = null,
            ["CLAUDE_CODE_USE_VERTEX"] = null, ["CLAUDE_CODE_USE_FOUNDRY"] = null, ["CLAUDECODE"] = null, ["CLAUDE_CODE_ENTRYPOINT"] = null,
            ["ENABLE_TOOL_SEARCH"] = "false", ["CLAUDE_CODE_DISABLE_BACKGROUND_TASKS"] = "1", ["CLAUDE_CODE_MCP_AUTO_BACKGROUND_MS"] = "0",
            ["CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT"] = "0", ["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1", ["CLAUDE_CODE_DISABLE_CLAUDE_MDS"] = "1",
            ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1",
        };
        if (token is not null) e["OMNIPILOT_MCP_TOKEN"] = token;
        foreach (var (k, v) in env ?? new Dictionary<string, string?>()) e[k] = v;
        return e;
    }

    // ---------- 登录状态 ----------

    /// <summary>claude auth status 只报告登录方式，不发送模型请求。</summary>
    public async Task<SourceHealth> CheckAsync(CancellationToken ct)
    {
        SourceHealth? reason = null;
        var used = _exe;
        foreach (var exe in locate())
        {
            var h = (await CheckAsync(exe, ct).ConfigureAwait(false)) with { Program = ProgramLocator.Short(exe) };
            // 这一个程序不能用时换下一个；登录是共用的，不用换
            if (h.Problem is FailKind.Incompatible or FailKind.Crashed) { reason ??= h; continue; }
            _exe = exe;
            bool other = h.AccountKey.Length > 0 && _account.Length > 0 && h.AccountKey != _account;
            if (h.AccountKey.Length > 0) _account = h.AccountKey;
            if (other) lock (_limits) _limits.Clear(); // 是另一个账号的额度
            if (other || used is not null && !used.Equals(exe, StringComparison.OrdinalIgnoreCase)) Retire();
            if (other) h = h with { Limits = Limits };
            return _health = h.Ready && _sessions.Values.Any(s => s.Stale) ? h with { Note = text["engine.program.later"] } : h;
        }
        return _health = reason ?? SourceHealth.Bad(FailKind.NotFound, text["engine.claude.not_found"]);
    }

    /// <summary>设置中换了程序位置，下一次使用时重新查找。</summary>
    public void Moved()
    {
        _health = null;
        Retire();
    }

    private void Retire()
    {
        foreach (var (k, s) in _sessions) if (s.Lines is null) CloseSession(k); else s.Stale = true;
    }

    private async Task<SourceHealth> CheckAsync(string exe, CancellationToken ct)
    {
        Process? p = null;
        try
        {
            Directory.CreateDirectory(workDir);
            p = ChildProcess.Start(exe, ["auth", "status"], workDir, Environment(null));
            p.StandardInput.Close();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            _ = p.StandardError.ReadToEndAsync(limit.Token);
            var output = await p.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            JsonElement s;
            try { s = JsonDocument.Parse(output).RootElement; }
            catch (JsonException) { return SourceHealth.Bad(FailKind.Incompatible, text["engine.claude.incompatible"]); }
            return Str(s, "authMethod") switch
            {
                "claude.ai" or "oauth_token" => new SourceHealth(true, null, "") { Plan = Str(s, "subscriptionType") ?? "", Models = [.. Known], Limits = Limits }.WithAccount(Str(s, "email")),
                "none" or null => SourceHealth.Bad(FailKind.LoginExpired, text["engine.claude.login"]),
                _ => SourceHealth.Bad(FailKind.LoginExpired, text["engine.claude.not_subscription"]),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return SourceHealth.Bad(FailKind.Crashed, text["engine.claude.no_answer"]); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            CoreLog.Error("Claude Code 不能启动", e);
            return SourceHealth.Bad(FailKind.Crashed, text["engine.claude.exited"]);
        }
        finally { if (p is not null) { ChildProcess.Kill(p); p.Dispose(); } }
    }

    private static readonly ModelInfo[] Known = [.. new[] { "haiku", "sonnet", "opus" }.Select(m => new ModelInfo(m, m, true, ["low", "medium", "high"], null, m == "sonnet"))];

    /// <summary>没有单独读取额度的接口：到重置时间后视为恢复，下一次回复会给出新的额度。</summary>
    public Task<bool> HasRecoveredAsync(double reserve, DateTimeOffset? resetsAt, CancellationToken ct)
    {
        bool ok;
        lock (_limits)
        {
            var now = time.GetUtcNow();
            foreach (var l in _limits.Values.Where(l => l.ResetsAt <= now).ToList()) _limits[l.Kind] = l with { RemainingPercent = 100, ResetsAt = null };
            ok = (resetsAt is null || resetsAt <= now) && _limits.Values.All(l => l.RemainingPercent > reserve);
        }
        LimitsChanged?.Invoke();
        return Task.FromResult(ok);
    }

    /// <summary>登录检查不返回额度，手里的数字是上一次回复时的，不能用来判断已经恢复。</summary>
    public bool? HasRoom(double reserve) => null;

    // ---------- 会话 ----------

    private string Model(ModelTier t) => settings.Get(t == ModelTier.Fast ? EngineKeys.ClaudeFast : EngineKeys.ClaudeStrong, "") is { Length: > 0 } m ? m : t == ModelTier.Fast ? "haiku" : "opus";

    private string Shape(ModelRequest r) => string.Join('\n', r.Tools.Select(t => t.Name + t.Desc + t.Schema.GetRawText())) + r.Instructions + r.WebSearch + Model(r.Tier) + EngineKeys.EffortFor(settings, r.Tier);

    private IEnumerable<string> Arguments(ModelRequest r, string url)
    {
        var mcp = JsonSerializer.Serialize(new { mcpServers = new { omnipilot = new { type = "http", url, headers = new { Authorization = "Bearer ${OMNIPILOT_MCP_TOKEN}" }, timeout = 3600000 } } }, CodexConnection.Json);
        return
        [
            "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
            "--model", Model(r.Tier), "--effort", EngineKeys.EffortFor(settings, r.Tier), "--system-prompt", r.Instructions,
            "--tools", r.WebSearch ? "WebSearch" : "", "--strict-mcp-config", "--mcp-config", mcp,
            "--allowedTools", r.WebSearch ? "mcp__omnipilot__*,WebSearch" : "mcp__omnipilot__*",
            "--permission-mode", "dontAsk", "--setting-sources=", "--no-session-persistence", "--disable-slash-commands", "--no-chrome",
        ];
    }

    private Session Open(ModelRequest r, string exe)
    {
        Session? s = null;
        var ep = new ToolServer.Endpoint { Tools = r.Tools, Call = (name, args, use) => OnToolCall(s, name, args, use) };
        var url = _server.Value.Add(ep);
        Directory.CreateDirectory(workDir);
        try { s = new() { Process = ChildProcess.Start(exe, Arguments(r, url), workDir, Environment(ep.Token)), Endpoint = ep, Shape = Shape(r) }; }
        catch { _server.Value.Remove(ep); throw; }
        _ = Task.Run(() => ReadAsync(s));
        _ = Task.Run(async () => { while (await s.Process.StandardError.ReadLineAsync().ConfigureAwait(false) is not null) { } });
        return s;
    }

    private async Task<Session> SessionAsync(ModelRequest r, string key, CancellationToken ct)
    {
        await _start.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var shape = Shape(r);
            if (_sessions.TryGetValue(key, out var s) && s.Shape == shape && s is { Closed: false, Stale: false }) { s.Used = ++_uses; return s; }
            if (s is not null) CloseSession(key);
            var warm = "warm:" + r.Tier;
            if (key != warm && _sessions.TryRemove(warm, out var w))
            {
                if (w.Shape == shape && w is { Closed: false, Stale: false }) s = w; else { Close(w); s = null; }
            }
            else s = null;
            s ??= Open(r, _exe ?? throw new FileNotFoundException());
            s.Used = ++_uses;
            _sessions[key] = s;
            foreach (var k in _sessions.Where(p => p.Value.Lines is null && p.Key != key && !p.Key.StartsWith("warm:")).OrderByDescending(p => p.Value.Used).Skip(MaxSessions - 1).Select(p => p.Key).ToList()) CloseSession(k);
            return s;
        }
        finally { _start.Release(); }
    }

    public async Task PrepareAsync(ModelRequest r, CancellationToken ct)
    {
        if (!(_health ?? await CheckAsync(ct).ConfigureAwait(false)).Ready) return;
        try { await SessionAsync(r, "warm:" + r.Tier, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { CoreLog.Warn("预建 Claude Code 会话失败：" + e.Message); }
    }

    public bool HasSession(string session) => _sessions.TryGetValue(session, out var s) && s is { Closed: false, Stale: false };
    public void CloseSession(string session) { if (_sessions.TryRemove(session, out var s)) Close(s); }

    private void Close(Session s)
    {
        s.Closed = true;
        _server.Value.Remove(s.Endpoint);
        ChildProcess.Kill(s.Process);
    }

    private static async Task ReadAsync(Session s)
    {
        try
        {
            while (await s.Process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0) continue;
                JsonElement m;
                try { m = JsonDocument.Parse(line).RootElement; }
                catch (JsonException) { CoreLog.Warn("Claude Code 返回了无法解析的内容"); m = JsonDocument.Parse("""{"type":"garbled"}""").RootElement; }
                // 工具调用走另一个连接，先记下每次调用属于哪条消息
                if (Str(m, "type") == "stream_event")
                {
                    var e = Get(m, "event");
                    if (Str(e, "type") == "message_start") s.Message = Str(Get(e, "message"), "id") ?? s.Message + "+";
                    if (Str(e, "type") == "content_block_start" && Get(e, "content_block") is var b && Str(b, "type") == "tool_use" && Str(b, "id") is { } id)
                    {
                        // 它自己的工具（例如搜索）不会发到这里，不能等
                        if (Str(b, "name")?.StartsWith(Prefix, StringComparison.Ordinal) == true) s.Order.Enqueue(id);
                        s.Calls[id] = s.Message;
                    }
                }
                // 已经有结果的调用不用再等，例如被 Claude Code 自己拒绝的
                if (Str(m, "type") == "user" && Get(Get(m, "message"), "content") is { ValueKind: JsonValueKind.Array } results)
                    foreach (var r in results.EnumerateArray()) if (Str(r, "type") == "tool_result" && Str(r, "tool_use_id") is { } done) s.Queued[done] = 0;
                s.Lines?.Writer.TryWrite(m);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { CoreLog.Info("Claude Code 连接结束：" + e.Message); }
        s.Closed = true;
        s.Lines?.Writer.TryComplete();
    }

    private static async Task SendAsync(Session s, object message, CancellationToken ct)
    {
        await s.Write.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await s.Process.StandardInput.WriteAsync((JsonSerializer.Serialize(message, CodexConnection.Json) + "\n").AsMemory(), CancellationToken.None).ConfigureAwait(false);
            await s.Process.StandardInput.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { throw new IOException("Claude Code 已退出", e); }
        finally { s.Write.Release(); }
    }

    private static object UserMessage(UserInput i)
    {
        var content = new List<object>();
        content.AddRange(i.Images.Select(p => (object)new { type = "image", source = new { type = "base64", media_type = "image/png", data = Convert.ToBase64String(p) } }));
        if (i.Text.Length > 0) content.Add(new { type = "text", text = i.Text });
        return new { role = "user", content };
    }

    private async Task<ToolResult> OnToolCall(Session? s, string name, JsonElement args, string? use)
    {
        if (s?.Invoke is not { } invoke) return ToolResult.Fail(ResultCode.Stopped, "已停止");
        var ct = s.Ct;
        string? message = null;
        // 工具请求和流是两个连接，到达的先后不固定
        var sw = Stopwatch.StartNew();
        while (use is not null && !s.Calls.TryGetValue(use, out message) && sw.ElapsedMilliseconds < 5000 && !ct.IsCancellationRequested) await Task.Delay(20).ConfigureAwait(false);
        if (use is not null && message is null) CoreLog.Warn("Claude Code 的工具请求没有对应的消息");
        // 每次调用是单独的 HTTP 请求，后面的可能先到：按模型给出的顺序排队。前面的一直没有送到时不能先做后面的
        var before = message is null ? [] : s.Order.TakeWhile(x => x != use).ToList();
        for (sw.Restart(); before.Any(x => !s.Queued.ContainsKey(x)); await Task.Delay(20).ConfigureAwait(false))
            if (ct.IsCancellationRequested || sw.Elapsed > MissingCall) return ToolResult.Fail(ResultCode.Stopped, "前面的操作没有送到，这个没有执行。先重新 observe 再决定");
        var work = invoke(new(name, args, message ?? s.Message), ct);
        if (use is not null) s.Queued[use] = 0;
        return await work.ConfigureAwait(false);
    }

    // ---------- 一次回复 ----------

    public async IAsyncEnumerable<ModelEvent> RunAsync(ModelRequest r, [EnumeratorCancellation] CancellationToken ct)
    {
        // 桌面版更新后，原来版本的文件夹会消失，要重新查找
        var health = _health is { Ready: true } && File.Exists(_exe) ? _health : await CheckAsync(ct).ConfigureAwait(false);
        if (!health.Ready) { yield return new TurnFailed(health.Problem ?? FailKind.ServerError, health.Message); yield break; }
        Session? s = null;
        var lines = Channel.CreateUnbounded<JsonElement>();
        TurnFailed? failed = null;
        try
        {
            // 上一轮被打断后还没有收尾时先等它，否则会把旧的结果当成这一轮的
            if (_sessions.TryGetValue(r.Session, out var old)) await old.Ending.WaitAsync(ct).ConfigureAwait(false);
            s = await SessionAsync(r, r.Session, ct).ConfigureAwait(false);
            (s.Lines, s.Invoke, s.Ct) = (lines, r.Invoke, ct);
            s.Calls.Clear();
            s.Order.Clear();
            s.Queued.Clear();
            if (s.Closed) lines.Writer.TryComplete();
            await SendAsync(s, new { type = "user", message = UserMessage(r.Input), parent_tool_use_id = (string?)null }, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { failed = new(FailKind.Crashed, text["engine.claude.exited"]); }
        if (failed is not null) { if (s is not null) CloseSession(r.Session); yield return failed; yield break; }

        bool ended = false;
        var state = new Turn();
        try
        {
            await foreach (var m in lines.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                foreach (var e in Read(state, m))
                {
                    ended = e is TurnCompleted or TurnFailed;
                    if (e is TurnFailed { Kind: FailKind.LoginExpired or FailKind.Incompatible }) { _health = null; CloseSession(r.Session); }
                    yield return e;
                    if (ended) yield break;
                }
            ended = true;
            CloseSession(r.Session);
            yield return new TurnFailed(FailKind.Crashed, text["engine.claude.exited"]);
        }
        finally
        {
            s!.Invoke = null;
            if (ended) s.Lines = null; else s.Ending = InterruptAsync(s, r.Session, lines);
        }
    }

    /// <summary>请对方停下；3 秒内没有结束这一轮就关闭这个进程，下次用新的会话。</summary>
    private async Task InterruptAsync(Session s, string key, Channel<JsonElement> lines)
    {
        bool ok = false;
        try
        {
            using var limit = new CancellationTokenSource(3000);
            await SendAsync(s, new { type = "control_request", request_id = Guid.NewGuid().ToString("N"), request = new { subtype = "interrupt" } }, limit.Token).ConfigureAwait(false);
            await foreach (var m in lines.Reader.ReadAllAsync(limit.Token).ConfigureAwait(false))
                if (Str(m, "type") == "result") { ok = true; break; }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException) { }
        if (ReferenceEquals(s.Lines, lines)) s.Lines = null;
        if (!ok && _sessions.TryGetValue(key, out var now) && ReferenceEquals(now, s)) CloseSession(key);
        else if (!ok) Close(s);
    }

    public async Task<bool> SteerAsync(string session, UserInput more, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(session, out var s) || s.Invoke is null || s.Closed) return false;
        try
        {
            await SendAsync(s, new { type = "user", message = UserMessage(more), parent_tool_use_id = (string?)null, priority = "next" }, ct).ConfigureAwait(false);
            return true;
        }
        catch (IOException) { return false; }
    }

    private sealed class Turn { public TurnFailed? Error; public bool Rejected; public DateTimeOffset? ResetsAt; public string Message = ""; public readonly HashSet<string> Streamed = []; }

    [GeneratedRegex(@"(usage|session|weekly|5-hour|opus|sonnet) limit|limit reached|out of (extra )?usage", RegexOptions.IgnoreCase)] private static partial Regex UsageLimit();

    private IEnumerable<ModelEvent> Read(Turn t, JsonElement m)
    {
        switch (Str(m, "type"))
        {
            case "garbled": yield return new TurnFailed(FailKind.ServerError, text["engine.garbled"]); break;
            // 子进程读到了别处的密钥：会另外收费，立即停下
            case "system" when Str(m, "subtype") == "init" && Str(m, "apiKeySource") is { } key and not "none" and not "oauth":
                CoreLog.Warn("Claude Code 没有使用订阅登录：" + key);
                yield return new TurnFailed(FailKind.LoginExpired, text["engine.claude.not_subscription"]);
                break;
            case "system" when Str(m, "subtype") == "init" && Get(m, "mcp_servers") is { ValueKind: JsonValueKind.Array } servers
                && !servers.EnumerateArray().Any(x => Str(x, "name") == "omnipilot" && Str(x, "status") is "connected" or "pending"):
                yield return new TurnFailed(FailKind.Incompatible, text["engine.claude.incompatible"]);
                break;
            case "stream_event":
                var e = Get(m, "event");
                if (Str(e, "type") == "message_start") t.Message = Str(Get(e, "message"), "id") ?? "";
                if (Str(e, "type") == "content_block_delta" && Str(Get(e, "delta"), "text") is { Length: > 0 } s) { t.Streamed.Add(t.Message); yield return new TextDelta(t.Message, s); }
                break;
            case "assistant":
                var msg = Get(m, "message");
                if (Str(m, "error") is { } error) { t.Error = Failure(t, error, Texts(msg)); break; }
                var id = Str(msg, "id") ?? "";
                if (!t.Streamed.Contains(id) && Texts(msg) is { Length: > 0 } full) yield return new TextDelta(id, full);
                break;
            case "rate_limit_event": ReadLimits(t, Get(m, "rate_limit_info")); break;
            case "result":
                var u = Get(m, "usage");
                yield return new UsageReported("", Num(u, "input_tokens") + Num(u, "cache_read_input_tokens") + Num(u, "cache_creation_input_tokens"), Num(u, "cache_read_input_tokens"), Num(u, "output_tokens"), 0, false);
                if (t.Error is null && Get(m, "is_error").ValueKind != JsonValueKind.True)
                {
                    if (Num(m, "queued_turn_count") == 0) yield return new TurnCompleted(); // 还有补充要求在排队时继续等
                }
                else yield return t.Error ?? Failure(t, "unknown", Str(m, "result") ?? "");
                break;
        }
    }

    private static string Texts(JsonElement msg) => Get(msg, "content") is { ValueKind: JsonValueKind.Array } c
        ? string.Concat(c.EnumerateArray().Where(b => Str(b, "type") == "text").Select(b => Str(b, "text"))) : "";

    private TurnFailed Failure(Turn t, string error, string message)
    {
        var kind = error switch
        {
            "authentication_failed" or "oauth_org_not_allowed" or "account_on_hold" or "billing_error" => FailKind.LoginExpired,
            _ when t.Rejected || error is "rate_limit" or "unknown" && UsageLimit().IsMatch(message) => FailKind.QuotaExhausted,
            "rate_limit" or "overloaded" => FailKind.RateLimited,
            "invalid_request" when message.Contains("too long", StringComparison.OrdinalIgnoreCase) => FailKind.ContextTooLong,
            "invalid_request" or "model_not_found" or "max_output_tokens" => FailKind.BadRequest,
            _ => FailKind.ServerError,
        };
        var shown = Redactor.Clean(message.Length > 0 ? message : error);
        if (kind == FailKind.LoginExpired)
        {
            // 给用户看怎样处理，对方的原文只写进日志
            CoreLog.Warn($"Claude Code 账号不能使用：{error} {shown}");
            shown = text[error == "authentication_failed" ? "engine.claude.login" : "engine.claude.account"];
        }
        return new(kind, shown, kind == FailKind.QuotaExhausted ? t.ResetsAt : null);
    }

    private void ReadLimits(Turn t, JsonElement info)
    {
        DateTimeOffset? At(JsonElement e) => Get(e, "resetsAt") is { ValueKind: JsonValueKind.Number } n ? DateTimeOffset.FromUnixTimeSeconds((long)n.GetDouble()) : null;
        void Put(string kind, JsonElement w, double? utilization)
        {
            if (utilization is { } u) _limits[kind] = new(kind, Math.Clamp(100 - u * 100, 0, 100), At(w) ?? _limits.GetValueOrDefault(kind)?.ResetsAt);
        }
        static double? Used(JsonElement e) => Get(e, "utilization") is { ValueKind: JsonValueKind.Number } n ? n.GetDouble() : null;
        bool rejected = Str(info, "status") == "rejected";
        lock (_limits)
        {
            var windows = Get(info, "unifiedWindows");
            Put("5h", Get(windows, "five_hour"), Used(Get(windows, "five_hour")));
            Put("week", Get(windows, "seven_day"), Used(Get(windows, "seven_day")));
            var kind = Str(info, "rateLimitType") switch { "five_hour" => "5h", "seven_day" => "week", _ => null };
            if (kind is not null) Put(kind, info, rejected ? 1 : Used(info));
        }
        if (rejected) (t.Rejected, t.ResetsAt) = (true, At(info));
        LimitsChanged?.Invoke();
    }

    public ValueTask DisposeAsync()
    {
        foreach (var k in _sessions.Keys) CloseSession(k);
        if (_server.IsValueCreated) _server.Value.Dispose();
        return ValueTask.CompletedTask;
    }

    private static JsonElement Get(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) ? v : default;
    private static string? Str(JsonElement e, string k) => Get(e, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    private static long Num(JsonElement e, string k) => Get(e, k) is { ValueKind: JsonValueKind.Number } v ? v.GetInt64() : 0;
}
