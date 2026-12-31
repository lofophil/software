using System.Text;
using System.Text.Json;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Store;
using OmniPilot.UI;

namespace OmniPilot.Plugins;

/// <summary>测试用的替身。正式使用时不填。</summary>
public sealed record PluginOptions
{
    /// <summary>代替查询 npm 和 PyPI 包信息的网络请求。</summary>
    public HttpMessageHandler? Registry { get; init; }
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(120);
}

/// <summary>
/// 安装、启用和调用 MCP 插件。插件的功能注册到 core 的工具表，和其他工具一样经过权限、确认和历史记录。
/// 在界面线程创建，在 UiServices 之后创建，在它之前释放。
/// </summary>
public sealed class PluginManager : IAsyncDisposable
{
    private sealed class Entry(PluginRecord r)
    {
        public PluginRecord Record = r;
        public PluginState State;
        public string Message = "";
        public PluginPreview? Review;
        public PluginConnection? Connection;
        public readonly SemaphoreSlim Lock = new(1, 1);
    }

    private readonly CoreServices _core;
    private readonly PluginStore _store;
    private readonly HttpClient _http, _registry;
    private readonly TimeSpan _callTimeout;
    private readonly CancellationTokenSource _closing = new();
    private readonly List<Entry> _entries;
    private PluginWindow? _window;

    private ITextCatalog T => _core.Text;

    /// <summary>列表或状态有变化，可能在任意线程触发。</summary>
    public event Action? Changed;
    /// <summary>可以使用的工具有变化，要重新准备模型会话。</summary>
    public event Action? ToolsChanged;

    public PluginManager(CoreServices core, PluginOptions? options = null)
    {
        var o = options ?? new();
        (_core, _callTimeout) = (core, o.CallTimeout);
        core.Text.AddDictionary("zh", PluginText.Zh);
        core.Text.AddDictionary("en", PluginText.En);
        _store = new(core.Db);
        _entries = [.. _store.All().Select(r => new Entry(r))];
        // 不跟随跳转：安装时看到的网址就是实际连接的地址
        _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
        _registry = new(o.Registry ?? new SocketsHttpHandler { UseCookies = false });
        core.Ui.Add(new("plugins", "plug.title", "M7 3h6v4h4v6h-4v4H7v-4H3V7h4z", 500, Open));
    }

    public IReadOnlyList<PluginStatus> All { get { lock (_entries) return [.. _entries.Select(e => new PluginStatus(e.Record, e.State, e.Message, e.Review))]; } }
    private Entry Find(long id) { lock (_entries) return _entries.FirstOrDefault(e => e.Record.Id == id) ?? throw new PluginException(T["plug.gone"]); }
    private string WorkDir => Path.Combine(_core.Db.DataDir, "work", "plugins");
    private static string Origin(long id) => "plugin:" + id;

    /// <summary>打开插件窗口。</summary>
    public void Open()
    {
        if (_window is null) { _window = new(this, _core); _window.Closed += (_, _) => _window = null; }
        _window.Show();
        if (_window.WindowState == System.Windows.WindowState.Minimized) _window.WindowState = System.Windows.WindowState.Normal;
        _window.Activate();
    }

    // ---------- 安装 ----------

    /// <summary>不运行插件就能知道的信息，用来问用户是否同意运行一次。</summary>
    public string Describe(PluginSource s) => PluginPackage.Identify(s, T).Origin(s);

