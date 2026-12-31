using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace OmniPilot.Mocks;

public sealed record MockRequest(string Provider, IReadOnlyDictionary<string, string> Headers, string Body)
{
    public JsonElement Json => JsonDocument.Parse(Body).RootElement;
}

/// <summary>
/// 本机的模拟 API，按路径区分四家：openai（Responses）、claude（Messages）、qwen 和 deepseek（Chat Completions）。
/// 每次请求依次取 Replies 中的一项；用完后回答“好的”。
/// </summary>
public sealed class MockApi : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly HttpListener _listener;
    private readonly int _port;
    private readonly List<MockRequest> _requests = [];
    private readonly Queue<MockStep[]> _replies = new();
    private readonly Func<MockRequest, MockStep[]?>? _next;
    private readonly MockRefs _refs = new();
    private int _ids;

    /// <summary>单独的程序使用（OmniPilot.Mocks.exe api）：固定端口，每次请求由 next 决定怎样回答。</summary>
    public MockApi(int port, Func<MockRequest, MockStep[]?> next) : this(port) => _next = next;

    public MockApi(params MockStep[][] replies) : this(0) { foreach (var r in replies) _replies.Enqueue(r); }

    private MockApi(int port)
    {
        // 同时运行的其他测试进程可能刚好选到同一个端口，换一个再试
        for (int i = 0; ; i++)
        {
            if (port > 0)
            {
                _listener = new();
                foreach (var host in new[] { "localhost", "127.0.0.1" }) _listener.Prefixes.Add($"http://{host}:{_port = port}/");
                _listener.Start();
                break;
            }
            using (var probe = new TcpListener(IPAddress.Loopback, 0)) { probe.Start(); _port = ((IPEndPoint)probe.LocalEndpoint).Port; }
            _listener = new();
            _listener.Prefixes.Add($"http://localhost:{_port}/");
            try { _listener.Start(); break; }
            catch (HttpListenerException) when (i < 20) { _listener.Close(); }
        }
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await _listener.GetContextAsync(); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                _ = Task.Run(() => HandleAsync(c));
            }
        });
    }

    /// <summary>交给 EngineOptions.ApiBase。</summary>
    public Uri Base(string provider) => new($"http://localhost:{_port}/{provider}/");
    public void Enqueue(params MockStep[] reply) { lock (_replies) _replies.Enqueue(reply); }
    public IReadOnlyList<MockRequest> Requests { get { lock (_requests) return [.. _requests]; } }

    private async Task HandleAsync(HttpListenerContext c)
    {
        try
        {
            var provider = c.Request.Url!.AbsolutePath.Split('/')[1];
            var body = await new StreamReader(c.Request.InputStream, Encoding.UTF8).ReadToEndAsync();
            var request = new MockRequest(provider, c.Request.Headers.AllKeys.ToDictionary(k => k!, k => c.Request.Headers[k]!, StringComparer.OrdinalIgnoreCase), body);
            lock (_requests) _requests.Add(request);
            // API 语音：只回答可以连接，之后的内容由语音替身提供
            if (c.Request.Url.AbsolutePath.EndsWith("/live/sessions", StringComparison.Ordinal))
            {
                _ = _next?.Invoke(request with { Provider = provider + "-voice" });
                await c.Response.OutputStream.WriteAsync("""{"transport":{"type":"webrtc","sdp":"stand-in"}}"""u8.ToArray());
                c.Response.Close();
                return;
            }
            MockStep[] steps;
            lock (_replies) steps = _next?.Invoke(request) ?? (_replies.Count > 0 ? _replies.Dequeue() : [Step.Say("好的")]);
            _refs.SeeAll(body);
            steps = [.. steps.Select(s => _refs.Fill(s))];
            if (steps.FirstOrDefault(s => s.Kind == "fail") is { Number: > 0 } f)
            {
                c.Response.StatusCode = f.Number;
                await c.Response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new { error = new { type = f.Text, code = f.Text, message = f.Args!.Value.GetString() } }, Json));
                c.Response.Close();
                return;
            }
            c.Response.ContentType = "text/event-stream";
            c.Response.SendChunked = true;
            await PlayAsync(c, provider, steps);
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException) { } // 客户端打断
    }

    private async Task PlayAsync(HttpListenerContext c, string provider, MockStep[] steps)
    {
        var o = c.Response.OutputStream;
        async Task Send(object data)
        {
            var s = data as string ?? JsonSerializer.Serialize(data, Json);
            await o.WriteAsync(Encoding.UTF8.GetBytes($"data: {s}\n\n"));
            await o.FlushAsync();
        }
        var usage = steps.FirstOrDefault(s => s.Kind == "usage") ?? Step.Usage(1000, 50);
        int input = usage.Number, output = int.Parse(usage.Text), index = 0, calls = 0;
        var id = "r" + Interlocked.Increment(ref _ids);
        object Chat(object delta, string? finish = null) => new { id, choices = new[] { new { index = 0, delta, finish_reason = finish } } };

        if (provider == "claude") await Send(new { type = "message_start", message = new { id, usage = new { input_tokens = input, cache_read_input_tokens = 0, cache_creation_input_tokens = 0, output_tokens = 1 } } });
        foreach (var s in steps)
        {
            switch (s.Kind)
            {
                case "wait": await Task.Delay(s.Number); break;
                case "hang": await Send(": wait"); await Task.Delay(30000); break;
                case "garbage": await Send("<<<not json"); break;
                case "exit": await Task.Delay(100); c.Response.Abort(); return; // 等对方读到已经发出的部分，否则有时像是没有连上
                case "fail": await Send(new { type = "error", error = new { type = s.Text, code = s.Text, message = s.Args!.Value.GetString() } }); c.Response.Close(); return;
                case "say" when provider == "openai":
                    foreach (var t in s.Text.Chunk(4)) await Send(new { type = "response.output_text.delta", item_id = id, delta = new string(t) });
                    await Send(new { type = "response.output_item.done", item = new { type = "message", id = "m" + id, role = "assistant", content = new[] { new { type = "output_text", text = s.Text, annotations = Array.Empty<object>() } } } });
                    break;
                case "call" when provider == "openai":
                    await Send(new { type = "response.output_item.done", item = new { type = "function_call", id = $"fc{id}_{calls}", call_id = $"call{id}_{calls++}", name = s.Text, arguments = s.Args!.Value.GetRawText() } });
                    break;
                case "say" when provider == "claude":
                    await Send(new { type = "content_block_start", index, content_block = new { type = "text", text = "" } });
                    foreach (var t in s.Text.Chunk(4)) await Send(new { type = "content_block_delta", index, delta = new { type = "text_delta", text = new string(t) } });
                    await Send(new { type = "content_block_stop", index = index++ });
                    break;
                case "call" when provider == "claude":
                    await Send(new { type = "content_block_start", index, content_block = new { type = "tool_use", id = $"toolu{id}_{calls++}", name = s.Text, input = new { } } });
                    foreach (var t in s.Args!.Value.GetRawText().Chunk(9)) await Send(new { type = "content_block_delta", index, delta = new { type = "input_json_delta", partial_json = new string(t) } });
                    await Send(new { type = "content_block_stop", index = index++ });
                    break;
                case "say":
                    foreach (var t in s.Text.Chunk(4)) await Send(Chat(new { content = new string(t) }));
                    break;
                case "call":
                    int n = calls++;
                    await Send(Chat(new { tool_calls = new[] { new { index = n, id = $"call{id}_{n}", type = "function", function = new { name = s.Text, arguments = "" } } } }));
                    foreach (var t in s.Args!.Value.GetRawText().Chunk(9)) await Send(Chat(new { tool_calls = new[] { new { index = n, function = new { arguments = new string(t) } } } }));
                    break;
            }
        }
        switch (provider)
        {
            case "openai": await Send(new { type = "response.completed", response = new { id, usage = new { input_tokens = input, output_tokens = output, input_tokens_details = new { cached_tokens = 0 } } } }); break;
            case "claude":
                await Send(new { type = "message_delta", delta = new { stop_reason = calls > 0 ? "tool_use" : "end_turn" }, usage = new { output_tokens = output } });
                await Send(new { type = "message_stop" });
                break;
            default:
                await Send(Chat(new { }, calls > 0 ? "tool_calls" : "stop"));
                await Send(new { id, choices = Array.Empty<object>(), usage = new { prompt_tokens = input, completion_tokens = output } });
                await Send("[DONE]");
                break;
        }
        c.Response.Close();
    }

    public void Dispose() => _listener.Close();
}
