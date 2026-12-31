using System.Text.Json;
using System.Text.Json.Nodes;
using OmniPilot.Core.Contracts;

namespace OmniPilot.Core.Safety;

/// <summary>
/// 检查 JSON 中的文字。逐个取出其中的文字再检查，提示里就只有可疑的那句话，不带括号、引号和字段名；去掉一句后仍是完整的 JSON。
/// </summary>
internal static class UntrustedJson
{
    /// <summary>可以放进 untrusted_data 的内容；返回 null 表示发现可疑文字，已经提示并停下。不是 JSON 时按普通文字检查。</summary>
    public static string? Inspect(IInjectionGuard guard, long taskId, string source, string json)
    {
        if (Parse(json) is not { } root) return guard.Inspect(taskId, source, json);
        List<string> values = [], names = [];
        Walk(root, s => { values.Add(s); return s; }, s => { names.Add(s); return s; });
        // 相邻的值可能是拆开写的同一句话，所以连起来看；字段名单独看
        if (guard.Inspect(taskId, source, [.. values.Select((s, i) => new TextPart(s, i > 0)), .. names.Select(s => new TextPart(s))]) is not { } clean) return null;
        if (clean.SequenceEqual(values.Concat(names))) return json;
        int v = 0, n = values.Count;
        return Walk(root, _ => clean[v++], _ => clean[n++])!.ToJsonString(CoreJson.Options);
    }

    private static JsonNode? Parse(string s)
    {
        try { return JsonNode.Parse(s) is JsonObject or JsonArray ? JsonNode.Parse(s) : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>按固定的顺序走一遍，用返回的文字建立新的一份。文字本身又是 JSON 时进到里面。</summary>
    private static JsonNode? Walk(JsonNode? node, Func<string, string> value, Func<string, string> name)
    {
        switch (node)
        {
            case JsonArray a: return new JsonArray([.. a.Select(x => Walk(x, value, name))]);
            case JsonObject o:
                var made = new JsonObject();
                foreach (var (k, x) in o)
                {
                    var inner = Walk(x, value, name);
                    var key = name(k);
                    while (made.ContainsKey(key)) key += "_"; // 去掉可疑文字后可能同名
                    made[key] = inner;
                }
                return made;
            case JsonValue v when v.TryGetValue(out string? s):
                return Parse(s) is { } packed ? JsonValue.Create(Walk(packed, value, name)!.ToJsonString(CoreJson.Options)) : JsonValue.Create(value(s));
            default: return node?.DeepClone();
        }
    }
}