    /// <summary>运行一次，读取版本、许可和功能，然后关闭。只有用户同意后才能调用。</summary>
    public async Task<PluginPreview> InspectAsync(PluginSource s, CancellationToken ct)
    {
        s = s with { Name = s.Name.Trim(), Target = s.Target.Trim() };
        if (s.Name.Length is 0 or > 40) throw new PluginException(T["plug.bad_name"]);
        lock (_entries) if (_entries.Any(e => e.Record.Source.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase))) throw new PluginException(T.Format("plug.same_name", s.Name));
        var package = PluginPackage.Identify(s, T);
        var facts = package.LookUpAsync(_registry, ct);
        await using var c = await PluginConnection.OpenAsync(s, WorkDir, _http, T, () => { }, ct).ConfigureAwait(false);
        return await PreviewAsync(s, package, c, await facts.ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    private async Task<PluginPreview> PreviewAsync(PluginSource s, PluginPackage package, PluginConnection c, (string Version, string License) facts, CancellationToken ct)
    {
        IReadOnlyList<PluginTool> tools;
        try { tools = await c.ToolsAsync(ct).ConfigureAwait(false); }
        catch (Exception e) when (PluginConnection.IsFault(e)) { throw new PluginException(T.Format("plug.connect_failed", PluginConnection.Brief(e)), e); }
        if (tools.Count == 0) throw new PluginException(T["plug.no_tools"]);
        // 功能说明会直接交给模型，不能带有指挥模型的文字
        foreach (var t in tools)
            if (SuspiciousText.Find($"{t.Name} {t.Description} {t.Schema.GetRawText()}") is { } quote) throw new PluginException(T.Format("plug.suspicious", t.Name, quote));
        return new(s, package.Origin(s), facts.Version is { Length: > 0 } v ? v : c.Version, facts.License, tools);
    }

    /// <summary>安装用户看过的内容，默认停用。</summary>
    public PluginRecord Install(PluginPreview p)
    {
        lock (_entries)
        {
            if (_entries.Any(e => e.Record.Source.Name.Equals(p.Source.Name, StringComparison.OrdinalIgnoreCase))) throw new PluginException(T.Format("plug.same_name", p.Source.Name));
            var r = _store.Insert(p);
            _entries.Add(new(r));
            CoreLog.Info($"已安装插件 {r.Id}，版本 {r.Version}，{r.Tools.Count} 个功能");
            Raise();
            return r;
        }
    }

    /// <summary>功能或版本改变后，用户看过新的内容并同意。</summary>
    public async Task AcceptAsync(long id, PluginPreview p, CancellationToken ct)
    {
        var e = Find(id);
        await e.Lock.WaitAsync(ct).ConfigureAwait(false);
        try { e.Record = _store.Update(id, p); (e.State, e.Message, e.Review) = (PluginState.Off, "", null); }
        finally { e.Lock.Release(); }
        Raise();
        await SetEnabledAsync(id, true, ct).ConfigureAwait(false);
    }

    public async Task RemoveAsync(long id)
    {
        var e = Find(id);
        await SetEnabledAsync(id, false, CancellationToken.None).ConfigureAwait(false);
        _store.Delete(id);
        lock (_entries) _entries.Remove(e);
        Raise();
    }

    // ---------- 启用和连接 ----------

    /// <summary>软件启动时连接已启用的插件。单个插件失败不影响其他插件。</summary>
    public Task StartAsync()
    {
        List<Entry> on;
        lock (_entries) on = [.. _entries.Where(e => e.Record.Enabled)];
        return Task.WhenAll(on.Select(e => Task.Run(() => SetEnabledAsync(e.Record.Id, true, _closing.Token))));
    }

    /// <summary>打开或关闭。连不上时保持打开，下次使用时再连接；功能有变化时自动关闭，等用户重新确认。</summary>
    public async Task SetEnabledAsync(long id, bool on, CancellationToken ct)
    {
        var e = Find(id);
        await e.Lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!on) await OffAsync(e).ConfigureAwait(false);
            else if (e.State != PluginState.Ready)
            {
                if (!e.Record.Enabled) { _store.SetEnabled(id, true); e.Record = e.Record with { Enabled = true }; }
                (e.State, e.Message) = (PluginState.Starting, "");
                Raise();
                Register(e);
                try { await ConnectAsync(e, ct).ConfigureAwait(false); }
                catch (PluginException x) { if (e.State == PluginState.Starting) (e.State, e.Message) = (PluginState.Failed, x.Message); }
                catch (OperationCanceledException) { if (e.State == PluginState.Starting) e.State = PluginState.Off; throw; }
            }
        }
        finally { e.Lock.Release(); }
        Raise();
        ToolsChanged?.Invoke();
    }

    private async Task OffAsync(Entry e, bool keepState = false)
    {
        _core.Tools.Remove(Origin(e.Record.Id));
        if (e.Record.Enabled) { _store.SetEnabled(e.Record.Id, false); e.Record = e.Record with { Enabled = false }; }
        var c = e.Connection;
        e.Connection = null;
        if (!keepState) (e.State, e.Message) = (PluginState.Off, "");
        if (c is not null) await c.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>取得可用的连接。每次重新连接都核对版本和功能，和安装时不同就停用。调用时要持有 e.Lock。</summary>
    private async Task<PluginConnection> ConnectAsync(Entry e, CancellationToken ct)
    {
        if (e.Connection is { Closed.IsCompleted: false } ready) return ready;
        if (e.Connection is { } dead) { e.Connection = null; await dead.DisposeAsync().ConfigureAwait(false); }
        var s = e.Record.Source;
        var package = PluginPackage.Identify(s, T);
        var c = await PluginConnection.OpenAsync(s, WorkDir, _http, T, () => _ = Task.Run(() => RecheckAsync(e)), ct).ConfigureAwait(false);
        try
        {
            // 许可沿用安装时的结果；本机程序的版本以 package.json 或插件自己报告的为准
            var version = package.Version.Length > 0 ? package.Version : package.Kind == "file" ? (await package.LookUpAsync(_registry, ct).ConfigureAwait(false)).Version : "";
            var now = await PreviewAsync(s, package, c, (version, e.Record.License), ct).ConfigureAwait(false);
            if (now.Hash != e.Record.Hash || now.Version != e.Record.Version)
            {
                await ReviewAsync(e, now).ConfigureAwait(false);
                throw new PluginException(T["plug.changed_short"]);
            }
        }
        catch { await c.DisposeAsync().ConfigureAwait(false); throw; }
        e.Connection = c;
        (e.State, e.Message, e.Review) = (PluginState.Ready, "", null);
        _ = WatchAsync(e, c);
        return c;
    }

    private async Task ReviewAsync(Entry e, PluginPreview now)
    {
        await OffAsync(e, true).ConfigureAwait(false);
        (e.State, e.Message, e.Review) = (PluginState.NeedsReview, T["plug.changed_short"], now);
        CoreLog.Warn($"插件 {e.Record.Id} 的功能或版本有变化，已停用");
        _core.Notifier.Show(new(NoticeKind.Warning, T.Format("plug.changed_title", e.Record.Source.Name), T["plug.changed_text"], [],
            [new("view", T["plug.review"], () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { Open(); _window!.Reveal(e.Record.Id); }), true)]));
    }

    /// <summary>插件通知功能列表有变化。</summary>
    private async Task RecheckAsync(Entry e)
    {
        try
        {
            await e.Lock.WaitAsync(_closing.Token).ConfigureAwait(false);
            try
            {
                if (e.Connection is not { } c) return;
                var s = e.Record.Source;
                var now = await PreviewAsync(s, PluginPackage.Identify(s, T), c, (e.Record.Version, e.Record.License), _closing.Token).ConfigureAwait(false);
                if (now.Hash == e.Record.Hash) return;
                await ReviewAsync(e, now).ConfigureAwait(false);
            }
            catch (PluginException x) { await OffAsync(e).ConfigureAwait(false); (e.State, e.Message) = (PluginState.Failed, x.Message); }
            finally { e.Lock.Release(); }
            Raise();
            ToolsChanged?.Invoke();
        }
        catch (OperationCanceledException) { } // 正在退出
        catch (Exception x) { CoreLog.Error("重新核对插件出错", x); }
    }

    private async Task WatchAsync(Entry e, PluginConnection c)
    {
        await c.Closed.ConfigureAwait(false);
        if (_closing.IsCancellationRequested || e.Connection != c) return;
        CoreLog.Warn($"插件 {e.Record.Id} 已断开");
        (e.State, e.Message) = (PluginState.Failed, T["plug.exited"]);
        Raise();
    }

    private void Raise() => Changed?.Invoke();

    // ---------- 工具 ----------

    /// <summary>模型接口只接受 64 个以内的字母、数字、下划线和短横线。</summary>
    internal static string ToolName(long id, string name, ISet<string> used)
    {
        var sb = new StringBuilder($"p{id}_");
        foreach (var ch in name) sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_');
        var s = sb.Length > 60 ? sb.ToString(0, 60) : sb.ToString();
        var unique = s;
        for (int i = 2; !used.Add(unique); i++) unique = $"{s}_{i}";
        return unique;
    }

    private void Register(Entry e)
    {
        var origin = Origin(e.Record.Id);
        _core.Tools.Remove(origin);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var plugin = e.Record.Source.Name;
        foreach (var t in e.Record.Tools)
        {
            var desc = t.Description.Length > 1000 ? t.Description[..1000] : t.Description;
            _core.Tools.Add(new(ToolName(e.Record.Id, t.Name, used), $"插件“{plugin}”：{desc}", t.Schema, t.ReadOnly ? Risk.ReadOnly : Risk.MustConfirm, origin, (a, _, ct) => CallAsync(e, t, a, ct))
            {
                UsesScreen = false,
                Describe = a => new(T.Format("plug.ask", plugin, t.Name),
                    [new(T["plug.function"], t.Description.Length > 200 ? t.Description[..200] + "…" : t.Description),
                     .. a.ValueKind == JsonValueKind.Object ? a.EnumerateObject().Select(p => new ConfirmDetail(p.Name, p.Value.ToString())) : []])
                { Brief = Brief(plugin, t.Name, a, T) },
            });
        }
    }

    /// <summary>
    /// 确认提示条的摘要：对象、收件人和数量放在前面，不能只在详情中看到。第一行是功能和对象，第二行是其余的参数和插件名称。
    /// </summary>
    internal static ConfirmBrief Brief(string plugin, string tool, JsonElement args, ITextCatalog text)
    {
        static bool About(string name) => new[] { "to", "cc", "bcc" }.Contains(name.ToLowerInvariant())
            || new[] { "recipient", "email", "address", "channel", "target", "path", "file", "folder", "name", "title", "subject", "id", "url", "user", "收件", "对象", "路径", "文件", "名称", "标题", "联系人" }.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase));
        static string Value(JsonElement v) => (v.ValueKind == JsonValueKind.Array ? string.Join("、", v.EnumerateArray().Select(x => x.ToString())) : v.ToString()).ReplaceLineEndings(" ");
        var all = args.ValueKind == JsonValueKind.Object ? args.EnumerateObject().ToList() : [];
        var main = all.Where(x => About(x.Name)).ToList();
        if (main.Count == 0) main = [.. all.Take(1)];
        int many = main.Where(x => x.Value.ValueKind == JsonValueKind.Array).Select(x => x.Value.GetArrayLength()).DefaultIfEmpty(0).Max();
        return new(tool, string.Join("，", main.Select(x => Value(x.Value))), many > 1 ? text.Format("core.brief.items", many) : "",
            string.Join(" · ", all.Except(main).Select(x => $"{x.Name}：{Value(x.Value)}").Append(plugin)));
    }

    private async Task<ToolResult> CallAsync(Entry e, PluginTool t, JsonElement args, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
        limit.CancelAfter(_callTimeout);
        try
        {
            PluginConnection c;
            await e.Lock.WaitAsync(limit.Token).ConfigureAwait(false);
            try
            {
                if (!e.Record.Enabled) return ToolResult.Fail(ResultCode.Error, T["plug.off"]);
                c = await ConnectAsync(e, limit.Token).ConfigureAwait(false);
            }
            finally { e.Lock.Release(); Raise(); }
            // 出错后不自动重试：不知道写入有没有生效
            return await c.CallAsync(t.Name, args, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return ToolResult.Fail(ResultCode.Error, T["plug.timeout"]); }
        catch (PluginException x) { return ToolResult.Fail(ResultCode.Error, x.Message); }
        catch (Exception x) when (PluginConnection.IsFault(x)) { return ToolResult.Fail(ResultCode.Error, T.Format("plug.call_failed", PluginConnection.Brief(x))); }
    }

    public async ValueTask DisposeAsync()
    {
        _closing.Cancel();
        _window?.Close();
        List<PluginConnection> open;
        lock (_entries) open = [.. _entries.Select(e => e.Connection).OfType<PluginConnection>()];
        await Task.WhenAll(open.Select(c => c.DisposeAsync().AsTask())).ConfigureAwait(false);
        _http.Dispose();
        _registry.Dispose();
    }
}
