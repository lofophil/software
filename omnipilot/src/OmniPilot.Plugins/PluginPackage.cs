using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;

namespace OmniPilot.Plugins;

/// <summary>
/// 从启动命令看出插件来自哪里、是什么版本。npx 和 uvx 必须写明版本，否则每次启动都可能下载到不同的程序。
/// </summary>
internal sealed partial record PluginPackage(string Kind, string Name, string Version)
{
    [GeneratedRegex(@"^(?<n>(@[a-z0-9._~-]+/)?[a-z0-9._~-]+)@(?<v>\d+\.\d+\.\d+[0-9A-Za-z.+-]*)$", RegexOptions.IgnoreCase)] private static partial Regex Npm();
    [GeneratedRegex(@"^(?<n>[a-z0-9._-]+)(\[[^\]]*\])?(==|@)(?<v>\d+(\.\d+)*[0-9A-Za-z.+-]*)$", RegexOptions.IgnoreCase)] private static partial Regex PyPi();

    /// <summary>按空格分开，引号内的空格保留。反斜杠是路径的一部分，不当作转义。</summary>
    public static List<string> Split(string command)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false, any = false;
        foreach (var c in command)
        {
            if (c == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(c) && !quoted) { if (any) parts.Add(sb.ToString()); sb.Clear(); any = false; }
            else { sb.Append(c); any = true; }
        }
        if (any) parts.Add(sb.ToString());
        return parts;
    }

    private static string Tool(string exe) => Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();

    /// <summary>不需要运行就能知道的信息。写法不对或没有固定版本时抛出 PluginException。</summary>
    public static PluginPackage Identify(PluginSource s, ITextCatalog text)
    {
        if (s.Transport == PluginTransport.Http)
        {
            if (!Uri.TryCreate(s.Target.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) throw new PluginException(text["plug.bad_url"]);
            if (u.Scheme == "http" && !u.IsLoopback) throw new PluginException(text["plug.need_https"]);
            if (u.UserInfo.Length > 0) throw new PluginException(text["plug.no_password_in_url"]);
            return new("http", u.Host, "");
        }
        var parts = Split(s.Target);
        if (parts.Count == 0) throw new PluginException(text["plug.no_command"]);
        switch (Tool(parts[0]))
        {
            case "npx":
            {
                var spec = After(parts, "-p", "--package") ?? parts.Skip(1).FirstOrDefault(p => !p.StartsWith('-')) ?? "";
                return Npm().Match(spec) is { Success: true } m ? new("npm", m.Groups["n"].Value, m.Groups["v"].Value) : throw new PluginException(text.Format("plug.pin_npm", spec));
            }
            case "uvx":
            {
                var spec = After(parts, "--from") ?? parts.Skip(1).FirstOrDefault(p => !p.StartsWith('-')) ?? "";
                return PyPi().Match(spec) is { Success: true } m ? new("pypi", m.Groups["n"].Value, m.Groups["v"].Value) : throw new PluginException(text.Format("plug.pin_pypi", spec));
            }
            case "npm" or "uv" or "pip" or "pipx" or "pnpm" or "yarn" or "bunx" or "docker": throw new PluginException(text["plug.unsupported_runner"]);
        }
        return new("file", parts.Skip(1).Prepend(parts[0]).FirstOrDefault(p => p.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".py", StringComparison.OrdinalIgnoreCase)) ?? parts[0], "");
    }

    private static string? After(List<string> parts, params string[] names)
    {
        for (int i = 1; i < parts.Count; i++)
        {
            if (names.Contains(parts[i])) return i + 1 < parts.Count ? parts[i + 1] : "";
            if (names.FirstOrDefault(n => n.StartsWith("--") && parts[i].StartsWith(n + "=", StringComparison.Ordinal)) is { } n) return parts[i][(n.Length + 1)..];
        }
        return null;
    }

    public string Origin(PluginSource s) => Kind switch { "npm" => "npm: " + Name, "pypi" => "PyPI: " + Name, "http" => s.Target.Trim(), _ => Name };

    /// <summary>找到真正的程序。批处理文件不能安全地传参数，所以 npx 直接用 node 运行。</summary>
    public static (string Exe, List<string> Args) Resolve(string command, ITextCatalog text)
    {
        var parts = Split(command);
        var (exe, args) = (parts[0], parts.Skip(1).ToList());
        if (Tool(exe) == "npx")
        {
            foreach (var dir in Path.IsPathFullyQualified(exe) ? [Path.GetDirectoryName(exe)!] : PathFolders())
            {
                var (node, cli) = (Path.Combine(dir, "node.exe"), Path.Combine(dir, "node_modules", "npm", "bin", "npx-cli.js"));
                if (!File.Exists(node) || !File.Exists(cli)) continue;
                if (!args.Contains("-y") && !args.Contains("--yes")) args.Insert(0, "-y"); // 没有窗口可以回答它的询问
                args.Insert(0, cli);
                return (node, args);
            }
            throw new PluginException(text["plug.no_node"]);
        }
        var found = Path.IsPathFullyQualified(exe) ? File.Exists(exe) ? exe : null
            : exe.IndexOfAny(['\\', '/']) >= 0 ? null // 相对路径会随启动位置改变
            : PathFolders().Select(d => Path.Combine(d, exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : exe + ".exe")).FirstOrDefault(File.Exists);
        if (found is null) throw new PluginException(text.Format("plug.not_found", exe));
        if (!found.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new PluginException(text["plug.exe_only"]);
        return (found, args);
    }

    private static IEnumerable<string> PathFolders() => (Environment.GetEnvironmentVariable("PATH") ?? "")
        .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim('"')).Where(Path.IsPathFullyQualified);

    /// <summary>读取许可（本机程序还有版本）。只查公开的包信息；查不到时返回空白，不阻止安装。</summary>
    public async Task<(string Version, string License)> LookUpAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            switch (Kind)
            {
                case "npm": return (Version, License(await JsonAsync(http, $"https://registry.npmjs.org/{Name.Replace("/", "%2f")}/{Uri.EscapeDataString(Version)}", ct).ConfigureAwait(false), "license"));
                case "pypi":
                    var info = (await JsonAsync(http, $"https://pypi.org/pypi/{Name}/{Uri.EscapeDataString(Version)}/json", ct).ConfigureAwait(false)).GetProperty("info");
                    return (Version, License(info, "license_expression") is { Length: > 0 } l ? l : License(info, "license"));
                case "file" when Path.IsPathFullyQualified(Name):
                    for (var (d, i) = (Path.GetDirectoryName(Name), 0); d is not null && i < 4; d = Path.GetDirectoryName(d), i++)
                    {
                        var file = Path.Combine(d, "package.json");
                        if (!File.Exists(file)) continue;
                        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false));
                        return (License(doc.RootElement, "version"), License(doc.RootElement, "license"));
                    }
                    break;
            }
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException
            || e is OperationCanceledException && !ct.IsCancellationRequested) { CoreLog.Info("没有查到插件的许可：" + e.GetType().Name); }
        return (Version, "");
    }

    private static async Task<JsonElement> JsonAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        using var r = await http.GetAsync(url, limit.Token).ConfigureAwait(false);
        if (r.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("状态 " + (int)r.StatusCode);
        return (await JsonDocument.ParseAsync(await r.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false), default, limit.Token).ConfigureAwait(false)).RootElement;
    }

    /// <summary>有些包把整篇许可正文放在这个字段，只取第一行。</summary>
    private static string License(JsonElement e, string key)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(key, out var v)) return "";
        if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("type", out var type)) v = type;
        var s = v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim().Split('\n')[0].Trim() : "";
        return s.Length > 60 ? s[..60] + "…" : s;
    }
}
