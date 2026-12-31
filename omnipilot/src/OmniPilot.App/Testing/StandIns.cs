using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using Microsoft.Win32;
using OmniPilot.Assist;
using OmniPilot.Assist.Voice;
using OmniPilot.Core;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using OmniPilot.Engine;
using OmniPilot.Engine.Direct;
using OmniPilot.Engine.Secrets;
using OmniPilot.Engine.Sources;

namespace OmniPilot.App.Testing;

/// <summary>替身配置文件。写错的项目名会被拒绝，不会悄悄改用真实的服务。</summary>
internal sealed record StandInConfig
{
    /// <summary>记录文件，不填时为数据文件夹中的 standins.jsonl。</summary>
    public string? Record { get; init; }
    /// <summary>命令文件，不填时为数据文件夹中的 standins.commands.jsonl。</summary>
    public string? Control { get; init; }
    /// <summary>模拟 API 的地址，只接受本机；后面加上 openai/、claude/、qwen/ 或 deepseek/。不填时不连接任何 API。</summary>
    public string? Api { get; init; }
    /// <summary>开始时的时间；不填时为现在。</summary>
    public DateTimeOffset? Time { get; init; }
    /// <summary>real（默认）或 record：打开软件和文件时是否只写记录。</summary>
    public string Open { get; init; } = "real";
    public VoicePart Voice { get; init; } = new();
    public SpeechPart Speech { get; init; } = new();
    public ProgramPart? Codex { get; init; }
    public ProgramPart? Claude { get; init; }

    /// <summary>Local 为 true：这台电脑装有 Windows 语音识别，语音服务不能用时改由本机识别。Offline 和 Refuse 一起写：原因是断网，会自己恢复。</summary>
    internal sealed record VoicePart { public bool Microphone { get; init; } = true; public string? Wav { get; init; } public string Refuse { get; init; } = ""; public bool Offline { get; init; } public bool Local { get; init; } }
    internal sealed record SpeechPart { public int MsPerChar { get; init; } = 60; public string Result { get; init; } = "finished"; }
    /// <summary>
    /// Missing 为 true：这台电脑上没有安装它，自动查找也找不到；仍然可以在设置中选择一个位置。
    /// Store 和 Missing 一起写，只用于 Codex：只装了微软商店版。写 real 时查询这台电脑真实的商店版，并检查真实的签名；否则是一个 JSON 文件，内容为 [{"full_name":"…","folder":"…"}]，每次查找都重新读取，不检查签名。
    /// </summary>
    internal sealed record ProgramPart { public bool Missing { get; init; } public string? Store { get; init; } public string? Path { get; init; } public Dictionary<string, string?>? Env { get; init; } }
}

