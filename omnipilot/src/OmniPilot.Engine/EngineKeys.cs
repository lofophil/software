using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Engine;

/// <summary>引擎使用的设置键和默认值。设置窗口直接读写这些键，改动立即生效。</summary>
public static class EngineKeys
{
    /// <summary>手动选择的来源：codex（默认）、claude_code 或 api。</summary>
    public const string Source = "engine.source";
    /// <summary>openai（默认）、claude、qwen 或 deepseek。</summary>
    public const string ApiProvider = "engine.api_provider";
    /// <summary>订阅额度用完后是否改用 API，默认是。</summary>
    public const string ApiEnabled = "engine.api_enabled";
    /// <summary>保留比例 0–100，剩余额度小于等于它时算用完。默认 0。</summary>
    public const string Reserve = "engine.reserve_percent";
    /// <summary>费用上限（美元），全部 API 合计。0 表示不设上限；默认每次 1、每天 5、每月不设。</summary>
    public const string LimitTask = "engine.limit_task", LimitDay = "engine.limit_day", LimitMonth = "engine.limit_month";
    /// <summary>程序或它所在的文件夹；空白时自动查找。能不能用见 ProgramLocator。</summary>
    public const string CodexPath = "engine.codex_path", ClaudePath = "engine.claude_path";
    /// <summary>订阅来源的模型；空白时用默认模型。</summary>
    public const string CodexFast = "engine.codex_fast", CodexStrong = "engine.codex_strong";
    public const string ClaudeFast = "engine.claude_fast", ClaudeStrong = "engine.claude_strong";
    /// <summary>思考强度：low、medium、high 等。</summary>
    public const string EffortFast = "engine.effort_fast", EffortStrong = "engine.effort_strong";
    /// <summary>Codex 快速模式（额度消耗更快），默认关。</summary>
    public const string FastMode = "engine.fast_mode";
    /// <summary>千问的地区 beijing（默认）或 singapore；业务空间编号可以不填。</summary>
    public const string QwenRegion = "engine.qwen_region", QwenWorkspace = "engine.qwen_workspace";
    /// <summary>价格表的修改，格式为“provider/model”到 Price。</summary>
    public const string Prices = "engine.prices";
    /// <summary>在浏览器中搜索用的网址，{0} 为关键词。</summary>
    public const string SearchUrl = "engine.search_url";
    /// <summary>已经用完的订阅和重置时间，重新启动后仍然有效。</summary>
    internal const string Exhausted = "engine.exhausted";
    /// <summary>上次使用的账号（不可还原的编号），换了账号时不沿用原来的“用完”。</summary>
    internal const string Accounts = "engine.accounts";

    public static string ApiModel(string provider, ModelTier tier) => $"engine.model.{provider}.{(tier == ModelTier.Fast ? "fast" : "strong")}";

    public static string DefaultApiModel(string provider, ModelTier tier) => (provider, tier) switch
    {
        ("openai", ModelTier.Fast) => "gpt-6-luna", ("openai", _) => "gpt-6.2-sol",
        ("claude", ModelTier.Fast) => "claude-haiku-5-5", ("claude", _) => "claude-opus-5-6",
        ("qwen", ModelTier.Fast) => "qwen3.7-plus", ("qwen", _) => "qwen4-max",
        ("deepseek", ModelTier.Fast) => "deepseek-flash", ("deepseek", _) => "deepseek-v4-pro",
        _ => throw new ArgumentException("没有这个来源：" + provider),
    };

    public static string ModelFor(ISettings s, string provider, ModelTier tier) =>
        s.Get(ApiModel(provider, tier), "") is { Length: > 0 } m ? m.Trim() : DefaultApiModel(provider, tier);

    public static string EffortFor(ISettings s, ModelTier tier) => tier == ModelTier.Fast ? s.Get(EffortFast, "low") : s.Get(EffortStrong, "high");
}
