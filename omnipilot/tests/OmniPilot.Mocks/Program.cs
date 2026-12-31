using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OmniPilot.Mocks;

/// <summary>模拟 codex app-server 和 claude -p。只用于测试，不连接网络。</summary>
internal static class Program
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    /// <summary>这一份程序所在文件夹的名称。</summary>
    internal static readonly string Folder = Path.GetFileName(Path.GetDirectoryName(Environment.ProcessPath))!;
    private static readonly object OutLock = new();
    private static readonly string ScriptFile = Environment.GetEnvironmentVariable(MockScript.FileVariable) ?? "";
    private static readonly string LogFile = Environment.GetEnvironmentVariable(MockScript.LogVariable) ?? "";

    private static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        if (ScriptFile.Length == 0) { Console.Error.WriteLine("只能由测试启动"); return 2; }
        if (args is ["api", var port]) return await ApiAsync(int.Parse(port));
        if (args.Contains("app-server")) return await new CodexServer(args).RunAsync();
        if (args is ["auth", "status"]) return Status();
        if (args.Contains("-p")) return await new ClaudeProgram(args).RunAsync();
        return 2;
    }

    /// <summary>
    /// 四家模拟 API，一直运行到标准输入关闭或进程结束。按 Turns 依次回答，用完后回答“好的”。
    /// 记录每次请求的来源和所带的密钥（测试用的假密钥），不记正文。
    /// </summary>
    private static async Task<int> ApiAsync(int port)
    {
        using var api = new MockApi(port, r =>
        {
            var key = r.Headers.TryGetValue("x-api-key", out var k) ? k : r.Headers.GetValueOrDefault("Authorization", "").Replace("Bearer ", "");
            Log($"request {r.Provider} {key} {r.Body.Length}");
            return r.Provider.EndsWith("-voice", StringComparison.Ordinal) ? null : NextTurn(r.Provider);
        });
        Log("api " + port);
        Console.Out.WriteLine("ready");
        while (await Console.In.ReadLineAsync() is not null) { }
        return 0;
    }

    private static int Status()
    {
        var s = MockScript.Load(ScriptFile);
        var login = s.Login;
        Console.Out.Write(JsonSerializer.Serialize(new { loggedIn = login != "none", authMethod = login switch { "chatgpt" => "claude.ai", "apiKey" => "api_key", _ => "none" }, email = login == "none" ? null : s.Email, subscriptionType = "max" }));
        return login == "none" ? 1 : 0;
    }

    internal static MockScript Script => MockScript.Load(ScriptFile);
    /// <summary>最近一次看到的窗口。</summary>
    internal static readonly MockRefs Refs = new();

    internal static void Log(string line)
    {
        lock (OutLock)
        {
            using var f = new FileStream(LogFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            f.Write(Encoding.UTF8.GetBytes(line.ReplaceLineEndings(" ") + "\n"));
        }
    }

    internal static MockStep[] NextTurn(string text)
    {
        int n = 0;
        if (File.Exists(LogFile))
        {
            using var f = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            n = new StreamReader(f).ReadToEnd().Split('\n').Count(l => l.StartsWith("turn "));
        }
        Log("turn " + text);
        var turns = Script.Turns;
        return n < turns.Length ? turns[n] : [Step.Say("好的")];
    }

    internal static void Send(object o)
    {
        var line = JsonSerializer.Serialize(o, Json);
        lock (OutLock) { Console.Out.Write(line + "\n"); Console.Out.Flush(); }
    }

    internal static void Garbage() { lock (OutLock) { Console.Out.Write("<<<not json\n"); Console.Out.Flush(); } }
}

internal sealed class CodexServer(string[] args)
{
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _asked = new();
    private long _ids;
    /// <summary>启动时的登录。</summary>
    private readonly MockScript _login = Program.Script;
    private int _threads, _turns;
    /// <summary>可以搜索网页的会话。</summary>
    private readonly HashSet<string> _search = [];
    private CancellationTokenSource _turn = new();
    private string _turnId = "";

