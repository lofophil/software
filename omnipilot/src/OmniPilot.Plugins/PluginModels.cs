using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OmniPilot.Core.Contracts;

namespace OmniPilot.Plugins;

/// <summary>Message 是给用户看的说明。</summary>
public sealed class PluginException(string message, Exception? inner = null) : Exception(message, inner);

public enum PluginTransport { Stdio, Http }

/// <summary>用户填写的内容。Target 是启动命令或网址。</summary>
public sealed record PluginSource(string Name, PluginTransport Transport, string Target);

/// <summary>ReadOnly：插件明确标为只读，并且没有标为有破坏性。其他功能每次都要确认。</summary>
public sealed record PluginTool(string Name, string Description, JsonElement Schema, bool ReadOnly);

/// <summary>运行一次后读到的全部信息，用户看过才能安装。</summary>
public sealed record PluginPreview(PluginSource Source, string Origin, string Version, string License, IReadOnlyList<PluginTool> Tools)
{
    /// <summary>功能有任何改变，这个值就不同。</summary>
    public string Hash => PluginHash.Of(Tools);
}

public sealed record PluginRecord(long Id, PluginSource Source, string Version, string License, IReadOnlyList<PluginTool> Tools, string Hash, bool Enabled);

public enum PluginState { Off, Starting, Ready, Failed, NeedsReview }

/// <summary>Review：功能或版本改变后，等用户重新确认的内容。</summary>
public sealed record PluginStatus(PluginRecord Record, PluginState State, string Message, PluginPreview? Review);

internal static class PluginHash
{
    public static string Of(IReadOnlyList<PluginTool> tools)
    {
        var sb = new StringBuilder();
        foreach (var t in tools.OrderBy(t => t.Name, StringComparer.Ordinal))
            sb.Append(JsonSerializer.Serialize(new { t.Name, t.Description, Schema = t.Schema.GetRawText(), t.ReadOnly }, CoreJson.Options)).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
