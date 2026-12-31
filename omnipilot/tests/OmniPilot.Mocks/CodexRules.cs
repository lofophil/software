using System.Text.Json;
using System.Text.RegularExpressions;

namespace OmniPilot.Mocks;

/// <summary>
/// 按官方公开的协议定义（openai/codex 的 app-server-protocol v2 和 protocol/dynamic_tools.rs）严格检查请求。
/// 真实程序会忽略不认识的字段，这里直接报错，写错的名称才能在测试中发现。返回空字符串表示合格。
/// </summary>
internal static class CodexRules
{
    private static readonly string[] ThreadFields =
    [
        "useSearchMcp", "model", "modelProvider", "allowProviderModelFallback", "serviceTier", "cwd", "disableImplicitProjectTrust", "runtimeWorkspaceRoots", "approvalPolicy", "approvalsReviewer",
        "sandbox", "permissions", "config", "serviceName", "baseInstructions", "developerInstructions", "personality", "ephemeral", "historyMode", "sessionStartSource", "threadSource", "projectId",
        "environments", "isolatedDynamicTools", "dynamicTools", "selectedCapabilityRoots",
    ];
    private static readonly string[] TurnFields = ["threadId", "input", "environments", "cwd", "approvalPolicy", "sandboxPolicy", "permissions", "model", "serviceTier", "effort", "summary", "outputSchema"];

    private static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static string Unknown(JsonElement e, string where, params string[] known) => e.EnumerateObject().Select(p => p.Name).FirstOrDefault(n => !known.Contains(n)) is { } n ? $"{where}: unknown field {n}" : "";
    private static string OneOf(JsonElement e, string k, params string[] values) => !e.TryGetProperty(k, out var v) || v.ValueKind == JsonValueKind.String && values.Contains(v.GetString()) ? "" : $"{k}: unknown variant {v}";
    private static string First(params IEnumerable<string> problems) => problems.FirstOrDefault(p => p.Length > 0) ?? "";

    public static string ThreadStart(JsonElement p)
    {
        bool isolated = p.TryGetProperty("isolatedDynamicTools", out var i) && i.ValueKind == JsonValueKind.True;
        bool noEnvironments = p.TryGetProperty("environments", out var env) && env.ValueKind == JsonValueKind.Array && env.GetArrayLength() == 0;
        return First(
        [
            Unknown(p, "thread/start", ThreadFields),
            OneOf(p, "approvalPolicy", "untrusted", "on-request", "never"), OneOf(p, "sandbox", "read-only", "workspace-write", "danger-full-access"),
            p.TryGetProperty("config", out var c) ? First([OneOf(c, "web_search", "disabled", "cached", "indexed", "live"), c.TryGetProperty("mcp_servers", out var m) && m.EnumerateObject().Any(x => x.Value.ValueKind != JsonValueKind.Object) ? "mcp_servers: expected a table" : ""]) : "",
            p.TryGetProperty("dynamicTools", out var tools) ? Tools(tools) : "",
            isolated && (Str(p, "baseInstructions") is null || Str(p, "developerInstructions") is null) ? "isolated dynamic tools require explicit baseInstructions and developerInstructions" : "",
            isolated && (!noEnvironments || !(p.TryGetProperty("ephemeral", out var e) && e.ValueKind == JsonValueKind.True)) ? "isolated dynamic tools require ephemeral and empty environments" : "",
        ]);
    }

    private static string Tools(JsonElement tools)
    {
        if (tools.ValueKind != JsonValueKind.Array) return "dynamicTools: expected an array";
        var names = new HashSet<string>();
        return First(tools.EnumerateArray().Select(t => First(
        [
            Unknown(t, "dynamicTools", "type", "name", "description", "inputSchema", "outputSchema", "deferLoading"),
            Str(t, "type") == "function" ? "" : "dynamicTools: type must be function",
            Str(t, "name") is { } n && Regex.IsMatch(n, "^[a-zA-Z0-9_-]{1,128}$") && n != "mcp" && !n.StartsWith("mcp__") && names.Add(n) ? "" : "dynamicTools: bad or duplicate name",
            Str(t, "description") is { Length: > 0 } ? "" : "dynamicTools: missing description",
            t.TryGetProperty("inputSchema", out var s) && s.ValueKind == JsonValueKind.Object && Str(s, "type") == "object" ? "" : "dynamicTools: bad inputSchema",
        ])));
    }

    public static string TurnStart(JsonElement p) => First([Unknown(p, "turn/start", TurnFields), Str(p, "threadId") is null ? "turn/start: missing threadId" : "", OneOf(p, "effort", "none", "minimal", "low", "medium", "high", "xhigh"), Input(p)]);
    public static string Steer(JsonElement p) => First([Unknown(p, "turn/steer", "threadId", "input", "expectedTurnId"), Str(p, "expectedTurnId") is null ? "turn/steer: missing expectedTurnId" : "", Input(p)]);

    private static string Input(JsonElement p)
    {
        if (!p.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Array) return "input: expected an array";
        return First(input.EnumerateArray().Select(x => Str(x, "type") switch
        {
            // 服务器两种写法都接受：官方文档写 text_elements
            "text" => First([Unknown(x, "input", "type", "text", "text_elements", "textElements"), Str(x, "text") is null ? "input: missing text" : ""]),
            "image" => First([Unknown(x, "input", "type", "url", "detail"), Str(x, "url")?.StartsWith("data:image/") == true ? "" : "input: image must be a data URL"]),
            _ => "input: unknown type",
        }));
    }

    /// <summary>对 item/tool/call 的回答。</summary>
    public static string ToolResult(JsonElement r)
    {
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("contentItems", out var items) || items.ValueKind != JsonValueKind.Array) return "tool result: missing contentItems";
        return First([Unknown(r, "tool result", "contentItems", "success"), r.TryGetProperty("success", out var ok) && ok.ValueKind is JsonValueKind.True or JsonValueKind.False ? "" : "tool result: missing success",
            .. items.EnumerateArray().Select(x => Str(x, "type") switch
            {
                "inputText" => First([Unknown(x, "inputText", "type", "text"), Str(x, "text") is null ? "inputText: missing text" : ""]),
                "inputImage" => First([Unknown(x, "inputImage", "type", "imageUrl"), Str(x, "imageUrl")?.StartsWith("data:image/") == true ? "" : "inputImage: must be a data URL"]),
                _ => "tool result: unknown type",
            })]);
    }
}