    public async Task<int> RunAsync()
    {
        Program.Log("pid " + Environment.ProcessId);
        Program.Log("start " + string.Join(' ', args));
        Program.Log("from " + Program.Folder);
        while (await Console.In.ReadLineAsync() is { } line)
        {
            var m = JsonDocument.Parse(line).RootElement;
            if (!m.TryGetProperty("method", out var me))
            {
                if (_asked.TryRemove(m.GetProperty("id").GetInt64(), out var t)) t.TrySetResult(m);
                continue;
            }
            var method = me.GetString()!;
            if (!m.TryGetProperty("id", out var id)) continue;
            var p = m.TryGetProperty("params", out var pa) ? pa : default;
            Program.Log("rpc " + method);
            if (Program.Script is var missing && missing.Missing.Contains(method) && (missing.MissingIn.Length == 0 || missing.MissingIn.Contains(Program.Folder))) { Program.Send(new { id, error = new { code = -32601, message = "unknown variant " + method } }); continue; }
            Handle(id, method, p);
        }
        return 0;
    }

    private static object Snapshot(MockScript s) => new
    {
        limitId = "codex", planType = "plus", rateLimitReachedType = s.Reached ? "rate_limit_reached" : null,
        primary = new { usedPercent = s.FiveUsed, windowDurationMins = 300, resetsAt = s.FiveResets > 0 ? s.FiveResets : (long?)null },
        secondary = new { usedPercent = s.WeekUsed, windowDurationMins = 10080, resetsAt = s.WeekResets > 0 ? s.WeekResets : (long?)null },
    };

    private static object Model(string id, string name, bool isDefault) => new
    {
        id, model = id, displayName = name, hidden = false, isDefault, defaultReasoningEffort = "medium", inputModalities = Program.Script.Vision ? new[] { "text", "image" } : ["text"],
        supportedReasoningEfforts = new[] { "low", "medium", "high" }.Select(e => new { reasoningEffort = e, description = e }), serviceTiers = new[] { new { id = "fast", name = "Fast", description = "" } },
    };

    private void Handle(JsonElement id, string method, JsonElement p)
    {
        void Reply(object result) => Program.Send(new { id, result });
        var s = Program.Script;
        var wrong = method switch { "thread/start" => CodexRules.ThreadStart(p), "turn/start" => CodexRules.TurnStart(p), "turn/steer" => CodexRules.Steer(p), _ => "" };
        if (wrong.Length > 0)
        {
            Program.Log("invalid " + wrong);
            Program.Send(new { id, error = new { code = -32600, message = wrong } });
            return;
        }
        switch (method)
        {
            case "initialize": Reply(new { userAgent = "mock/0.157.0", platformOs = "windows" }); break;
            case "config/read": Reply(new { config = new { mcp_servers = new { mock_plugin = new { command = "none" } } } }); break;
            case "account/read":
                Reply(new { requiresOpenaiAuth = true, account = _login.Login switch { "chatgpt" => (object)new { type = "chatgpt", email = _login.Email, planType = _login.Plan }, "apiKey" => new { type = "apiKey" }, _ => null! } });
                break;
            case "account/rateLimits/read" when s.LimitsSilent: break;
            case "account/rateLimits/read" when s.LimitsError.Length > 0: Program.Send(new { id, error = new { code = -32603, message = s.LimitsError } }); break;
            case "account/rateLimits/read": Reply(new { ordinaryUsageAllowed = !s.Reached, rateLimits = Snapshot(s), rateLimitsByLimitId = new { codex = Snapshot(s) } }); break;
            case "model/list": Reply(new { data = new[] { Model("gpt-6-luna", "Luna", false), Model("gpt-6-sol", "Sol", true) } }); break;
            case "thread/start":
                Program.Log("thread " + p.GetRawText());
                if (s.NoToolsWhen != "turn") ReportNoTools();
                bool isolated = p.TryGetProperty("isolatedDynamicTools", out var iso) && iso.ValueKind == JsonValueKind.True;
                if (isolated && s.Isolated == "refuse") { Program.Send(new { id, error = new { code = -32600, message = "managed hooks are disabled" } }); break; }
                isolated &= s.Isolated == "yes";
                var made = "th" + ++_threads;
                if (!isolated && p.GetProperty("config").GetProperty("web_search").GetString() == "live") _search.Add(made);
                if (s.Isolated == "old") Reply(new { thread = new { id = made }, model = "gpt-6-luna" });
                else Reply(new { thread = new { id = made }, model = "gpt-6-luna", isolatedDynamicTools = isolated });
                break;
            case "thread/unsubscribe": Reply(new { }); break;
            case "turn/start":
                _turn = new();
                _turnId = "tu" + ++_turns;
                Reply(new { turn = new { id = _turnId, status = "inProgress" } });
                var steps = Program.NextTurn(p.GetProperty("input").GetRawText());
                string thread = p.GetProperty("threadId").GetString()!, turn = _turnId;
                var ct = _turn.Token;
                _ = Task.Run(() => PlayAsync(thread, turn, steps, ct));
                break;
            case "turn/steer": Program.Log("steer " + p.GetProperty("input").GetRawText()); Reply(new { turnId = _turnId }); break;
            case "turn/interrupt": Program.Log("interrupt"); _turn.Cancel(); Reply(new { }); break;
            default: Program.Log("other " + p); Reply(new { }); break;
        }
    }

