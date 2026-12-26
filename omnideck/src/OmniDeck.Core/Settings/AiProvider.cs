namespace OmniDeck.Core.Settings;

/// <summary>How a service is spoken to. Most companies offer the format of OpenAI; Claude has its own.</summary>
public enum AiFormat { OpenAi, Anthropic }

/// <param name="Address">Without a slash at the end. Empty for the service the user describes.</param>
/// <param name="KeyPage">Page of the company where a key is made, or empty.</param>
public sealed record AiProvider(string Id, string Name, AiFormat Format, string Address, string KeyPage)
{
    /// <summary>The user enters its address. It may run on this computer and then needs no key.</summary>
    public bool IsCustom => Address.Length == 0;

    /// <summary>A screen reader reads this for the entry in the list.</summary>
    public override string ToString() => Name;
}

/// <summary>
/// The services that can be set up. Addresses and key pages are from the documentation of each company, December 2026.
/// There are no model names here: they change every few months, so the service is asked for them.
/// </summary>
public static class AiProviders
{
    public const string CustomId = "custom";

    public static readonly IReadOnlyList<AiProvider> All =
    [
        new("openai", "ChatGPT (OpenAI)", AiFormat.OpenAi, "https://api.openai.com/v1", "https://platform.openai.com/api-keys"),
        new("anthropic", "Claude (Anthropic)", AiFormat.Anthropic, "https://api.anthropic.com", "https://platform.claude.com/keys/api-keys"),
        new("deepseek", "DeepSeek", AiFormat.OpenAi, "https://api.deepseek.com", "https://platform.deepseek.com/api_keys"),
        new("gemini", "Gemini (Google)", AiFormat.OpenAi, "https://generativelanguage.googleapis.com/v1beta/openai", "https://aistudio.google.com/apikey"),
        new("moonshot", "Kimi", AiFormat.OpenAi, "https://api.moonshot.cn/v1", "https://platform.kimi.com/console/api-keys"),
        new("qwen", "Qwen", AiFormat.OpenAi, "https://dashscope.aliyuncs.com/compatible-mode/v1", "https://bailian.console.aliyun.com/model/settings/api-key"),
        new("zhipu", "GLM", AiFormat.OpenAi, "https://open.bigmodel.cn/api/paas/v4", "https://bigmodel.cn/usercenter/proj-mgmt/apikeys"),
        new(CustomId, "Custom", AiFormat.OpenAi, "", ""),
    ];

    public static AiProvider? Find(string? id) => All.FirstOrDefault(p => p.Id == id);
}

public static class AiAddress
{
    private const string ChatPath = "/chat/completions";

    /// <summary>
    /// Accepts https only, because the key travels with every request. A service on this computer may use http.
    /// The full address of the chat function, as many instructions show it, is shortened to the part that is needed.
    /// </summary>
    public static bool TryParse(string text, out string address)
    {
        address = "";
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) return false;
        if (uri.Host.Length == 0 || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0) return false;
        address = uri.AbsoluteUri.TrimEnd('/');
        if (address.EndsWith(ChatPath, StringComparison.OrdinalIgnoreCase)) address = address[..^ChatPath.Length].TrimEnd('/');
        return true;
    }
}
