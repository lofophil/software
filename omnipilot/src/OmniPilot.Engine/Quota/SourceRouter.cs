using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Secrets;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Engine.Quota;

public enum WaitReason
{
    /// <summary>没有填写 API 密钥。</summary>
    NoKey,
    /// <summary>设置中关闭了“用完后改用 API”。</summary>
    ApiOff,
}

/// <summary>
/// Selected 是用户选择的来源；Active 是现在实际使用的来源，空白表示要等额度重置或填写密钥。
/// </summary>
public sealed record RouteState(string Selected, string Active, bool Backup, WaitReason? Waiting, DateTimeOffset? ResetsAt)
{
    /// <summary>额度还有，只是到了用户设置的保留比例。</summary>
    public bool Reserved { get; init; }
    /// <summary>切换和等待时的文字键：用完和到保留比例分开说。</summary>
    public string TextKey(string name) => "engine.switch." + name + (Reserved ? "_reserve" : "");
}

/// <summary>
/// 选择来源。只有订阅额度用完或到了保留线才改用 API，重置后读到额度恢复才切回；登录失效、断网等故障不切换。
/// </summary>
public sealed class SourceRouter : IAsyncDisposable
{
    private static readonly TimeSpan AfterReset = TimeSpan.FromMinutes(1), Unknown = TimeSpan.FromMinutes(10), Again = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, IModelSource> _sources;
    private readonly ISettings _settings;
    private readonly IKeyVault _vault;
    private readonly INotifier _notifier;
    private readonly ITextCatalog _text;
    private readonly TimeProvider _time;
    private readonly ITimer _timer;
    private readonly object _lock = new();
    private readonly Dictionary<string, long> _exhausted; // 重置时间（unix 秒），0 表示不知道
    private readonly Dictionary<string, DateTimeOffset> _next = [];
    private readonly Dictionary<string, SourceHealth> _health = [];
    private readonly Dictionary<string, int> _hits = []; // 对方回答“用完”的次数，用来认出更早开始的检查
    private RouteState _last;
    private int _checking;

    /// <summary>来源、额度或状态有变化。可能在任意线程触发。</summary>
    public event Action? Changed;

