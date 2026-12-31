using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Codex;
using OmniPilot.Engine.Secrets;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Assist.Voice;

/// <summary>
/// 语音服务发来的消息。Kind：user_delta、user_done、reply_delta、reply_done、delegate（Text 为对方听到的话，可能为空）、seconds、error、closed。
/// </summary>
internal sealed record LinkEvent(string Kind, string Text = "", string Id = "", double Seconds = 0);

/// <summary>不能使用语音的原因，Message 直接显示给用户。</summary>
/// <param name="passing">断网、超时等会自己恢复的情况：过一段时间或下次打开对话时再连接一次。</param>
internal sealed partial class VoiceUnavailableException(string message, bool passing = false) : Exception(message)
{
    [System.Text.RegularExpressions.GeneratedRegex(@"network|offline|timed? ?out|unreachable|connection (refused|reset|closed|failed|error)|error sending request|failed to connect|could not connect|dns|temporarily|\b50[234]\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Network();
    public bool Passing { get; } = passing;
    /// <summary>对方给出的原因是不是网络问题。</summary>
    public static bool IsNetwork(string why) => Network().IsMatch(why);
}

/// <summary>
/// 一次实时语音连接。对方只负责听和说；它没有任何操作工具，要做的事由 VoiceController 交给引擎。
/// </summary>
internal interface IVoiceLink : IAsyncDisposable
{
    string Source { get; }
    event Action<LinkEvent>? Received;
    /// <summary>用页面的 SDP 建立连接，返回对方的 SDP。失败时抛出 VoiceUnavailableException。</summary>
    Task<string> StartAsync(string offer, CancellationToken ct);
    /// <summary>页面数据通道收到的消息。</summary>
    void OnPageEvent(string json);
    /// <summary>让对方说出任务结果。delegation 是它请求帮助时的编号。</summary>
    Task SayAsync(string text, string? delegation, CancellationToken ct);
}

internal static class VoicePrompt
{
    /// <param name="names">用户给软件起的名字，写明以后转写时不容易写成别的字。</param>
    public static string For(string language, IReadOnlyList<string> names) => $"""
        你是 OmniPilot 的语音，用户的 Windows 电脑助手。默认用{(language == "en" ? "英文" : "中文")}，用户用另一种语言时跟随。说话简短，一两句即可。
        {(names.Count > 0 ? $"用户可能叫你{string.Join("、", names.Select(n => $"“{n}”"))}，这是在叫你，不是别人的名字；转交时去掉名字。" : "")}
        你自己不能操作电脑、看屏幕或上网。用户要求操作电脑、看屏幕、查资料、翻译长文或解题时，转交给后台（delegate），不要自己说已经做了；后台会告诉你结果，你再用一句话转告，不要添加没有的内容。
        周围的人聊天、电视声音、讲述以前的事、说明不想做某事，都不是对你说的：保持安静，不回应，也不转交。
        用户开口时立即停下来听。确认卡由软件处理，不要替用户说“确认”。
        """;
}

/// <summary>Codex 订阅语音。接口是实验性的，按 app-server 的 thread/realtime/* 定义编写。</summary>
internal sealed class CodexVoiceLink(CodexSource codex, ITextCatalog text, TimeProvider time, IReadOnlyList<string>? names = null) : IVoiceLink
{
    private readonly TaskCompletionSource<string> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string _thread = "";
    private int _disposed;

    public string Source => SourceIds.Codex;
    public event Action<LinkEvent>? Received;

    public async Task<string> StartAsync(string offer, CancellationToken ct)
    {
        try
        {
            // 没有工具：即使对方自己开始处理，也不能操作电脑
            _thread = await codex.OpenThreadAsync(ModelTier.Fast, VoicePrompt.For(text.Language, names ?? []), [], (_, _) => Task.FromResult(ToolResult.Fail(ResultCode.UnknownTool, "没有这个工具")), ct).ConfigureAwait(false);
            codex.Notified += OnNotified;
            await codex.RequestAsync("thread/realtime/start", new
            {
                threadId = _thread, transport = new { type = "webrtc", sdp = offer }, outputModality = "audio", version = "v3", prompt = VoicePrompt.For(text.Language, names ?? []),
                clientManagedHandoffs = true, delegationAckFiller = false, includeStartupContext = false,
            }, ct).ConfigureAwait(false);
            return await _answer.Task.WaitAsync(TimeSpan.FromSeconds(20), time, ct).ConfigureAwait(false);
        }
        catch (CodexRpcException e)
        {
            CoreLog.Warn("订阅语音被拒绝：" + e.Message);
            throw new VoiceUnavailableException(e.Unsupported ? text["assist.voice.fail.old"] : text.Format("assist.voice.fail.refused", Redactor.Clean(e.Message)), !e.Unsupported && VoiceUnavailableException.IsNetwork(e.Message));
        }
        catch (IOException e) { throw new VoiceUnavailableException(e.Message.Length > 0 ? Redactor.Clean(e.Message) : text["assist.voice.fail.codex"], true); }
        catch (TimeoutException) { throw new VoiceUnavailableException(text["assist.voice.fail.timeout"], true); }
    }

    private static string S(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private void OnNotified(string method, JsonElement p)
    {
        if (S(p, "threadId") != _thread || _thread.Length == 0) return;
        switch (method)
        {
            case "thread/realtime/sdp": _answer.TrySetResult(S(p, "sdp")); break;
            case "thread/realtime/transcript/delta": Received?.Invoke(new(S(p, "role") == "user" ? "user_delta" : "reply_delta", S(p, "delta"))); break;
            case "thread/realtime/transcript/done": Received?.Invoke(new(S(p, "role") == "user" ? "user_done" : "reply_done", S(p, "text"))); break;
            case "thread/realtime/itemAdded" when p.TryGetProperty("item", out var item) && S(item, "type") == "handoff_request":
                Received?.Invoke(new("delegate", S(item, "input_transcript"), S(item, "handoff_id")));
                break;
            // 对方会自己开始一轮回复；要做的事由引擎处理，立即停掉它，避免重复消耗额度
            case "turn/started" when p.TryGetProperty("turn", out var turn) && S(turn, "id") is { Length: > 0 } id: _ = Quiet("turn/interrupt", new { threadId = _thread, turnId = id }); break;
            case "thread/realtime/error":
                var why = Redactor.Clean(S(p, "message"));
                if (!_answer.TrySetException(new VoiceUnavailableException(text.Format("assist.voice.fail.refused", why), VoiceUnavailableException.IsNetwork(why)))) Received?.Invoke(new("error", why));
                break;
            case "thread/realtime/closed":
                if (!_answer.TrySetException(new VoiceUnavailableException(text.Format("assist.voice.fail.refused", S(p, "reason")), VoiceUnavailableException.IsNetwork(S(p, "reason"))))) Received?.Invoke(new("closed", S(p, "reason")));
                break;
        }
    }

    private async Task Quiet(string method, object args)
    {
        try { await codex.RequestAsync(method, args, new CancellationTokenSource(5000).Token).ConfigureAwait(false); }
        catch (Exception e) when (e is CodexRpcException or IOException or OperationCanceledException) { CoreLog.Info($"{method}：{e.Message}"); }
    }

    public void OnPageEvent(string json) { } // Codex 的消息从 app-server 来

    public Task SayAsync(string s, string? delegation, CancellationToken ct) => Quiet("thread/realtime/appendSpeech", new { threadId = _thread, text = s });

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        codex.Notified -= OnNotified;
        _answer.TrySetCanceled();
        if (_thread.Length == 0) return;
        await Quiet("thread/realtime/stop", new { threadId = _thread }).ConfigureAwait(false);
        codex.CloseThread(_thread);
    }
}

/// <summary>OpenAI API 语音。密钥只在这里加到请求头，不交给页面。</summary>
internal sealed class ApiVoiceLink(HttpClient http, Uri api, IKeyVault vault, ITextCatalog text, Action<string> toPage, IReadOnlyList<string>? names = null) : IVoiceLink
{
    public const string Model = "gpt-live-1.2";
    /// <summary>价格核对日期 2026-12-30：每分钟 0.05 美元，按秒计，一次最少 15 秒。</summary>
    public const double UsdPerSecond = 0.05 / 60, MinSeconds = 15;

    private int _ids;

    public string Source => SourceIds.OpenAi;
    public event Action<LinkEvent>? Received;

    public async Task<string> StartAsync(string offer, CancellationToken ct)
    {
        if (vault.Read("openai") is not { Length: > 0 } key) throw new VoiceUnavailableException(text["assist.voice.fail.no_key"]);
        using var q = new HttpRequestMessage(HttpMethod.Post, new Uri(api, "v1/live/sessions"))
        {
            Content = JsonContent.Create(new
            {
                session = new { model = Model, instructions = VoicePrompt.For(text.Language, names ?? []), delegation = new { type = "client" }, idle_timeout_s = 45 },
                transport = new { type = "webrtc", sdp = offer },
            }),
        };
        q.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            using var r = await http.SendAsync(q, limit.Token).ConfigureAwait(false);
            var body = await r.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            if (r.IsSuccessStatusCode && JsonDocument.Parse(body).RootElement.GetProperty("transport").GetProperty("sdp").GetString() is { Length: > 0 } sdp) return sdp;
            CoreLog.Warn($"API 语音被拒绝：{(int)r.StatusCode} {body}");
            throw new VoiceUnavailableException(r.StatusCode switch
            {
                HttpStatusCode.Unauthorized => text["assist.voice.fail.key"], HttpStatusCode.TooManyRequests => text["assist.voice.fail.busy"],
                _ => text.Format("assist.voice.fail.api", (int)r.StatusCode),
            });
        }
        catch (HttpRequestException e) { CoreLog.Warn("API 语音：" + e.Message); throw new VoiceUnavailableException(text["assist.voice.fail.offline"], true); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new VoiceUnavailableException(text["assist.voice.fail.timeout"], true); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { CoreLog.Error("API 语音返回的内容和预期不同", e); throw new VoiceUnavailableException(text.Format("assist.voice.fail.api", "response")); }
    }

    public void OnPageEvent(string json)
    {
        JsonElement e;
        try { e = JsonDocument.Parse(json).RootElement; }
        catch (JsonException) { CoreLog.Warn("API 语音发来无法识别的消息"); return; }
        static JsonElement G(JsonElement x, string k) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(k, out var v) ? v : default;
        static string S(JsonElement x, string k) => G(x, k) is { ValueKind: JsonValueKind.String } v ? v.GetString()! : "";
        double Sec() => G(G(e, "usage"), "seconds") is { ValueKind: JsonValueKind.Number } n ? n.GetDouble() : 0;
        LinkEvent? r = S(e, "type") switch
        {
            "session.input_transcript.delta" => new("user_delta", S(e, "delta")),
            "session.output_transcript.delta" => new("reply_delta", S(e, "delta")),
            "session.delegation.created" => new("delegate", "", S(G(e, "delegation"), "id")),
            "session.usage.updated" => new("seconds", Seconds: Sec()),
            "session.closed" => new("closed", S(e, "reason"), Seconds: Sec()),
            "error" => new("error", Redactor.Clean(S(G(e, "error"), "message") is { Length: > 0 } m ? m : S(e, "message"))),
            _ => null,
        };
        if (r is not null) Received?.Invoke(r);
    }

    public Task SayAsync(string s, string? delegation, CancellationToken ct)
    {
        var m = new Dictionary<string, object> { ["type"] = "session.commentary.append", ["event_id"] = "op" + Interlocked.Increment(ref _ids), ["content"] = s };
        if (delegation is { Length: > 0 }) m["delegation_id"] = delegation;
        toPage(JsonSerializer.Serialize(m));
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        toPage("""{"type":"session.close"}""");
        return ValueTask.CompletedTask;
    }
}
