using System.Text.RegularExpressions;
using OmniPilot.Core.Store;

namespace OmniPilot.Engine.Codex;

/// <summary>把 Codex 的警告和诊断信息变成可以写进日志的一行：不含对话、路径、网址和引号里的内容。</summary>
internal static partial class CodexDiagnostics
{
    [GeneratedRegex(@"\x1b\[[0-9;]*[A-Za-z]")] private static partial Regex Ansi();
    [GeneratedRegex(@"\b(ERROR|WARN)\b\s*(?<rest>.*)$")] private static partial Regex Level();
    [GeneratedRegex(@"""[^""]*""?|“[^”]*”?|'[^']*'|`[^`]*`|\{.*\}?|\[[^\]]*\]")] private static partial Regex Quoted();
    [GeneratedRegex(@"https?://\S+")] private static partial Regex Url();
    [GeneratedRegex(@"(\\\\|[A-Za-z]:[\\/]|(?<!\w)~?/)[^\s,;]+")] private static partial Regex Dir();
    [GeneratedRegex(@"[^\x20-\x7e]+")] private static partial Regex NotAscii();
    [GeneratedRegex(@"[A-Za-z0-9]*\d[A-Za-z0-9\-]{11,}")] private static partial Regex Id();
    [GeneratedRegex(@"[^A-Za-z0-9_\-/.]")] private static partial Regex NotCode();

    [GeneratedRegex(@"code[ _-]?mode is unavailable|code[ _-]?mode\b.*host executable (was )?not found", RegexOptions.IgnoreCase)] private static partial Regex Missing();

    /// <summary>对方说缺少 Code Mode 组件：模型的工具要靠它，缺少时不能操作电脑。</summary>
    public static bool NoTools(string line) => Missing().IsMatch(line);

    /// <summary>只保留错误和警告；其他行返回 null。用户的文字多半不是英文，所以非英文字符全部去掉。</summary>
    public static string? Line(string line)
    {
        if (Level().Match(Ansi().Replace(line, "")) is not { Success: true } m) return null;
        var s = Quoted().Replace(NotAscii().Replace(m.Groups["rest"].Value, "?"), "…");
        s = Id().Replace(Dir().Replace(Url().Replace(s, "[url]"), "[path]"), "#");
        return m.Groups[1].Value + " " + Cut(Redactor.Clean(s), 160);
    }

    /// <summary>Codex 自己写给用户的提醒，只去掉隐私内容。</summary>
    public static string Warning(string? s) => Cut(Redactor.Clean(Dir().Replace(Url().Replace(s ?? "", "[url]"), "[path]")).ReplaceLineEndings(" "), 300);

    /// <summary>类型、状态和工具名称这类代码，不会是对话内容。</summary>
    public static string Code(string? s) => s is null ? "?" : Cut(NotCode().Replace(s, "?"), 40);

    private static string Cut(string s, int max) => s.Length > max ? s[..max] + "…" : s;
}