    private static void ReportNoTools()
    {
        const string Text = "Code Mode is unavailable because its host executable was not found";
        if (!Program.Script.NoTools.Contains(Program.Folder)) return;
        if (Program.Script.NoToolsWhen == "stderr") Console.Error.WriteLine("2026-12-30T01:02:03Z  WARN codex_core: " + Text);
        else Notify("warning", new { message = Text });
    }

    private static void Notify(string method, object args) => Program.Send(new { method, @params = args });

    private async Task<JsonElement> AskAsync(string method, object p, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _ids);
        var t = _asked[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Program.Send(new { id, method, @params = p });
        return await t.Task.WaitAsync(ct);
    }

    private async Task PlayAsync(string threadId, string turnId, MockStep[] steps, CancellationToken ct)
    {
        var calls = new List<Task>();
        int item = 0;
        void End(string status, object? error = null) => Notify("turn/completed", new { threadId, turn = new { id = turnId, status, error } });
        async Task Batch()
        {
            Notify("thread/tokenUsage/updated", new { threadId, turnId, tokenUsage = new { last = new { inputTokens = 1000, cachedInputTokens = 800, outputTokens = 50 }, total = new { inputTokens = 1000 } } });
            await Task.WhenAll(calls);
            calls.Clear();
        }
        try
        {
            Notify("turn/started", new { threadId, turn = new { id = turnId } });
            if (Program.Script.NoToolsWhen == "turn") ReportNoTools();
            foreach (var s in steps)
            {
                ct.ThrowIfCancellationRequested();
                switch (s.Kind)
                {
                    case "say":
                        var itemId = "it" + ++item;
                        foreach (var c in s.Text.Chunk(4)) Notify("item/agentMessage/delta", new { threadId, turnId, itemId, delta = new string(c) });
                        Notify("item/completed", new { threadId, turnId, item = new { type = "agentMessage", id = itemId, text = s.Text, phase = "final" } });
                        break;
                    case "call":
                        Program.Log("call " + s.Text);
                        calls.Add(CallAsync(threadId, turnId, s, ct));
                        break;
                    case "wait": await Task.Delay(s.Number, ct); break;
                    case "warning": Notify("warning", new { threadId, message = s.Text }); break;
                    case "search":
                        if (!_search.Contains(threadId)) { Program.Log("invalid web search is not available"); End("failed", new { message = "web search is not available" }); return; }
                        var found = s.Args!.Value;
                        var searchId = "ws" + ++item;
                        Notify("item/started", new { threadId, turnId, item = new { type = "webSearch", id = searchId, query = s.Text } });
                        Notify("item/completed", new { threadId, turnId, item = new { type = "webSearch", id = searchId, query = s.Text, action = new { type = "search", query = s.Text }, results = found.GetProperty("results") } });
                        if (found.GetProperty("open").GetString() is { Length: > 0 } open)
                            Notify("item/completed", new { threadId, turnId, item = new { type = "webSearch", id = "ws" + ++item, query = "", action = new { type = "openPage", url = open } } });
                        break;
                    case "end": await Batch(); break;
                    case "request":
                        var answer = await AskAsync(s.Text, s.Args!.Value, ct);
                        Program.Log($"answer {s.Text} {(answer.TryGetProperty("result", out var r) ? r.GetRawText() : "error")}");
                        break;
                    case "limits":
                        Notify("account/rateLimits/updated", new { rateLimits = new { primary = new { usedPercent = s.Number / 1000, windowDurationMins = 300 }, secondary = new { usedPercent = s.Number % 1000, windowDurationMins = 10080 } } });
                        await Task.Delay(50, ct);
                        break;
                    case "garbage": Program.Garbage(); break;
                    case "exit": Environment.Exit(3); break;
                    case "hang": await Task.Delay(Timeout.Infinite, ct); break;
                    case "fail":
                        object info = s.Number > 0 ? new Dictionary<string, object> { [s.Text] = new { httpStatusCode = s.Number } } : s.Text;
                        var error = new { message = s.Args!.Value.GetString(), codexErrorInfo = info };
                        Notify("error", new { threadId, turnId, willRetry = false, error });
                        End("failed", error);
                        return;
                }
            }
            await Batch();
            End("completed");
        }
        catch (OperationCanceledException) { End("interrupted"); }
    }

