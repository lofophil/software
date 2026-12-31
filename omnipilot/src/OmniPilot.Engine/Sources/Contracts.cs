using System.Text.Json;
using OmniPilot.Core.Contracts;

namespace OmniPilot.Engine.Sources;

/// <summary>来源编号，写入历史和费用记录。</summary>
public static class SourceIds
{
    public const string Codex = "codex", ClaudeCode = "claude_code";
    public const string OpenAi = "api:openai", Claude = "api:claude", Qwen = "api:qwen", DeepSeek = "api:deepseek";
    public static readonly IReadOnlyList<string> Subscriptions = [Codex, ClaudeCode];
    public static readonly IReadOnlyList<string> Apis = [OpenAi, Claude, Qwen, DeepSeek];
    public static bool IsApi(string id) => id.StartsWith("api:", StringComparison.Ordinal);
}

/// <summary>Fast：基本操作、翻译和简单对话；Strong：解题、方案和复杂操作，放在后台。</summary>
public enum ModelTier { Fast, Strong }

public sealed record UserInput(string Text)
{
    /// <summary>PNG 图片。</summary>
    public IReadOnlyList<byte[]> Images { get; init; } = [];
}

/// <summary>模型请求的一次工具调用。Batch 相同表示来自同一次回复：前一个失败时，后面的不再执行。</summary>
public sealed record ToolCall(string Name, JsonElement Args, string Batch);

public sealed record ModelRequest
{
    public required long TaskId { get; init; }
    /// <summary>对话编号。同一编号使用同一个会话。</summary>
    public required string Session { get; init; }
    public required ModelTier Tier { get; init; }
    public required string Instructions { get; init; }
    public required IReadOnlyList<ToolDef> Tools { get; init; }
    public required UserInput Input { get; init; }
    /// <summary>允许使用来源自带的网页搜索。</summary>
    public bool WebSearch { get; init; }
    public required Func<ToolCall, CancellationToken, Task<ToolResult>> Invoke { get; init; }
}

public enum FailKind
{
    /// <summary>订阅额度用完。只有它会引起切换。</summary>
    QuotaExhausted,
    LoginExpired, Offline, RateLimited, ServerError, BadRequest, Incompatible, Crashed, NotFound,
    BadKey, NoCredit, Budget, NoPrice, NoVision, ContextTooLong,
}

public abstract record ModelEvent;
/// <summary>一段文字。Message 相同的片段属于同一条消息。</summary>
public sealed record TextDelta(string Message, string Text) : ModelEvent;
public sealed record CitationFound(string Title, string Url) : ModelEvent;
/// <summary>InTokens 包含缓存部分。Recorded=true 表示费用已经记入历史。</summary>
public sealed record UsageReported(string Model, long InTokens, long CachedTokens, long OutTokens, double Usd, bool Recorded) : ModelEvent;
public sealed record TurnFailed(FailKind Kind, string Message, DateTimeOffset? ResetsAt = null) : ModelEvent;
public sealed record TurnCompleted : ModelEvent;
/// <summary>工具给出了图片。Seen=false 表示 Model 不能看图片，只告诉了它没有图片。</summary>
public sealed record PictureGiven(string Model, bool Seen) : ModelEvent;
/// <summary>接下来由这个模型回答。Vision=false 表示它不能看图片，不管有没有工具给出图片。</summary>
public sealed record ModelUsed(string Model, bool Vision) : ModelEvent;

/// <summary>Kind：5h、week 或 other。</summary>
public sealed record LimitWindow(string Kind, double RemainingPercent, DateTimeOffset? ResetsAt);
public sealed record ModelInfo(string Id, string Name, bool Vision, IReadOnlyList<string> Efforts, string? FastTier, bool IsDefault);

public sealed record SourceHealth(bool Ready, FailKind? Problem, string Message)
{
    public string Plan { get; init; } = "";
    public string Version { get; init; } = "";
    /// <summary>正在使用的程序，已经换成可以显示的写法。</summary>
    public string Program { get; init; } = "";
    /// <summary>登录的账号，只留下能认出来的一部分，例如 ex***@example.com；不知道时为空。</summary>
    public string Account { get; init; } = "";
    /// <summary>用来看账号有没有换，不能还原成邮箱；不知道时为空。</summary>
    internal string AccountKey { get; init; } = "";
    internal SourceHealth WithAccount(string? email) => string.IsNullOrWhiteSpace(email) ? this : this with { Account = Mask(email.Trim()), AccountKey = Hash(email.Trim() + "\n" + Plan) };

    private static string Mask(string email)
    {
        int at = email.LastIndexOf('@');
        var name = at < 0 ? email : email[..at];
        return name[..Math.Min(name.Length > 4 ? 2 : 1, name.Length)] + "***" + (at < 0 ? "" : email[at..]);
    }
    private static string Hash(string s) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s.ToLowerInvariant())))[..16];
    /// <summary>可以使用，但有需要告诉用户的情况；不为空时不显示“检查通过”。</summary>
    public string Note { get; init; } = "";
    public IReadOnlyList<ModelInfo> Models { get; init; } = [];
    public IReadOnlyList<LimitWindow> Limits { get; init; } = [];
    public static SourceHealth Bad(FailKind k, string message) => new(false, k, message);
}

/// <summary>
/// 一个模型来源。取消 RunAsync 的令牌就是打断：来源自己通知对方停止，不等待网络。
/// </summary>
public interface IModelSource : IAsyncDisposable
{
    string Id { get; }
    /// <summary>来源自己能不能搜索网页。不能时 WebSearch 不起作用。</summary>
    bool CanSearch { get; }
    Task<SourceHealth> CheckAsync(CancellationToken ct);
    /// <summary>事件以 TurnCompleted 或 TurnFailed 结束。</summary>
    IAsyncEnumerable<ModelEvent> RunAsync(ModelRequest r, CancellationToken ct);
    /// <summary>补充或改变要求。没有正在进行的回复时返回 false。</summary>
    Task<bool> SteerAsync(string session, UserInput more, CancellationToken ct);
    bool HasSession(string session);
    void CloseSession(string session);
    /// <summary>提前准备好会话，不发送模型请求。</summary>
    Task PrepareAsync(ModelRequest template, CancellationToken ct);
}

/// <summary>订阅来源：有额度窗口，额度变化时触发 LimitsChanged。</summary>
public interface ISubscriptionSource : IModelSource
{
    IReadOnlyList<LimitWindow> Limits { get; }
    /// <summary>正在使用的程序，已经换成可以显示的写法；还不知道时为空。</summary>
    string Program => "";
    event Action? LimitsChanged;
    /// <summary>用户要求重新检查：不再沿用现在的进程，下一次检查读取现在登录的账号。正在做的任务不受影响。</summary>
    void Renew() { }
    /// <summary>读取额度是否已经恢复；不发送模型请求。</summary>
    Task<bool> HasRecoveredAsync(double reservePercent, DateTimeOffset? resetsAt, CancellationToken ct);
    /// <summary>刚检查过之后，按读到的额度还能不能用；对方没有提供可以读取的额度时为 null。</summary>
    bool? HasRoom(double reservePercent);
}
