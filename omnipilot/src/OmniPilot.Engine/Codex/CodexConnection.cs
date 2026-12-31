using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Engine.Codex;

public sealed class CodexRpcException(int code, string message, string method = "") : Exception(message)
{
    public int Code { get; } = code;
    /// <summary>请求的是哪个方法；对方发来的请求出错时为空。</summary>
    public string Method { get; } = method;
    /// <summary>对方不认识这个方法或它的写法，也就是版本不合适。</summary>
    public bool Unsupported => Code == -32601 || Message.Contains("unknown variant") || Message.Contains("experimentalApi");
}

/// <summary>
/// codex app-server 的标准输入输出连接，每行一条 JSON。通知按到达顺序同步处理，处理方法不能阻塞。
/// </summary>
public sealed class CodexConnection : IAsyncDisposable
{
    public static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Process _p;
    private readonly ConcurrentDictionary<long, (string Method, TaskCompletionSource<JsonElement> Reply)> _pending = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _id;

    public event Action<string, JsonElement>? Notified;
    /// <summary>错误输出中的一行原文，只用来认出已知的问题，不能写进日志。</summary>
    public event Action<string>? Diagnosed;
    /// <summary>对方发来的内容不是 JSON。</summary>
    public event Action? Garbled;
    /// <summary>处理对方的请求，返回结果对象；抛出 CodexRpcException 时回复错误。</summary>
    public Func<string, JsonElement, Task<object>>? ServerRequest { get; set; }
    /// <summary>进程退出或管道断开后完成。</summary>
    public Task Closed => _closed.Task;
    public bool Alive => !_closed.Task.IsCompleted;
    public int ProcessId => _p.Id;

    public CodexConnection(string exe, IEnumerable<string> args, string workDir, IReadOnlyDictionary<string, string?>? env = null)
    {
        _p = ChildProcess.Start(exe, args, workDir, env);
    }

    /// <summary>设置好事件后再调用。</summary>
    public void Listen()
    {
        _ = Task.Run(ReadAsync);
        _ = Task.Run(async () =>
        {
            // 只记错误和警告，并去掉路径、引号里的内容和非英文字符：里面可能有对话
            int n = 0;
            var seen = new HashSet<string>();
            while (await _p.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                n++;
                Diagnosed?.Invoke(line);
                if (seen.Count < 40 && CodexDiagnostics.Line(line) is { } d && seen.Add(d)) CoreLog.Warn("Codex 诊断：" + d);
            }
            if (n > 0) CoreLog.Info($"Codex 进程写了 {n} 行诊断信息");
        });
    }

    private async Task ReadAsync()
    {
        try
        {
            while (await _p.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0) continue;
                JsonElement m;
                try { m = JsonDocument.Parse(line).RootElement; }
                catch (JsonException)
                {
                    CoreLog.Warn("Codex 返回了无法解析的内容");
                    Garbled?.Invoke();
                    continue;
                }
                Dispatch(m);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { CoreLog.Warn("Codex 连接中断：" + e.Message); }
        finally
        {
            _closed.TrySetResult();
            foreach (var k in _pending.Keys) if (_pending.TryRemove(k, out var t)) t.Reply.TrySetException(new IOException("Codex 已退出"));
        }
    }

    private void Dispatch(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object) return;
        var method = m.TryGetProperty("method", out var me) ? me.GetString() : null;
        var args = m.TryGetProperty("params", out var pa) ? pa : default;
        bool hasId = m.TryGetProperty("id", out var id);
        if (method is not null && hasId) { _ = AnswerAsync(id, method, args); return; } // 同步进入，保证工具按收到的顺序排队
        if (method is not null)
        {
            try { Notified?.Invoke(method, args); }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException)
            {
                CoreLog.Error($"Codex 通知 {method} 的内容和预期不同", e);
            }
            return;
        }
        if (!hasId || !id.TryGetInt64(out var n) || !_pending.TryRemove(n, out var asked)) return;
        if (m.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
            asked.Reply.TrySetException(new CodexRpcException(err.TryGetProperty("code", out var c) && c.TryGetInt32(out var code) ? code : 0,
                err.TryGetProperty("message", out var msg) ? msg.GetString() ?? "" : "", asked.Method));
        else asked.Reply.TrySetResult(m.TryGetProperty("result", out var r) ? r : default);
    }

    private async Task AnswerAsync(JsonElement id, string method, JsonElement args)
    {
        object reply;
        try
        {
            if (ServerRequest is null) throw new CodexRpcException(-32601, "not supported");
            reply = new { id, result = await ServerRequest(method, args).ConfigureAwait(false) };
        }
        catch (CodexRpcException e) { reply = new { id, error = new { code = e.Code, message = e.Message } }; }
        catch (Exception e)
        {
            CoreLog.Error($"处理 Codex 请求 {method} 出错", e);
            reply = new { id, error = new { code = -32603, message = "internal error" } };
        }
        try { await SendAsync(reply, CancellationToken.None).ConfigureAwait(false); }
        catch (IOException) { } // 对方已退出，Closed 会通知
    }

    private async Task SendAsync(object message, CancellationToken ct)
    {
        var line = JsonSerializer.Serialize(message, Json);
        await _write.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _p.StandardInput.WriteAsync((line + "\n").AsMemory(), CancellationToken.None).ConfigureAwait(false);
            await _p.StandardInput.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { throw new IOException("Codex 已退出", e); }
        finally { _write.Release(); }
    }

    public Task NotifyAsync(string method, CancellationToken ct) => SendAsync(new { method }, ct);

    public async Task<JsonElement> RequestAsync(string method, object? args, CancellationToken ct)
    {
        long id = Interlocked.Increment(ref _id);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = (method, tcs);
        try
        {
            if (!Alive) throw new IOException("Codex 已退出");
            await SendAsync(new { id, method, @params = args ?? new { } }, ct).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally { _pending.TryRemove(id, out _); }
    }

    public async ValueTask DisposeAsync()
    {
        // 关闭输入后官方程序会自己退出；1.5 秒内没有退出就结束它
        try { _p.StandardInput.Close(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        using var limit = new CancellationTokenSource(1500);
        try { await _p.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { ChildProcess.Kill(_p); }
        _closed.TrySetResult();
    }
}
