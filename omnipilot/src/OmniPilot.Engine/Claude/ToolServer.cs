using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Codex;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Engine.Claude;

/// <summary>
/// 只在本机可用的 MCP 服务，让 Claude Code 使用同一套工具。每个会话有自己的地址和随机口令；
/// 口令通过环境变量交给子进程，不出现在命令行中。
/// </summary>
internal sealed class ToolServer : IDisposable
{
    public sealed class Endpoint
    {
        internal string Id { get; } = Random(12);
        public string Token { get; } = Random(32);
        public required IReadOnlyList<ToolDef> Tools { get; init; }
        /// <summary>参数：工具名、参数、Claude 的调用编号（可能为空）。</summary>
        public required Func<string, JsonElement, string?, Task<ToolResult>> Call { get; init; }
        private static string Random(int n) => Convert.ToHexString(RandomNumberGenerator.GetBytes(n)).ToLowerInvariant();
    }

    private readonly HttpListener _listener;
    private readonly int _port;
    private readonly ConcurrentDictionary<string, Endpoint> _endpoints = new();

    public ToolServer()
    {
        for (int i = 0; ; i++)
        {
            using (var probe = new TcpListener(IPAddress.Loopback, 0)) { probe.Start(); _port = ((IPEndPoint)probe.LocalEndpoint).Port; }
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://localhost:{_port}/");
            try { _listener.Start(); break; }
            catch (HttpListenerException) when (i < 5) { } // 端口刚好被别的程序占用
        }
        _ = Task.Run(AcceptAsync);
    }

    public string Add(Endpoint e) { _endpoints[e.Id] = e; return $"http://localhost:{_port}/mcp/{e.Id}"; }
    public void Remove(Endpoint e) => _endpoints.TryRemove(e.Id, out _);

    private async Task AcceptAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext c;
            try { c = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(() => HandleAsync(c));
        }
    }

    private static void End(HttpListenerContext c, int status) { c.Response.StatusCode = status; c.Response.Close(); }

    private async Task HandleAsync(HttpListenerContext c)
    {
        try
        {
            var req = c.Request;
            _endpoints.TryGetValue(req.Url!.AbsolutePath.Split('/').Last(), out var ep);
            // 网页发出的请求都带 Origin，一律拒绝
            if (ep is null || !req.IsLocal || req.Headers["Origin"] is not null
                || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(req.Headers["Authorization"] ?? ""), Encoding.UTF8.GetBytes("Bearer " + ep.Token)))
            {
                End(c, 403);
                return;
            }
            if (req.HttpMethod == "DELETE") { End(c, 200); return; }
            if (req.HttpMethod != "POST") { End(c, 405); return; }
            var m = (await JsonDocument.ParseAsync(req.InputStream).ConfigureAwait(false)).RootElement;
            var method = m.GetProperty("method").GetString()!;
            if (!m.TryGetProperty("id", out var id)) { End(c, 202); return; }
            var p = m.TryGetProperty("params", out var pa) ? pa : default;
            switch (method)
            {
                case "initialize":
                    var version = p.TryGetProperty("protocolVersion", out var v) ? v.GetString() : "2025-06-18";
                    await ReplyAsync(c, new { jsonrpc = "2.0", id, result = new { protocolVersion = version, capabilities = new { tools = new { } }, serverInfo = new { name = "omnipilot", version = EngineServices.Version } } }).ConfigureAwait(false);
                    break;
                case "ping": await ReplyAsync(c, new { jsonrpc = "2.0", id, result = new { } }).ConfigureAwait(false); break;
                case "tools/list":
                    await ReplyAsync(c, new { jsonrpc = "2.0", id, result = new { tools = ep.Tools.Select(t => new { name = t.Name, description = t.Desc, inputSchema = t.Schema }) } }).ConfigureAwait(false);
                    break;
                case "tools/call": await CallAsync(c, ep, id, p).ConfigureAwait(false); break;
                default: await ReplyAsync(c, new { jsonrpc = "2.0", id, error = new { code = -32601, message = "not supported" } }).ConfigureAwait(false); break;
            }
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException) { CoreLog.Info("Claude Code 断开了工具连接"); }
        catch (Exception e)
        {
            CoreLog.Error("工具服务出错", e);
            try { End(c, 400); } catch (Exception x) when (x is InvalidOperationException or HttpListenerException) { }
        }
    }

    private static async Task ReplyAsync(HttpListenerContext c, object message)
    {
        c.Response.ContentType = "application/json";
        await c.Response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(message, CodexConnection.Json)).ConfigureAwait(false);
        c.Response.Close();
    }

    /// <summary>等用户确认可能超过一分钟，所以先返回响应头，并定期发送注释保持连接。</summary>
    private static async Task CallAsync(HttpListenerContext c, Endpoint ep, JsonElement id, JsonElement p)
    {
        c.Response.ContentType = "text/event-stream";
        c.Response.SendChunked = true;
        var o = c.Response.OutputStream;
        async Task WriteAsync(string s) { await o.WriteAsync(Encoding.UTF8.GetBytes(s)).ConfigureAwait(false); await o.FlushAsync().ConfigureAwait(false); }
        var use = p.TryGetProperty("_meta", out var meta) && meta.TryGetProperty("claudecode/toolUseId", out var u) ? u.GetString() : null;
        var work = ep.Call(p.GetProperty("name").GetString()!, p.TryGetProperty("arguments", out var a) ? a : default, use);
        await WriteAsync(": ok\n\n").ConfigureAwait(false);
        while (await Task.WhenAny(work, Task.Delay(15000)).ConfigureAwait(false) != work) await WriteAsync(": wait\n\n").ConfigureAwait(false);
        var r = await work.ConfigureAwait(false);
        var content = new List<object> { new { type = "text", text = r.Json } };
        if (r.ImagePng is { } png) content.Add(new { type = "image", data = Convert.ToBase64String(png), mimeType = "image/png" });
        await WriteAsync("event: message\ndata: " + JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result = new { content, isError = !r.Ok } }, CodexConnection.Json) + "\n\n").ConfigureAwait(false);
        c.Response.Close();
    }

    public void Dispose() => _listener.Close();
}
