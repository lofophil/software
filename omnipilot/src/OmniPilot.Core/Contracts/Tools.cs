using System.Text.Json;

namespace OmniPilot.Core.Contracts;

/// <summary>风险级别，数值越大越严格。多个来源取最高一级，模型不能降低。</summary>
public enum Risk { ReadOnly = 0, Normal = 1, MustConfirm = 2, UserOnly = 3, Forbidden = 4 }

public enum PermissionMode { ViewOnly, AskEach, Auto }

/// <summary>能不能看屏幕：没有问过、允许、关闭。关闭后不截图，也不读取窗口里的内容。</summary>
public enum ScreenAccess { NotAsked, Allowed, Off }

/// <summary>Direct：用户明确说出的固定操作；Model：模型决定的操作；Plugin：插件。</summary>
public enum ActionOrigin { Direct, Model, Plugin }

public enum InputChannel { Text, Voice }

/// <summary>一次工具调用的背景。引擎必须如实填写，权限判断依赖这些字段。</summary>
public sealed record ActionContext
{
    public required long TaskId { get; init; }
    public required ActionOrigin Origin { get; init; }
    public InputChannel Channel { get; init; } = InputChannel.Text;

    /// <summary>
    /// 这句话是不是电脑操作指令。文字输入不用填；语音必须由引擎判断后填 true，
    /// 没填或填 false 时，闸门只放行只读工具。
    /// </summary>
    public bool? IsCommand { get; init; }

    public string UtteranceId { get; init; } = "";

    /// <summary>话是否说完。没说完时只允许只读工具。</summary>
    public bool UtteranceDone { get; init; } = true;

    /// <summary>当前观察编号；动作参数中写了 observation 时以参数为准。</summary>
    public long ObservationId { get; init; }

    /// <summary>模型或规则做出这次决定用的毫秒数，写入历史。</summary>
    public int DecideMs { get; init; }

    internal bool CommandAccepted => Channel == InputChannel.Text || IsCommand == true;
}

/// <summary>工具结果。Json 可以直接交给模型；屏幕和网页文字只会出现在 untrusted_data 字段中。</summary>
public sealed record ToolResult(bool Ok, string Code, string Json, byte[]? ImagePng = null)
{
    public static ToolResult Success(object? data = null, byte[]? png = null) =>
        new(true, ResultCode.Ok, Serialize(true, ResultCode.Ok, null, data), png);

    public static ToolResult Fail(string code, string message, object? data = null, byte[]? png = null) =>
        new(false, code, Serialize(false, code, message, data), png);

    private static string Serialize(bool ok, string code, string? message, object? data) =>
        JsonSerializer.Serialize(new { ok, code, message, data }, CoreJson.Options);
}

public static class ResultCode
{
    public const string Ok = "ok";
    public const string BadArgs = "bad_args";
    public const string UnknownTool = "unknown_tool";
    public const string Stopped = "stopped";
    public const string Denied = "denied";
    public const string Timeout = "confirm_timeout";
    public const string ViewOnly = "view_only";
    /// <summary>用户关闭了屏幕权限。</summary>
    public const string ScreenOff = "screen_off";
    public const string UserOnly = "user_only";
    public const string Forbidden = "forbidden";
    public const string ForbiddenWindow = "forbidden_window";
    public const string ElevatedWindow = "elevated_window";
    public const string NotFinishedSpeaking = "utterance_not_done";
    public const string NotCommand = "not_a_command";
    public const string Injection = "suspicious_text";
    public const string NoProgress = "no_progress";
    public const string Stale = "stale_observation";
    public const string WindowChanged = "window_changed";
    public const string TargetLost = "target_lost";
    public const string NoWindow = "no_window";
    public const string Locked = "screen_locked";
    public const string NotVerified = "not_verified";
    public const string AskUser = "ask_user";
    public const string Error = "error";
}

/// <summary>确认卡上显示的文字。Details 是“标签—内容”列表。</summary>
public sealed record ToolDescription(string Title, IReadOnlyList<ConfirmDetail> Details)
{
    /// <summary>确认提示条上的两行，见 ConfirmRequest.Brief。</summary>
    public ConfirmBrief? Brief { get; init; }
}

public sealed record ToolDef(string Name, string Desc, JsonElement Schema, Risk MinRisk, string Origin,
    Func<JsonElement, ActionContext, CancellationToken, Task<ToolResult>> Run)
{
    /// <summary>按参数提高风险（只会提高，不会降低）。例：打开 .exe 时返回 MustConfirm。</summary>
    public Func<JsonElement, Risk>? ExtraRisk { get; init; }

    /// <summary>生成确认卡文字；不填时列出工具名和全部参数。</summary>
    public Func<JsonElement, ToolDescription>? Describe { get; init; }

    /// <summary>
    /// 是否操作屏幕、鼠标键盘或窗口。填 false 的工具（如插件的查询和写入）不会因为用户移动鼠标而中断。
    /// </summary>
    public bool UsesScreen { get; init; } = true;

    /// <summary>按参数判断要不要截图或读取窗口里的内容。需要时，闸门先检查屏幕权限，第一次使用时询问用户。</summary>
    public Func<JsonElement, bool>? ReadsScreen { get; init; }

    /// <summary>工具自己逐个动作判断风险并请求确认。只有 Core 的 act 可以这样做。</summary>
    internal bool SelfGated { get; init; }
}

public interface IToolRegistry
{
    /// <summary>名称重复时抛出异常，避免插件顶替内置工具。</summary>
    void Add(ToolDef t);
    /// <summary>移除某个来源的全部工具；内置来源 core 不能移除。</summary>
    void Remove(string origin);
    IReadOnlyList<ToolDef> All { get; }
}

/// <summary>执行工具的唯一入口：停止、权限、风险、确认、可疑文字和历史记录都在这里处理。</summary>
public interface IActionGate
{
    Task<ToolResult> InvokeAsync(string tool, JsonElement args, ActionContext c, CancellationToken ct);
}