    public SourceRouter(IEnumerable<IModelSource> sources, ISettings settings, IKeyVault vault, INotifier notifier, ITextCatalog text, TimeProvider time)
    {
        (_settings, _vault, _notifier, _text, _time) = (settings, vault, notifier, text, time);
        _sources = sources.ToDictionary(s => s.Id);
        _exhausted = settings.Get(EngineKeys.Exhausted, new Dictionary<string, long>());
        _last = State;
        foreach (var s in _sources.Values.OfType<ISubscriptionSource>()) s.LimitsChanged += Refresh;
        settings.Changed += k => { if (k.StartsWith("engine.", StringComparison.Ordinal) && k is not (EngineKeys.Exhausted or EngineKeys.Accounts)) Refresh(true); };
        vault.Changed += () =>
        {
            // 换了密钥，原来的“密钥不对”不再算数
            lock (_lock) foreach (var id in SourceIds.Apis) if (_health.GetValueOrDefault(id)?.Problem == FailKind.BadKey) _health.Remove(id);
            Refresh(true);
        };
        _timer = time.CreateTimer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    public IModelSource Get(string id) => _sources[id];
    public IReadOnlyCollection<IModelSource> All => _sources.Values;
    public IReadOnlyList<LimitWindow> Limits(string id) => _sources.GetValueOrDefault(id) is ISubscriptionSource s ? s.Limits : [];
    /// <summary>最近一次检查的结果；没有检查过时为 null。</summary>
    public SourceHealth? Health(string id) { lock (_lock) return _health.GetValueOrDefault(id); }

    /// <summary>
    /// 现在能不能用模型，按最近一次检查和使用的结果；没有检查过时先当作能用。不能用时，固定操作仍然可以执行，语音模块据此改用本机识别。改变时触发 Changed。
    /// </summary>
    public bool Usable => State.Active is { Length: > 0 } a && !(Health(a) is { Ready: false, Problem: { } p } && IsLasting(p));

    /// <summary>不会自己恢复的故障，要用户安装、登录或填写密钥。断网和限流不算。</summary>
    internal static bool IsLasting(FailKind k) => k is FailKind.NotFound or FailKind.LoginExpired or FailKind.Incompatible or FailKind.Crashed or FailKind.BadKey;

    private double Reserve => Math.Clamp(_settings.Get(EngineKeys.Reserve, 0.0), 0, 100);

    private string Api
    {
        get { var id = "api:" + _settings.Get(EngineKeys.ApiProvider, "openai"); return SourceIds.Apis.Contains(id) ? id : SourceIds.OpenAi; }
    }

    private bool HasKey(string api)
    {
        try { return _vault.Has(api[4..]); }
        catch (System.ComponentModel.Win32Exception e) { CoreLog.Error("不能读取凭据管理器", e); return false; }
    }

    /// <summary>用完时返回 true。到保留线也算用完。</summary>
    private bool IsExhausted(string id, out DateTimeOffset? resetsAt) => IsExhausted(id, out resetsAt, out _);

    private bool IsExhausted(string id, out DateTimeOffset? resetsAt, out bool reserved)
    {
        (resetsAt, reserved) = (null, false);
        var low = Limits(id).Where(l => l.RemainingPercent <= Reserve).ToList();
        lock (_lock)
        {
            if (_exhausted.TryGetValue(id, out var at)) resetsAt = at > 0 ? DateTimeOffset.FromUnixTimeSeconds(at) : null;
            else if (low.Count == 0) return false;
            else reserved = low.All(l => l.RemainingPercent > 0);
        }
        if (low.Max(l => l.ResetsAt) is { } later && (resetsAt is null || later > resetsAt)) resetsAt = later;
        return true;
    }

    public RouteState State
    {
        get
        {
            var sel = _settings.Get(EngineKeys.Source, SourceIds.Codex);
            var api = Api;
            if (sel == "api") return HasKey(api) ? new(sel, api, false, null, null) : new(sel, "", false, WaitReason.NoKey, null);
            if (!SourceIds.Subscriptions.Contains(sel)) sel = SourceIds.Codex;
            if (!IsExhausted(sel, out var resets, out var reserved)) return new(sel, sel, false, null, null);
            if (!_settings.Get(EngineKeys.ApiEnabled, true)) return new(sel, "", true, WaitReason.ApiOff, resets) { Reserved = reserved };
            return (HasKey(api) ? new RouteState(sel, api, true, null, resets) : new(sel, "", true, WaitReason.NoKey, resets)) with { Reserved = reserved };
        }
    }

    /// <summary>对方明确回答额度用完。</summary>
    public void Exhausted(string id, DateTimeOffset? resetsAt)
    {
        lock (_lock)
        {
            _exhausted[id] = resetsAt?.ToUnixTimeSeconds() ?? 0;
            _hits[id] = _hits.GetValueOrDefault(id) + 1;
            _next.Remove(id);
        }
        Save();
        Refresh();
    }

    private void Save()
    {
        Dictionary<string, long> copy;
        lock (_lock) copy = new(_exhausted);
        _settings.Set(EngineKeys.Exhausted, copy);
    }

    private void Refresh() => Refresh(false);

    private void Refresh(bool byUser)
    {
        RouteState old, now = State;
        lock (_lock) (old, _last) = (_last, now);
        // 用户自己改的设置不用再提示
        if (!byUser && old.Selected == now.Selected && (old.Active != now.Active || old.Waiting != now.Waiting))
        {
            var name = Name(now.Selected);
            var at = now.ResetsAt is { } t ? _text.Format("engine.switch.at", TimeZoneInfo.ConvertTime(t, _time.LocalTimeZone).ToString("MM-dd HH:mm")) : _text["engine.switch.unknown"];
            if (now.Backup && now.Active.Length > 0) Tell(_text.Format(now.TextKey("title"), Name(now.Active)), _text.Format(now.TextKey("text"), name, Name(now.Active), at) + (_text.Language == "en" ? " " : "") + Limits());
            else if (now.Waiting is { } w) Tell(_text.Format(now.TextKey("wait_title"), name), _text.Format(now.TextKey(w == WaitReason.NoKey ? "no_key" : "api_off"), name, at));
            else if (old.Backup) Tell(_text.Format("engine.switch.back_title", name), _text.Format("engine.switch.back", name));
        }
        Changed?.Invoke();
    }

    /// <summary>改用 API 后会收费，所以写明现在的两个上限。</summary>
    private string Limits()
    {
        string Show(string key, double def) => _settings.Get(key, def) is > 0 and var v ? "$" + v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : _text["engine.switch.no_limit"];
        return _text.Format("engine.switch.limits", Show(EngineKeys.LimitTask, 1), Show(EngineKeys.LimitDay, 5));
    }

    /// <summary>没有任务编号、也没有按钮的 Info 通知：正在操作时也会显示在浮标的小条上，不弹出卡片。</summary>
    private void Tell(string title, string text) => _notifier.Show(new(NoticeKind.Info, title, text, [], []));

    public string Name(string id) => NameOf(id, k => _text[k]);
    public static string NameOf(string id, Func<string, string> text) => id switch
    {
        SourceIds.Codex => "Codex", SourceIds.ClaudeCode => "Claude Code", SourceIds.OpenAi => "OpenAI API", SourceIds.Claude => "Claude API",
        SourceIds.Qwen => text("engine.name.qwen"), SourceIds.DeepSeek => "DeepSeek API", _ => id,
    };

    /// <summary>
    /// 检查一个来源并保存结果。用户点“重新检查”时 byUser 为 true，之前记下的“额度用完”按这次读到的额度更新；
    /// 自动检查只更新上次运行留下的记录，不推翻对方这次运行中刚给出的回答。
    /// </summary>
    public async Task<SourceHealth> CheckAsync(string id, CancellationToken ct, bool byUser = false)
    {
        int hits = 0;
        if (byUser)
        {
            lock (_lock) hits = _hits.GetValueOrDefault(id);
            (_sources[id] as ISubscriptionSource)?.Renew();
        }
        var h = await _sources[id].CheckAsync(ct).ConfigureAwait(false);
        lock (_lock) _health[id] = h;
        if (h.Ready && h.AccountKey.Length > 0) NoteAccount(id, h.AccountKey);
        if (h.Ready && _sources[id] is ISubscriptionSource s && s.HasRoom(Reserve) is { } room) Update(id, room, hits);
        Changed?.Invoke();
        return h;
    }

    /// <summary>换了账号：原来那个账号的“额度用完”和它无关。</summary>
    private void NoteAccount(string id, string key)
    {
        bool cleared;
        lock (_lock)
        {
            var known = _settings.Get(EngineKeys.Accounts, new Dictionary<string, string>());
            if (known.GetValueOrDefault(id) == key) return;
            cleared = known.ContainsKey(id) && _exhausted.Remove(id);
            if (cleared) _next.Remove(id);
            _settings.Set(EngineKeys.Accounts, new Dictionary<string, string>(known) { [id] = key });
        }
        if (!cleared) return;
        CoreLog.Info(id + " 换了账号，不沿用原来的额度状态");
        Save();
        Refresh();
    }

    private void Update(string id, bool room, int hits)
    {
        // 仍然用完时，等到新的重置时间，不沿用原来的
        var resets = Limits(id).Where(l => l.RemainingPercent <= Reserve).Max(l => l.ResetsAt)?.ToUnixTimeSeconds();
        lock (_lock)
        {
            if (_hits.GetValueOrDefault(id) != hits) return; // 检查期间刚用完，读到的可能是用完以前的额度
            if (!_exhausted.TryGetValue(id, out var old) || !room && (resets is null || resets == old)) return;
            if (room) _exhausted.Remove(id); else _exhausted[id] = resets!.Value;
            _next.Remove(id);
        }
        if (room) CoreLog.Info(id + " 重新检查后额度可用");
        Save();
        Refresh();
    }

    public void NoteProblem(string id, FailKind kind, string message)
    {
        // 套餐和模型名单仍然是上次读到的
        lock (_lock) _health[id] = (_health.GetValueOrDefault(id) ?? SourceHealth.Bad(kind, message)) with { Ready = false, Problem = kind, Message = message };
        Changed?.Invoke();
    }

    public void NoteWorking(string id)
    {
        lock (_lock)
        {
            // 程序更新后，来源可能已经自己换用新的一份
            var program = (_sources[id] as ISubscriptionSource)?.Program ?? "";
            if (_health.TryGetValue(id, out var h) && h.Ready && (program.Length == 0 || program == h.Program)) return;
            _health[id] = (h ?? new(true, null, "")) with { Ready = true, Problem = null, Message = "", Program = program.Length > 0 ? program : h?.Program ?? "" };
        }
        Changed?.Invoke();
    }

    /// <summary>到重置时间后 1 分钟读一次额度；不发送模型请求。</summary>
    internal async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            foreach (var s in _sources.Values.OfType<ISubscriptionSource>())
            {
                if (!IsExhausted(s.Id, out var resets)) continue;
                var now = _time.GetUtcNow();
                lock (_lock)
                {
                    if (!_next.TryGetValue(s.Id, out var due)) _next[s.Id] = due = resets is { } r ? r + AfterReset : now + Unknown;
                    if (now < due) continue;
                    _next[s.Id] = now + Again;
                }
                if (!await s.HasRecoveredAsync(Reserve, resets, CancellationToken.None).ConfigureAwait(false))
                {
                    // 对方给出了新的重置时间，例如 5 小时额度恢复了，但每周额度用完
                    if (IsExhausted(s.Id, out var later) && later > now) lock (_lock) _next[s.Id] = later.Value + AfterReset;
                    continue;
                }
                lock (_lock) { _exhausted.Remove(s.Id); _next.Remove(s.Id); }
                CoreLog.Info(s.Id + " 额度已恢复");
                Save();
                Refresh();
            }
        }
        catch (Exception e) { CoreLog.Error("检查额度出错", e); }
        finally { Volatile.Write(ref _checking, 0); }
    }

    public async ValueTask DisposeAsync()
    {
        await _timer.DisposeAsync().ConfigureAwait(false);
        foreach (var s in _sources.Values) await s.DisposeAsync().ConfigureAwait(false);
    }
}
