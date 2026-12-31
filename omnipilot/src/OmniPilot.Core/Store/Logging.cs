using System.Text.RegularExpressions;

namespace OmniPilot.Core.Store;

/// <summary>去掉密钥、邮箱和用户目录。日志和历史写入前都要经过这里。</summary>
public static partial class Redactor
{
    // OpenAI、Anthropic、DeepSeek 等以 sk- 开头；通义千问也用 sk-；另外处理 Bearer 和常见的键值写法
    [GeneratedRegex(@"\b(sk|rk|pk|ak)-[A-Za-z0-9_\-]{8,}")] private static partial Regex Key();
    [GeneratedRegex(@"\bAIza[A-Za-z0-9_\-]{20,}")] private static partial Regex GoogleKey();
    [GeneratedRegex(@"(?i)\b(bearer|basic)\s+[A-Za-z0-9._~+/=\-]{8,}")] private static partial Regex Bearer();
    [GeneratedRegex(@"(?i)(""?(?:api[_-]?key|x-api-key|access[_-]?token|refresh[_-]?token|client[_-]?secret|password|authorization)""?\s*[:=]\s*)(""[^""]*""|[^\s,;""}]+)")]
    private static partial Regex Pair();
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")] private static partial Regex Email();
    [GeneratedRegex(@"(?i)\b([a-z]:[\\/]+users[\\/]+)[^\\/:*?""<>|\r\n]+")] private static partial Regex UserDir();

    public static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = Bearer().Replace(s, "$1 [已隐藏]");
        s = Key().Replace(s, "[已隐藏]");
        s = GoogleKey().Replace(s, "[已隐藏]");
        s = Pair().Replace(s, "$1[已隐藏]");
        s = Email().Replace(s, "[邮箱]");
        return UserDir().Replace(s, "$1[用户]");
    }

    /// <summary>输入的正文不写进日志和步骤，只记字数。</summary>
    public static string Length(string? s) => $"[{s?.Length ?? 0} 字]";
}

/// <summary>写到数据文件夹的 logs 中，每天一个文件，保留 14 天。</summary>
public static class CoreLog
{
    private static readonly object Lock = new();
    private static string? _dir;

    public static void Start(string dataDir)
    {
        lock (Lock)
        {
            _dir = Path.Combine(dataDir, "logs");
            Directory.CreateDirectory(_dir);
            foreach (var f in Directory.GetFiles(_dir, "omnipilot-*.log"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-14)) File.Delete(f);
        }
    }

    public static void Info(string s) => Write("INFO", s);
    public static void Warn(string s) => Write("WARN", s);
    public static void Error(string s, Exception? e) => Write("ERROR", s + (e is null ? "" : Environment.NewLine + e));

    private static void Write(string level, string s)
    {
        lock (Lock)
        {
            if (_dir is null) return;
            try
            {
                File.AppendAllText(Path.Combine(_dir, $"omnipilot-{DateTime.Now:yyyyMMdd}.log"),
                    $"{DateTime.Now:HH:mm:ss.fff} {level} {Redactor.Clean(s)}{Environment.NewLine}");
            }
            catch (IOException) { /* 日志写不进去时不能影响停止和释放按键 */ }
            catch (UnauthorizedAccessException) { }
        }
    }
}