    private async Task CallAsync(string threadId, string turnId, MockStep s, CancellationToken ct)
    {
        try
        {
            s = Program.Refs.Fill(s, w => Program.Log("invalid " + w));
            var callId = Guid.NewGuid().ToString("N");
            Notify("item/started", new { threadId, turnId, item = new { type = "dynamicToolCall", id = callId, tool = s.Text, arguments = s.Args, status = "inProgress" } });
            var r = await AskAsync("item/tool/call", new { threadId, turnId, callId, @namespace = (string?)null, tool = s.Text, arguments = s.Args, supportedResultFormat = "structuredContent" }, ct);
            var result = r.GetProperty("result");
            if (CodexRules.ToolResult(result) is { Length: > 0 } wrong) { Program.Log("invalid " + wrong); return; }
            var items = result.GetProperty("contentItems");
            bool ok = result.GetProperty("success").GetBoolean();
            Notify("item/completed", new { threadId, turnId, item = new { type = "dynamicToolCall", id = callId, tool = s.Text, arguments = s.Args, status = ok ? "completed" : "failed", contentItems = items, success = ok, durationMs = 1 } });
            Program.Refs.See(items[0].GetProperty("text").GetString()!);
            Program.Log($"result {s.Text} {(items.GetArrayLength() > 1 ? "+image " : "")}{items[0].GetProperty("text").GetString()}");
        }
        catch (OperationCanceledException) { }
    }
}

internal sealed class ClaudeProgram(string[] args)
{
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private CancellationTokenSource _turn = new();
    private Task _playing = Task.CompletedTask;
    private string _url = "";
    private int _message, _rpc;

    private string Arg(string name) => args[Array.IndexOf(args, name) + 1];

