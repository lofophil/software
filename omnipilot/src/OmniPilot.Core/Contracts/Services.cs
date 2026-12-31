using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace OmniPilot.Core.Contracts;

public static class CoreJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };
}

// ---------- 确认 ----------

public sealed record ConfirmDetail(string Label, string Text);

/// <summary>Danger=true 时用红色确认卡，否则用普通确认卡。</summary>
public sealed record ConfirmRequest(string Id, long TaskId, bool Danger, string Title, string Where,
    IReadOnlyList<ConfirmDetail> Items, string Note, string ConfirmText, string CancelText, nint TargetWindow = 0)
{
    /// <summary>小提示条上的两行；不填时用 Title 和第一项内容。</summary>
    public ConfirmBrief? Brief { get; init; }
    /// <summary>要点击的位置，提示条不能挡住。</summary>
    public Screen.PixelPoint? Point { get; init; }
}

/// <summary>
/// 确认提示条的摘要。第一行：Action（做什么，例如“删除”）+ Object（对象）+ Tail（例如“等 3 项”）；第二行 Detail，例如收件人。
/// 太长时只省略 Object 和 Detail 的中间，完整内容在“详情”里。
/// </summary>
public sealed record ConfirmBrief(string Action, string Object = "", string Tail = "", string Detail = "");

public enum ConfirmAnswer { Approved, Denied, TimedOut, StopTask }
public enum ConfirmBy { None, Mouse, Keyboard, Voice }
public sealed record ConfirmResult(ConfirmAnswer Answer, ConfirmBy By);

public interface IConfirmPrompt
{
    Task<ConfirmResult> AskAsync(ConfirmRequest r, CancellationToken ct);
}

/// <summary>一句已经说完的话。StartedAt 用来排除确认卡出现之前说的话。</summary>
public sealed record VoicePhrase(string Text, DateTimeOffset StartedAt, bool Final, bool FromMicrophone);

/// <summary>NotForCard：没有确认卡，或这句话不能用来回答（例如确认卡出现之前说的）；Answered：已经回答；Unclear：不是明确的同意或取消，没有执行，卡片还在等。</summary>
public enum VoiceOffer { NotForCard, Answered, Unclear }

/// <summary>语音确认：危险操作也可以用语音确认。</summary>
public interface IVoiceConfirm
{
    /// <summary>现在是否有确认卡在等待回答。</summary>
    bool Waiting { get; }
    /// <summary>
    /// 语音模块把每句说完的话先交给这里。不是 NotForCard 时，不要再当作新要求。
    /// 任何肯定或否定的说法都可以，规则见 ConfirmWords；软件自己播放的声音必须填 FromMicrophone=false。
    /// </summary>
    VoiceOffer Offer(VoicePhrase phrase);
    /// <summary>正在等待的确认卡的编号，没有时为空。</summary>
    string Card { get; }
}

// ---------- 停止 ----------

public enum StopReason { StopButton, EscTwice, UserMouse, SessionLocked, SessionDisconnected, AppError, AppExit }

public interface IStopSignal
{
    /// <summary>屏幕操作用的取消令牌。停止后，下一次 Arm 会换成新的。</summary>
    CancellationToken ScreenToken { get; }
    /// <summary>停止全部屏幕操作并释放按键。不影响后台解题和对话。</summary>
    void Stop(StopReason r);
    /// <summary>停止后触发，引擎在这里发送 turn/interrupt。可能在任意线程触发。</summary>
    event Action<StopReason>? Stopped;
    /// <summary>只在用户提出新要求、点“继续”或“再试一次”时调用；被停止的任务不能自己恢复。</summary>
    void Arm(long taskId);
    bool IsBlocked(long taskId);
    /// <summary>
    /// 屏幕任务进行期间持有（包括等待模型回答时），用户移动鼠标就会停止。
    /// act 会自动持有；引擎在整轮屏幕任务中也应持有，后台解题不要持有。
    /// </summary>
    IDisposable BeginOperation();
}

// ---------- 界面入口、设置、文字、通知、感知状态 ----------

/// <summary>主界面左侧的入口。TextKey 是文字键，Icon 是 20×20 的路径数据，Open 在界面线程调用。</summary>
public sealed record UiEntry(string Id, string TextKey, string Icon, int Order, Action Open);

public interface IUiRegistry
{
    void Add(UiEntry e);
    IReadOnlyList<UiEntry> Entries { get; }
    event Action? Changed;
}

public interface ISettings
{
    T Get<T>(string key, T def);
    void Set<T>(string key, T v);
    event Action<string>? Changed;
}

