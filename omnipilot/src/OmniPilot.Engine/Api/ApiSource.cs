using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Codex;
using OmniPilot.Engine.Secrets;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Engine.Api;

/// <summary>
/// 一家 API。对方不保存对话，每次请求带上全部内容；每次请求前先按最高费用预留，超过上限不发送。
/// </summary>
public sealed class ApiSource : IModelSource
{
    private const int KeepImages = 2, MaxRounds = 60, MaxSessions = 8, ImageTokens = 3000;
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(120);

    private sealed class Session
    {
        public readonly SemaphoreSlim One = new(1, 1);
        public readonly List<JsonNode> History = [];
        public readonly List<(JsonObject Part, int Size)> Images = [];
        public readonly Queue<UserInput> More = new();
        public bool Busy;
        public long Used;
    }

    private readonly string _provider;
    private readonly Func<Uri> _base;
    private readonly HttpClient _http;
    private readonly IKeyVault _vault;
    private readonly ISettings _settings;
    private readonly Budget _budget;
    private readonly ITextCatalog _text;
    private readonly Dialect _d;
    private readonly ConcurrentDictionary<string, Session> _sessions = new();
    private long _uses;

    public ApiSource(string provider, Func<Uri> baseUri, HttpClient http, IKeyVault vault, ISettings settings, Budget budget, ITextCatalog text)
    {
        (_provider, _base, _http, _vault, _settings, _budget, _text) = (provider, baseUri, http, vault, settings, budget, text);
        _d = Dialect.For(provider);
    }

    public string Id => "api:" + _provider;
    public bool CanSearch => _d.CanSearch;

    /// <summary>官方地址。千问的地区和业务空间只接受固定格式，密钥不会发到别处。</summary>
    public static Uri Official(string provider, ISettings s)
    {
        switch (provider)
        {
            case "openai": return new("https://api.openai.com/");
            case "claude": return new("https://api.anthropic.com/");
            case "deepseek": return new("https://api.deepseek.com/");
        }
        bool intl = s.Get(EngineKeys.QwenRegion, "beijing") == "singapore";
        var ws = s.Get(EngineKeys.QwenWorkspace, "").Trim();
        if (ws.Length is > 0 and <= 40 && ws.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && !ws.StartsWith('-') && !ws.EndsWith('-'))
            return new($"https://{ws}.{(intl ? "ap-southeast-1" : "cn-beijing")}.maas.aliyuncs.com/compatible-mode/v1/");
        return new($"https://dashscope{(intl ? "-intl" : "")}.aliyuncs.com/compatible-mode/v1/");
    }

    /// <summary>只检查本机设置，不发送请求。</summary>
    public Task<SourceHealth> CheckAsync(CancellationToken ct) => Task.FromResult(!_vault.Has(_provider)
        ? SourceHealth.Bad(FailKind.BadKey, _text["engine.api.no_key"])
        : new SourceHealth(true, null, "") { Models = [.. PriceTable.Models(_provider).Select(m => new ModelInfo(m, m, PriceTable.Find(_settings, _provider, m)!.Vision, [], null, false))] });

    public Task PrepareAsync(ModelRequest template, CancellationToken ct) => Task.CompletedTask;
    public bool HasSession(string session) => _sessions.ContainsKey(session);
    public void CloseSession(string session) => _sessions.TryRemove(session, out _);