/// <summary>
/// 测试用的替身。只有命令行写明了 --data，并用 --stand-ins 指向配置文件时才启用；没有 --data 时忽略并写日志。
/// 启用后：网址、关机、重启、音量、朗读和语音都只写记录，API 只连接本机；锁屏、断开、解锁、说话和时间由命令文件触发。
/// </summary>
internal sealed class StandIns : IDisposable
{
    public const string Argument = "--stand-ins";
    /// <summary>没有填写模拟 API 时使用，本机的这个端口没有服务，请求不会离开电脑。</summary>
    private static readonly Uri Nowhere = new("http://127.0.0.1:9/");

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };

    private readonly StandInConfig _config;
    private readonly string _record, _control;
    /// <summary>有来源写了 missing 时，只在这个空的位置中查找，不会找到这台电脑上真实的程序。</summary>
    private readonly ProgramPlaces? _nothing;
    private readonly object _file = new();
    private readonly SessionFeed _sessions = new();
    /// <summary>只写记录时使用；真的打开时为 null，用真实的窗口。</summary>
    private readonly RecordedDesk? _desk;
    private readonly ShiftedTime _time;
    private readonly SpeakerStandIn _speaker;
    private readonly VoiceStandIn _voice;
    private readonly Uri? _api;
    private readonly CancellationTokenSource _end = new();

    /// <summary>
    /// 命令行没有写替身时，两项都为 null。Problem 不为空时不能启动：配置写错了，继续运行会用到真实的服务。
    /// Ignored 为 true 表示写了替身但没有写 --data。
    /// </summary>
    public static (StandInConfig? Config, string Problem, bool Ignored) Read(string[] args)
    {
        int i = Array.IndexOf(args, Argument);
        if (i < 0) return (null, "", false);
        // 环境变量指定的数据文件夹不算“明确写了”
        if (Array.IndexOf(args, "--data") is not (>= 0 and var d) || d + 1 >= args.Length || args[d + 1].StartsWith("--", StringComparison.Ordinal)) return (null, "", true);
        if (i + 1 >= args.Length) return (null, Argument + " 后面要写配置文件", false);
        try
        {
            var c = JsonSerializer.Deserialize<StandInConfig>(File.ReadAllText(args[i + 1]), Json) ?? throw new JsonException("内容是空的");
            if (c.Api is not null && !IsLocal(c.Api)) return (null, "api 只能是 http://127.0.0.1 或 http://localhost 开头的地址", false);
            if (c.Open is not ("real" or "record")) return (null, "open 只能是 real 或 record", false);
            if (c.Speech.Result is not ("finished" or "no_voice" or "no_device")) return (null, "speech.result 只能是 finished、no_voice 或 no_device", false);
            if (new[] { c.Codex, c.Claude }.Any(p => p is { Missing: true, Path: not null })) return (null, "codex 和 claude 中的 missing 和 path 不能同时写", false);
            if (c.Codex is { Store: not null, Missing: false } || c.Claude?.Store is not null) return (null, "store 只能写在 codex 中，并且要写 missing: true", false);
            if (c.Voice.Wav is { } wav && !File.Exists(wav)) return (null, "没有找到 voice.wav 指定的文件", false);
            return (c, "", false);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ArgumentException) { return (null, "不能读取替身配置：" + e.Message, false); }
    }

    internal static bool IsLocal(string address) => Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
        && u.Host is "127.0.0.1" or "localhost" && u.UserInfo.Length == 0 && u.Query.Length == 0 && u.Fragment.Length == 0;

    public StandIns(StandInConfig config, string dataDir, Dispatcher ui)
    {
        _config = config;
        if (config.Codex is { Missing: true } || config.Claude is { Missing: true })
        {
            string None(string name) => Path.Combine(dataDir, "none", name);
            _nothing = new(None("L"), None("R"), None("P"), "");
            if (config.Codex?.Store is { } store)
                _nothing = store == "real" ? _nothing with { Store = ProgramPlaces.Current.Store }
                    : _nothing with { Store = prefix => [.. JsonSerializer.Deserialize<StorePackage[]>(File.ReadAllText(store), Json)!.Where(p => p.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))], Publisher = _ => "OpenAI" };
        }
        Directory.CreateDirectory(dataDir);
        (_record, _control) = (config.Record ?? Path.Combine(dataDir, "standins.jsonl"), config.Control ?? Path.Combine(dataDir, "standins.commands.jsonl"));
        _api = config.Api is { } a ? new Uri(a.TrimEnd('/') + "/") : null;
        _time = new(config.Time is { } t ? t - DateTimeOffset.UtcNow : TimeSpan.Zero);
        _desk = config.Open == "record" ? new(_sessions) : null;
        _speaker = new(Write) { MsPerChar = config.Speech.MsPerChar, Result = config.Speech.Result };
        // %noloop：文件只播放一遍，之后安静
        var ears = config.Voice.Wav is { } wav ? new WebVoicePage(ui, Path.Combine(dataDir, "webview"), $"--use-fake-device-for-media-stream --use-fake-ui-for-media-stream --use-file-for-fake-audio-capture=\"{Path.GetFullPath(wav)}%noloop\"") : null;
        _voice = new(Write, ears) { HasMicrophone = config.Voice.Microphone, Refuse = config.Voice.Refuse, Offline = config.Voice.Offline, LocalRecognizer = config.Voice.Local, MsPerChar = config.Speech.MsPerChar };
    }

    // ---------- 交给各模块 ----------

    public CoreOptions Core(string dataDir) => new() { DataDir = dataDir, Sessions = _sessions };

    public EngineOptions Engine(IKeyVault vault) => new()
    {
        Vault = vault, Time = _time, ApiBase = p => new(_api ?? Nowhere, p + "/"),
        Places = _nothing, CodexPath = _config.Codex?.Path, CodexEnv = _config.Codex?.Env, ClaudePath = _config.Claude?.Path, ClaudeEnv = _config.Claude?.Env,
        Launcher = new Recorder(this, _config.Open == "record"), Power = new Recorder(this, true), Volume = new Recorder(this, true), Desk = _desk,
    };

    public AssistOptions Assist() => new() { Time = _time, Speaker = _speaker, Page = _voice, ApiBase = _api is null ? null : new(_api, "openai/"), Sessions = _sessions };

    // ---------- 记录 ----------

    /// <summary>一行一条 JSON：at（时间）、ms（毫秒计数，用来算间隔）、kind 和各自的内容。</summary>
    internal void Write(string kind, object data)
    {
        var line = new Dictionary<string, object?> { ["at"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"), ["ms"] = Environment.TickCount64, ["kind"] = kind };
        foreach (var p in JsonSerializer.SerializeToElement(data, Json).EnumerateObject()) line[p.Name] = p.Value;
        var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(line, Json) + "\n");
        lock (_file)
        {
            using var f = new FileStream(_record, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            f.Write(bytes);
        }
    }

    // ---------- 命令 ----------

    private sealed record Command
    {
        public string Do { get; init; } = "";
        public string Text { get; init; } = "";
        public bool Done { get; init; } = true;
        public bool Delegate { get; init; } = true;
        /// <summary>说完以后，定稿和转交过多少毫秒才到。</summary>
        public int FinalDelay { get; init; }
        public int DelegateDelay { get; init; }
        /// <summary>语音服务改写过的转交内容。</summary>
        public string? DelegateText { get; init; }
        public bool On { get; init; } = true;
        public bool Offline { get; init; }
        public double Value { get; init; }
        public DateTimeOffset? Time { get; init; }
        public string? Result { get; init; }
        public int? MsPerChar { get; init; }
    }

    private SourceHealth? _codex;

    /// <summary>开始读命令文件。只处理启动以后写进去的行。</summary>
    public void Start(OmniPilot.Engine.Quota.SourceRouter router)
    {
        router.Changed += () =>
        {
            if (router.Health(SourceIds.Codex) is not { } h || ReferenceEquals(Interlocked.Exchange(ref _codex, h), h)) return;
            Write("codex", new { ready = h.Ready, problem = h.Problem?.ToString() ?? "", program = h.Program, message = h.Message });
        };
        CoreLog.Info("使用测试替身");
        long at = File.Exists(_control) ? new FileInfo(_control).Length : 0;
        Write("ready", new { control = _control, api = _api?.ToString() ?? "", open = _config.Open, wav = _config.Voice.Wav is not null, admin = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator) });
        _ = Task.Run(async () =>
        {
            var pending = new List<byte>();
            while (!_end.IsCancellationRequested)
            {
                try
                {
                    if (File.Exists(_control))
                    {
                        using var f = new FileStream(_control, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        f.Position = Math.Min(at, f.Length);
                        var more = new byte[f.Length - f.Position];
                        f.ReadExactly(more);
                        at = f.Position;
                        foreach (var b in more)
                        {
                            if (b != '\n') { pending.Add(b); continue; }
                            var line = System.Text.Encoding.UTF8.GetString([.. pending]).Trim().TrimStart('\ufeff');
                            pending.Clear();
                            if (line.Length > 0) await RunAsync(line).ConfigureAwait(false);
                        }
                    }
                    await Task.Delay(50, _end.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (IOException) { await Task.Delay(100).ConfigureAwait(false); } // 测试正在写
            }
        });
    }

    internal async Task RunAsync(string line)
    {
        try
        {
            var c = JsonSerializer.Deserialize<Command>(line, Json)!;
            Write("command", new { line });
            switch (c.Do)
            {
                case "lock": _sessions.Raise(SessionSwitchReason.SessionLock); break;
                case "disconnect": _sessions.Raise(SessionSwitchReason.RemoteDisconnect); break;
                case "unlock": _sessions.Raise(SessionSwitchReason.SessionUnlock); break;
                case "hear": await _voice.HearAsync(c.Text, c.Done, c.Delegate, c.FinalDelay > 0 || c.DelegateDelay > 0 || c.DelegateText is not null ? new(c.FinalDelay, c.DelegateDelay, c.DelegateText) : null).ConfigureAwait(false); break;
                case "sound": _voice.Sound(c.On); break;
                case "barge": _voice.Barge(); break;
                case "reply": _voice.Reply(c.Text); break;
                case "seconds": _voice.Seconds(c.Value); break;
                case "microphone": _voice.HasMicrophone = c.On; if (!c.On) _voice.Microphone(true); break;
                case "refuse": (_voice.Refuse, _voice.Offline) = (c.Text, c.Offline); break;
                case "speech":
                    if (c.Result is { } r) _speaker.Result = r;
                    if (c.MsPerChar is { } n) _speaker.MsPerChar = _voice.MsPerChar = n;
                    break;
                case "time":
                    _time.Shift = c.Time is { } t ? t - DateTimeOffset.UtcNow : _time.Shift + TimeSpan.FromSeconds(c.Value);
                    Write("time", new { now = _time.GetUtcNow() });
                    break;
                default: throw new JsonException("没有这个命令：" + c.Do);
            }
        }
        catch (JsonException e) { Write("command_error", new { line, error = e.Message }); }
    }

    public void Dispose() { _end.Cancel(); Write("exit", new { }); }

    // ---------- 只写记录的替身 ----------

    private sealed class Recorder(StandIns owner, bool only) : ILauncher, IPowerControl, IVolume
    {
        private readonly ILauncher _real = new ShellLauncher();
        private int _level = 50;
        private bool _muted;

        public int Url(string url) { owner.Write("url", new { url }); return 0; }
        public int App(AppEntry app) { owner.Write("app", new { name = app.Name }); return only ? 0 : _real.App(app); }
        public int File(string path) { owner.Write("file", new { path }); return only ? 0 : _real.File(path); }
        public void ShutDown() => owner.Write("shutdown", new { });
        public void Restart() => owner.Write("restart", new { });
        public int Level { get => _level; set { _level = Math.Clamp(value, 0, 100); owner.Write("volume", new { level = _level }); } }
        public bool Muted { get => _muted; set { _muted = value; owner.Write("volume", new { muted = value }); } }
    }
}

/// <summary>
/// 打开软件和文件只写记录时使用的桌面：什么都没有真的打开，所以一直没有窗口，也不读取这台电脑上真实的窗口和网址。
/// 能不能操作只看命令文件中的锁屏、断开和解锁，和这台电脑当时有没有锁屏无关。
/// </summary>
internal sealed class RecordedDesk : IWindowDesk
{
    private volatile bool _available = true;

    public RecordedDesk(SessionFeed sessions) => sessions.Switched += r => _available = r switch
    {
        SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect => false,
        SessionSwitchReason.SessionUnlock or SessionSwitchReason.RemoteConnect or SessionSwitchReason.ConsoleConnect => true,
        _ => _available,
    };

    public bool Available => _available;
    public IReadOnlyList<WindowRef> All() => [];
    public WindowRef? Foreground() => null;
    public bool Activate(WindowRef w, CancellationToken ct) => false;
    public bool InFront(WindowRef w) => false;
    public Task<string?> UrlAsync(WindowRef w, CancellationToken ct) => Task.FromResult<string?>(null);
    public bool IsForbidden(WindowRef w, string? url) => false;
    public bool StartedBy(int pid, int root) => false;
    public bool Running(int pid) => false;
    public string? AppId(int pid) => null;
    public WindowRef? Current() => null;
    public WindowRef? Notes() => null;
    public void Note(WindowRef w) { }
    public IReadOnlyList<string> Folders(WindowRef w) => [];
    public Task<bool> SelectTabAsync(WindowRef w, IReadOnlyList<string> names, CancellationToken ct) => Task.FromResult(false);
}

/// <summary>比真实时间快或慢一段的时钟。定时器仍按真实时间走。</summary>
internal sealed class ShiftedTime(TimeSpan shift) : TimeProvider
{
    private long _shift = shift.Ticks;
    public TimeSpan Shift { get => new(Interlocked.Read(ref _shift)); set => Interlocked.Exchange(ref _shift, value.Ticks); }
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Shift;
}