/// <summary>Core 使用的设置键。其他模块用自己的前缀，如 engine.、assist.、app.。</summary>
public static class SettingKeys
{
    public const string Permission = "core.permission";
    /// <summary>屏幕权限：没有问过时没有这一项，允许为 allow，关闭为 off。请用 CoreServices.SetScreenAccess 修改。</summary>
    public const string Screen = "core.screen_access";
    public const string Language = "core.language";
    public const string Theme = "core.theme";
}

public interface ITextCatalog
{
    /// <summary>dict 是只含字符串的 ResourceDictionary（XAML）。lang 为 zh 或 en。</summary>
    void AddDictionary(string lang, Uri dict);
    void AddDictionary(string lang, IReadOnlyDictionary<string, string> dict);
    string this[string key] { get; }
    string Format(string key, params object?[] args);
    /// <summary>shown 是切换语言前已经显示的文字，返回现在语言中的同一句。不是文字表里的内容（例如用户或模型写的话）原样返回。</summary>
    string Again(string shown);
    string Language { get; set; }
    event Action? Changed;
}

public sealed record NoticeAction(string Id, string Text, Action Run, bool Primary = false);
public enum NoticeKind { Info, Warning, Danger }
public sealed record Notice(NoticeKind Kind, string Title, string Text, IReadOnlyList<string> Lines,
    IReadOnlyList<NoticeAction> Actions, long TaskId = 0);

public interface INotifier { void Show(Notice n); }

public interface ISensing
{
    void Set(bool seeing, string? window, bool hearing, bool uploading);
    /// <summary>只改“看屏幕”部分，由 Core 使用。</summary>
    void SetSeeing(bool seeing, string? window);
    /// <summary>只改“听声音”部分，由语音模块使用。</summary>
    void SetHearing(bool hearing, bool uploading);
    SensingState State { get; }
    event Action<SensingState>? Changed;
}
public sealed record SensingState(bool Seeing, string? Window, bool Hearing, bool Uploading);

// ---------- 可疑文字 ----------

/// <summary>要检查的一段文字，例如一个控件的名称。Joins 表示它接着上一段，中间没有别的内容，例如网页中分成几行的正文。</summary>
public readonly record struct TextPart(string Text, bool Joins = false);

public interface IInjectionGuard
{
    /// <summary>
    /// 检查来自屏幕、网页、文件或插件的文字，再交给模型。返回可以放进 untrusted_data 的文字；
    /// 返回 null 表示已经停下并提示用户，这段文字不能交给模型。
    /// </summary>
    string? Inspect(long taskId, string sourceName, string text);
    /// <summary>同上，分段检查，返回的各段和传入的顺序相同。</summary>
    IReadOnlyList<string>? Inspect(long taskId, string sourceName, IReadOnlyList<TextPart> parts);
    /// <summary>模型调用 report_injection 时使用。</summary>
    void Report(long taskId, string sourceName, string quote);
    bool IsHalted(long taskId);
    /// <summary>等用户选择：true 为“不理会这段文字，继续”，false 为“停止任务”。</summary>
    Task<bool> WaitDecisionAsync(long taskId, CancellationToken ct);
    void Resolve(long taskId, bool continueTask);
}

// ---------- 软件名单 ----------

public enum AppRuleKind { Process, Title, Url }
public sealed record AppRule(long Id, AppRuleKind Kind, string Pattern, bool Allow, string Group);

public interface IAppRules
{
    IReadOnlyList<AppRule> All { get; }
    long Add(AppRuleKind kind, string pattern, bool allow, string group = "user");
    void Update(AppRule rule);
    void Delete(long id);
    /// <summary>打开软件之前检查；name 可以是程序名、路径或显示名称。</summary>
    bool IsProcessForbidden(string name);
    bool IsUrlForbidden(string url);
}

// ---------- 屏幕标注 ----------

/// <summary>Rect 为虚拟桌面物理像素。Text 显示在提示框中。</summary>
public sealed record ScreenMark(Screen.PixelRect Rect, string Text, int Step = 0, int Total = 0);
public interface IAnnotator
{
    void Show(IReadOnlyList<ScreenMark> marks);
    void Clear();
    IReadOnlyList<ScreenMark> Current { get; }
}

// ---------- 浮标 ----------

/// <summary>浮标的六种状态：麦克风关闭或没有麦克风、只在本机听、正在上传声音、正在处理、正在操作、正在朗读。</summary>
public enum FloaterMode { MicOff, Standby, Uploading, Processing, Operating, Speaking }

/// <summary>用户在浮标上做的事。点一下小条只是展开详情。Talk：点详情里的“开始或结束对话”；HoldStart、HoldEnd：按住说话。</summary>
public enum FloaterCommand { Talk, HoldStart, HoldEnd, More, OpenResult, Menu }