    public async Task<int> RunAsync()
    {
        Program.Log("from " + Program.Folder);
        Program.Log("start " + string.Join(' ', args));
        // 真实程序会把配置中的 ${变量} 换成环境变量
        var mcp = JsonDocument.Parse(Arg("--mcp-config")).RootElement.GetProperty("mcpServers").GetProperty("omnipilot");
        _url = mcp.GetProperty("url").GetString()!;
        var auth = mcp.GetProperty("headers").GetProperty("Authorization").GetString()!.Replace("${OMNIPILOT_MCP_TOKEN}", Environment.GetEnvironmentVariable("OMNIPILOT_MCP_TOKEN"));
        _http.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(auth);
        await RpcAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { } }, default);
        var tools = await RpcAsync("tools/list", new { }, default);
        Program.Log("tools " + string.Join(',', tools.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString())));
        while (await Console.In.ReadLineAsync() is { } line)
        {
            var m = JsonDocument.Parse(line).RootElement;
            switch (m.GetProperty("type").GetString())
            {
                case "control_request": Program.Log("interrupt"); _turn.Cancel(); break;
                case "user" when m.TryGetProperty("priority", out _): Program.Log("steer " + m.GetProperty("message").GetRawText()); break;
                case "user":
                    await _playing;
                    _turn = new();
                    var steps = Program.NextTurn(m.GetProperty("message").GetProperty("content").GetRawText());
                    var ct = _turn.Token;
                    _playing = Task.Run(() => PlayAsync(steps, ct));
                    break;
            }
        }
        return 0;
    }

    private async Task<JsonElement> RpcAsync(string method, object p, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = Interlocked.Increment(ref _rpc), method, @params = p });
        using var req = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        var text = await res.Content.ReadAsStringAsync(ct);
        if (res.Content.Headers.ContentType?.MediaType == "text/event-stream") text = text.Split('\n').First(l => l.StartsWith("data:"))[5..];
        return JsonDocument.Parse(text).RootElement.GetProperty("result");
    }

    private static void Event(object e) => Program.Send(new { type = "stream_event", @event = e });

    private async Task PlayAsync(MockStep[] steps, CancellationToken ct)
    {
        var calls = new List<Task>();
        bool open = false;
        string id = "";
        void Open()
        {
            if (open) return;
            open = true;
            id = "msg" + ++_message;
            Event(new { type = "message_start", message = new { id } });
        }
        void Result(bool error, string text) => Program.Send(new
        { type = "result", subtype = error ? "error_during_execution" : "success", is_error = error, result = text, queued_turn_count = 0, usage = new { input_tokens = 100, cache_read_input_tokens = 800, cache_creation_input_tokens = 100, output_tokens = 50 } });
        try
        {
            Program.Send(new { type = "system", subtype = "init", apiKeySource = "none", mcp_servers = new[] { new { name = "omnipilot", status = "connected" } } });
            foreach (var s in steps)
            {
                ct.ThrowIfCancellationRequested();
                switch (s.Kind)
                {
                    case "say":
                        Open();
                        foreach (var c in s.Text.Chunk(4)) Event(new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = new string(c) } });
                        Program.Send(new { type = "assistant", message = new { id, content = new[] { new { type = "text", text = s.Text } } } });
                        break;
                    case "call":
                        Open();
                        var use = "toolu_" + Guid.NewGuid().ToString("N");
                        Event(new { type = "content_block_start", index = 1, content_block = new { type = "tool_use", id = use, name = "mcp__omnipilot__" + s.Text } });
                        Program.Log("call " + s.Text);
                        calls.Add(CallAsync(s, use, ct));
                        break;
                    case "wait": await Task.Delay(s.Number, ct); break;
                    case "end": await Task.WhenAll(calls); calls.Clear(); open = false; break;
                    case "limits":
                        Program.Send(new { type = "rate_limit_event", rate_limit_info = new { status = "allowed", unifiedWindows = new { five_hour = new { utilization = s.Number / 1000 / 100.0 }, seven_day = new { utilization = s.Number % 1000 / 100.0 } } } });
                        await Task.Delay(50, ct);
                        break;
                    case "garbage": Program.Garbage(); break;
                    case "exit": Environment.Exit(3); break;
                    case "hang": await Task.Delay(Timeout.Infinite, ct); break;
                    case "fail":
                        var text = s.Args!.Value.GetString()!;
                        // number 为重置时间（unix 秒）时，先发出额度用完的事件
                        if (s.Number > 0) Program.Send(new { type = "rate_limit_event", rate_limit_info = new { status = "rejected", rateLimitType = "five_hour", resetsAt = s.Number, utilization = 1 } });
                        Program.Send(new { type = "assistant", error = s.Text, message = new { id = "err", content = new[] { new { type = "text", text } } } });
                        Result(true, text);
                        return;
                }
            }
            await Task.WhenAll(calls);
            Result(false, "");
        }
        catch (OperationCanceledException) { Result(true, "interrupted"); }
    }

    private async Task CallAsync(MockStep s, string use, CancellationToken ct)
    {
        try
        {
            s = Program.Refs.Fill(s, w => Program.Log("invalid " + w));
            if (s.Number > 0) await Task.Delay(s.Number, ct);
            var p = new JsonObject { ["name"] = s.Text, ["arguments"] = JsonNode.Parse(s.Args!.Value.GetRawText()), ["_meta"] = new JsonObject { ["claudecode/toolUseId"] = use } };
            var r = await RpcAsync("tools/call", p, ct);
            var c = r.GetProperty("content");
            Program.Refs.See(c[0].GetProperty("text").GetString()!);
            Program.Log($"result {s.Text} {(c.GetArrayLength() > 1 ? "+image " : "")}{c[0].GetProperty("text").GetString()}");
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException) { }
    }
}