    public Task<bool> SteerAsync(string session, UserInput more, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(session, out var s)) return Task.FromResult(false);
        lock (s)
        {
            if (s.Busy) s.More.Enqueue(more);
            return Task.FromResult(s.Busy);
        }
    }

    public async IAsyncEnumerable<ModelEvent> RunAsync(ModelRequest r, [EnumeratorCancellation] CancellationToken ct)
    {
        var s = _sessions.GetOrAdd(r.Session, _ => new());
        s.Used = Interlocked.Increment(ref _uses);
        foreach (var k in _sessions.Where(p => !p.Value.Busy && p.Key != r.Session).OrderByDescending(p => p.Value.Used).Skip(MaxSessions - 1).Select(p => p.Key).ToList()) CloseSession(k);
        var events = Channel.CreateUnbounded<ModelEvent>();
        _ = Task.Run(() => WorkAsync(r, s, events.Writer, ct), CancellationToken.None);
        await foreach (var e in events.Reader.ReadAllAsync(ct).ConfigureAwait(false)) yield return e;
    }

    private async Task WorkAsync(ModelRequest r, Session s, ChannelWriter<ModelEvent> events, CancellationToken ct)
    {
        bool held = false;
        try
        {
            await s.One.WaitAsync(ct).ConfigureAwait(false);
            held = true;
            lock (s) s.Busy = true;
            events.TryWrite(await LoopAsync(r, s, events, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { } // 打断后不再有人读取事件
        catch (Exception e)
        {
            CoreLog.Error("API 请求出错", e);
            events.TryWrite(new TurnFailed(FailKind.ServerError, e.GetType().Name));
        }
        finally
        {
            lock (s) { s.Busy = false; s.More.Clear(); }
            events.TryComplete();
            if (held) s.One.Release();
        }
    }

    private async Task<ModelEvent> LoopAsync(ModelRequest r, Session s, ChannelWriter<ModelEvent> events, CancellationToken ct)
    {
        UserInput? input = r.Input;
        for (int round = 0; round < MaxRounds; round++)
        {
            JsonNode? mine = null;
            List<JsonObject> pictures = [];
            // 重试时 r.Input 会重新发送，所以去掉这次加入的那一份，连同它的图片。途中补充的要求不会重发，要留下
            TurnFailed Undo(TurnFailed why)
            {
                if (mine is not null) s.History.Remove(mine);
                s.Images.RemoveAll(i => pictures.Contains(i.Part));
                return why;
            }
            lock (s)
            {
                if (input is not null) s.More.Enqueue(input);
                input = null;
            }
            var model = EngineKeys.ModelFor(_settings, _provider, r.Tier);
            if (PriceTable.Find(_settings, _provider, model) is not { } price) return new TurnFailed(FailKind.NoPrice, _text.Format("engine.api.no_price", model));
            events.TryWrite(new ModelUsed(model, price.Vision));
            UserInput[] more;
            lock (s) { more = [.. s.More]; s.More.Clear(); }
            foreach (var m in more)
            {
                if (m.Images.Count > 0 && !price.Vision) return Undo(new(FailKind.NoVision, _text.Format("engine.unseen", model)));
                var parts = new List<JsonObject>();
                if (m.Text.Length > 0) parts.Add(_d.TextPart(m.Text));
                var images = m.Images.Select(p => Image(s, p)).ToList();
                parts.AddRange(images);
                var message = _d.User(parts);
                s.History.Add(message);
                if (round == 0 && ReferenceEquals(m, r.Input)) (mine, pictures) = (message, images);
            }

            var (failed, calls, reply) = await RequestAsync(r, s, model, price, events, round, ct).ConfigureAwait(false);
            if (failed is not null && calls.Count == 0) return Undo(failed);
            if (reply is not null) s.History.AddRange(reply.Output);
            if (calls.Count > 0)
            {
                var results = new List<(string, ToolResult, JsonObject?)>();
                foreach (var (id, work) in calls)
                {
                    var res = await work.ConfigureAwait(false);
                    JsonObject? image = null;
                    if (res.ImagePng is { } png)
                    {
                        if (price.Vision) image = Image(s, png);
                        events.TryWrite(new PictureGiven(model, price.Vision));
                        if (!price.Vision) res = res with { Json = res.Json + "\n" + _text.Format("engine.api.no_vision", model) };
                    }
                    results.Add((id, res, image));
                }
                s.History.AddRange(_d.Results(results));
            }
            if (failed is not null) return failed;
            ct.ThrowIfCancellationRequested();
            if (calls.Count > 0 || reply!.Again) continue;
            lock (s)
            {
                if (s.More.Count > 0) continue;
                s.Busy = false;
                return new TurnCompleted();
            }
        }
        return new TurnFailed(FailKind.BadRequest, _text["engine.api.too_many"]);
    }

    /// <summary>只保留最近的截图，旧的换成说明，减少费用。</summary>
    private JsonObject Image(Session s, byte[] png)
    {
        var data = Convert.ToBase64String(png);
        var part = _d.ImagePart(data);
        s.Images.Add((part, data.Length));
        while (s.Images.Count > KeepImages)
        {
            var old = s.Images[0].Part;
            s.Images.RemoveAt(0);
            old.Clear();
            foreach (var (k, v) in _d.TextPart("（较早的截图已省略）").ToList()) old[k] = v?.DeepClone();
        }
        return part;
    }

    private async Task<(TurnFailed?, List<(string Id, Task<ToolResult> Work)>, Reply?)> RequestAsync(ModelRequest r, Session s, string model, Price price,
        ChannelWriter<ModelEvent> events, int round, CancellationToken ct)
    {
        var calls = new List<(string, Task<ToolResult>)>();
        if (_vault.Read(_provider) is not { } key) return (new(FailKind.BadKey, _text["engine.api.no_key"]), calls, null);
        bool search = r.WebSearch && CanSearch;
        int maxOut = r.Tier == ModelTier.Fast ? 6000 : 16000;
        var body = Encoding.UTF8.GetBytes(_d.Body(new(model, r.Instructions, s.History, r.Tools, r.Tier, EngineKeys.EffortFor(_settings, r.Tier), maxOut, search))
            .ToJsonString(CodexConnection.Json));
        long estimate = Math.Max(0, body.Length - s.Images.Sum(i => (long)i.Size)) / 3 + 2 + s.Images.Count * ImageTokens;
        using var hold = _budget.TryReserve(r.TaskId, price.Worst(estimate, maxOut) + (search ? 5 * PriceTable.SearchUsd : 0), out var over);
        if (hold is null)
        {
            CoreLog.Info($"API 费用会超过上限（{over}），没有发送");
            return (new(FailKind.Budget, _text["engine.api.over_" + over]), calls, null);
        }

        TurnFailed? failed = null;
        Reply? reply = null;
        bool sent = false;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(Idle);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_base(), _d.Path)) { Content = new ByteArrayContent(body) };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            _d.Authorize(req, key);
            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                var error = await res.Content.ReadAsStringAsync(idle.Token).ConfigureAwait(false);
                var e = Dialect.Args(error);
                failed = new(Dialect.Classify((int)res.StatusCode, e), $"HTTP {(int)res.StatusCode} {Hide(Dialect.Message(e), key)}".Trim());
            }
            else
            {
                sent = true; // 从这里开始可能收费
                reply = new Reply(e => events.TryWrite(e), (id, name, args) => calls.Add((id, r.Invoke(new(name, args, "a" + round), ct))));
                var parse = _d.Parser(reply);
                using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false), Encoding.UTF8);
                var data = new StringBuilder();
                while (await reader.ReadLineAsync(idle.Token).ConfigureAwait(false) is { } line)
                {
                    idle.CancelAfter(Idle);
                    if (line.StartsWith("data:", StringComparison.Ordinal)) { data.Append(line.AsSpan(5).TrimStart()).Append('\n'); continue; }
                    if (line.Length > 0 || data.Length == 0) continue;
                    var one = data.ToString().Trim();
                    data.Clear();
                    if (one == "[DONE]") break;
                    parse(JsonDocument.Parse(one).RootElement);
                    if (reply.Failed is not null && !reply.Finished && !reply.HasUsage) break;
                }
                failed = reply.Failed is { } f ? f with { Message = Hide(f.Message, key) }
                    : reply.Finished ? null : new(FailKind.Offline, _text["engine.api.cut"]);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { failed = new(FailKind.Offline, _text["engine.api.timeout"]); }
        catch (Exception e) when (e is HttpRequestException or IOException) { failed = new(FailKind.Offline, Hide(e.Message, key)); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            CoreLog.Error("API 返回的内容无法识别", e);
            failed = new(FailKind.ServerError, _text["engine.garbled"]);
        }
        finally
        {
            if (sent)
            {
                // 没有收到用量时按估算入账，宁可多算
                bool known = reply is { HasUsage: true } && (reply.Finished || reply.Out > 0);
                long input = known ? reply!.In : estimate, output = known ? Math.Max(reply!.Out, reply.Finished ? 0 : reply.Chars) : (reply?.Chars ?? 0) + 200;
                double usd = (known ? price.Cost(input, reply!.Cached, reply.Written, output) : price.Worst(input, output)) + (reply?.Searches ?? 0) * PriceTable.SearchUsd;
                hold.Commit(Id, model, input, reply?.Cached ?? 0, output, usd);
                events.TryWrite(new UsageReported(model, input, reply?.Cached ?? 0, output, usd, true));
            }
        }
        return (failed, calls, reply);
    }

    private static string Hide(string s, string key) => Redactor.Clean(s.Replace(key, "[已隐藏]"));

    public ValueTask DisposeAsync() { _sessions.Clear(); return ValueTask.CompletedTask; }
}