/// <summary>
/// 没有可用的对话来源（没有安装或没有登录 Codex，也没有 API 密钥）时，由这台电脑自己识别语音，只做不需要模型的基本操作。
/// None：没有使用；Ready：在等用户说话；Hearing：正在听一句话；Named：打开了“只有叫名字才响应”，在等用户叫名字。
/// </summary>
public enum LocalVoice { None, Ready, Hearing, Named }

/// <summary>语音浮标。看屏幕、听声音的状态由 ISensing 得到，其他由界面和语音模块告诉它。方法可以在任意线程调用。</summary>
public interface IFloater
{
    /// <summary>正在处理的要求；没有任务时为 null。</summary>
    void SetWork(string? text);
    void SetSpeaking(bool on);
    /// <summary>没有可用的麦克风，和“用户关闭了麦克风”分开显示。</summary>
    void SetMicrophone(bool missing);
    /// <summary>
    /// 正在使用本机语音时，浮标写明现在只能做基本操作。是否在听、有没有上传声音仍由 ISensing 决定：
    /// 只有声音完全不离开这台电脑时，才能把 uploading 填为 false。
    /// </summary>
    void SetLocalVoice(LocalVoice v) { }
    /// <summary>显示几秒钟，点一下打开全文。text 是没有 Markdown 符号的短文字。</summary>
    void ShowResult(string title, string text, long taskId);
    /// <summary>没有完成等小提示，约 5 秒后自动消失。</summary>
    void ShowProblem(string title, string text, long taskId) => ShowResult(title, text, taskId);
    /// <summary>
    /// 用户现在就要知道的事，例如改用了收费的 API。正在处理或操作时也显示在小条上，约 8 秒，“停止”按钮保留；
    /// 点一下展开看全部内容。不弹出卡片。
    /// </summary>
    void ShowHint(string title, string text) => ShowResult(title, text, 0);
    /// <summary>现在占用的位置，提示卡要让开。</summary>
    Screen.PixelRect Bounds { get; }
    event Action? Moved;
    /// <summary>第二个参数只在 OpenResult 时使用，是任务编号。可能在任意线程触发。</summary>
    event Action<FloaterCommand, long>? Command;
}

// ---------- 历史 ----------

public enum TaskState { Running, WaitingConfirm, Paused, Completed, Unfinished, Stopped }
public enum StepState { Planned, Started, Verified, Failed, Uncertain }

public sealed record TaskRecord(long Id, string Text, string Origin, TaskState Status, string Source,
    string ResultMd, DateTimeOffset Started, DateTimeOffset? Ended, double Usd);

public sealed record StepRecord(long TaskId, string Tool, string Target, string ArgsRedacted, Risk Risk,
    string Confirm, StepState State, int MsDecide = 0, int MsAct = 0, int MsVerify = 0, string Note = "")
{
    public long Id { get; init; }
    public int Seq { get; init; }
}

public sealed record UsageRecord(long TaskId, string Source, string Model, long InTok, long CachedTok,
    long OutTok, long AudioTok, double Usd, DateTimeOffset At);

public interface IHistory
{
    /// <summary>origin 用 direct、text、voice 或 background；source 为使用的模型来源，没有用模型时填空。</summary>
    long BeginTask(string text, string origin, string source);
    void SetStatus(long taskId, TaskState state);
    void SetSource(long taskId, string source);
    /// <summary>闸门会自动记录每个工具步骤；其他模块只需记录翻译、检索等不经过闸门的步骤。</summary>
    long Step(StepRecord s);
    void UpdateStep(long stepId, StepState state, string confirm, int msAct, int msVerify, string note);
    /// <summary>
    /// 返回实际写入的状态：做过屏幕操作但没有通过 finish 检查的任务，即使传入 Completed 也写成 Unfinished。
    /// </summary>
    TaskState EndTask(long taskId, TaskState state, string resultMd);
    TaskRecord? Get(long taskId);
    IReadOnlyList<StepRecord> Steps(long taskId);
    IReadOnlyList<TaskRecord> Search(string query, int limit = 50, int offset = 0);
    void Delete(long taskId);
    void DeleteBefore(DateTimeOffset time);
    void AddUsage(UsageRecord u);
    double UsdForTask(long taskId, string source);
    double UsdSince(DateTimeOffset time, string source);
    event Action<long>? Changed;
}

/// <summary>共用数据库。todos、plugins 表已建好；模块另需表时用 Ensure 按自己的版本号升级。</summary>
public interface IDatabase
{
    string DataDir { get; }
    /// <summary>每次使用时打开，用完释放。</summary>
    SqliteConnection Open();
    /// <summary>scripts[i] 把模块从版本 i 升到 i+1；只执行还没执行过的。</summary>
    void Ensure(string module, IReadOnlyList<string> scripts);
}
