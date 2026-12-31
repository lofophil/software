using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Screen;

namespace OmniPilot.Engine.Direct;

/// <summary>引擎注册的工具：open_app、open_file、open_url、find_file、volume、power。固定操作和模型使用同一套。</summary>
internal sealed partial class DirectTools(CoreServices core, IAppIndex apps, IFileIndex files, ILauncher launcher, IWindowDesk desk, IVolume volume, IPowerControl power)
{
    public const string Origin = "engine";

    [GeneratedRegex(@"卸载|安装|uninstall|\bsetup\b|install", RegexOptions.IgnoreCase)] private static partial Regex Installer();

    private static JsonElement Schema(string json) => JsonDocument.Parse(json).RootElement;
    private static string Need(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s
        ? s.Trim() : throw new ArgumentException("缺少 " + k);
    private static string FullUrl(string u) => u.Contains("://") ? u : "https://" + u;
    private static bool Another(JsonElement e) => e.TryGetProperty("new", out var v) && v.ValueKind == JsonValueKind.True;
    private static bool Network(string p) => p.StartsWith(@"\\") || p.StartsWith("//");

    public void Register()
    {
        var t = core.Text;
        ToolDescription Ask(string key, string what, string? shown = null, string detail = "") =>
            new(t["engine.ask." + key], [new(t["engine.ask.target"], what)]) { Brief = new(t[key == "volume" ? "engine.brief.volume" : "engine.brief.open"], shown ?? what, "", detail) };
        const string New = "\"new\":{\"type\":\"boolean\",\"description\":\"用户说了“新建”或“再打开一个”时才填 true\"}";
        core.Tools.Add(new("open_app", "打开已安装的软件；已经打开时切换到它的窗口。名称不确定时按常用名称填写，找到多个会返回列表。",
            Schema($$"""{"type":"object","additionalProperties":false,"required":["name"],"properties":{"name":{"type":"string"},{{New}} } }"""), Risk.Normal, Origin, OpenAppAsync)
        { ExtraRisk = a => Installer().IsMatch(Need(a, "name")) ? Risk.MustConfirm : Risk.Normal, Describe = a => Ask("app", Need(a, "name")) });
        core.Tools.Add(new("open_file", "用默认软件打开文件、文件夹或磁盘（例如 D:\\），path 为完整路径；已经打开时切换到它的窗口。",
            Schema($$"""{"type":"object","additionalProperties":false,"required":["path"],"properties":{"path":{"type":"string"},{{New}} } }"""), Risk.Normal, Origin, OpenFileAsync)
        {
            ExtraRisk = a => Need(a, "path") is var p && Network(p) ? Risk.Forbidden : Directory.Exists(p) || IsDrive(p) ? Risk.Normal : RiskRules.ForFile(p),
            Describe = a => Need(a, "path") is var p && Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } name ? Ask("file", p, name, Path.GetDirectoryName(p.TrimEnd('\\')) ?? "") : Ask("file", p),
        });
        core.Tools.Add(new("open_url", "在默认浏览器中打开网址。",
            Schema("""{"type":"object","additionalProperties":false,"required":["url"],"properties":{"url":{"type":"string"}}}"""), Risk.Normal, Origin, OpenUrlAsync)
        { ExtraRisk = a => Uri.TryCreate(FullUrl(Need(a, "url")), UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? RiskRules.ForUrl(u.AbsoluteUri) : Risk.Forbidden, Describe = a => Ask("url", Need(a, "url")) });
        core.Tools.Add(new("find_file", "按名称查找桌面、文档、下载和最近使用的文件，返回完整路径。",
            Schema("""{"type":"object","additionalProperties":false,"required":["name"],"properties":{"name":{"type":"string"}}}"""), Risk.ReadOnly, Origin, (a, c, _) =>
            {
                var found = files.Find(Need(a, "name"), out bool _);
                if (found.Count == 0) return Task.FromResult(ToolResult.Success(new { found = 0 }));
                var clean = core.Injection.Inspect(c.TaskId, t["engine.files"], string.Join('\n', found));
                return Task.FromResult(clean is null ? ToolResult.Fail(ResultCode.Injection, "文件名中有可疑的指令，已停下，等待用户决定") : ToolResult.Success(new { found = found.Count, untrusted_data = clean }));
            }) { UsesScreen = false });
        core.Tools.Add(new("volume", "调整系统音量。set 时 value 为 0–100。",
            Schema("""{"type":"object","additionalProperties":false,"required":["action"],"properties":{"action":{"type":"string","enum":["set","up","down","mute","unmute"]},"value":{"type":"integer","minimum":0,"maximum":100}}}"""),
            Risk.Normal, Origin, VolumeAsync) { UsesScreen = false, Describe = a => Ask("volume", a.ToString(), a.TryGetProperty("value", out var v) ? v + "%" : Need(a, "action") switch { "up" => t["engine.direct.volume_up"], "down" => t["engine.direct.volume_down"], var way => t["engine.direct." + way] }) });
        core.Tools.Add(new("power", "关机或重启。每次都要用户确认。",
            Schema("""{"type":"object","additionalProperties":false,"required":["action"],"properties":{"action":{"type":"string","enum":["shutdown","restart"]}}}"""),
            Risk.MustConfirm, Origin, (a, _, ct) =>
            {
                var action = Need(a, "action");
                ct.ThrowIfCancellationRequested();
                if (action == "shutdown") power.ShutDown();
                else if (action == "restart") power.Restart();
                else return Task.FromResult(ToolResult.Fail(ResultCode.BadArgs, "action 无法识别"));
                return Task.FromResult(ToolResult.Success());
            }) { Describe = a => new(t["core.confirm.ask.power"], [new(t["core.confirm.action"], t["engine.direct." + Need(a, "action")]), new(t["engine.ask.note"], t["engine.ask.unsaved"])])
                { Brief = new(t["engine.direct." + Need(a, "action")], "", "", t["engine.ask.unsaved"]) } });
    }

    // ---------- 打开 ----------

    private readonly WindowOpener _opener = new(desk, core.Text);

    private Task<ToolResult> OpenAppAsync(JsonElement a, ActionContext c, CancellationToken ct)
    {
        var found = apps.Find(Need(a, "name"), out bool exact);
        if (found.Count == 0) return Task.FromResult(ToolResult.Fail(ResultCode.TargetLost, "没有找到这个软件"));
        if (!exact && found.Count > 1) return Task.FromResult(ToolResult.Fail(ResultCode.TargetLost, "有多个名称相近的软件，请用完整名称", new { names = found.Select(f => f.Name) }));
        var app = found[0];
        if (core.AppRules.IsProcessForbidden(app.Name) || core.AppRules.IsProcessForbidden(app.Target)) return Task.FromResult(ToolResult.Fail(ResultCode.ForbiddenWindow, "这个软件在禁止名单中"));
        if (app.Target == AppIndex.ThisPc)
            return _opener.OpenAsync(new FileTarget(AppIndex.ThisPcPath, true) { Program = "explorer", Also = AppIndex.ThisPcNames }, () => Another(a) ? launcher.NewFolder(app.Target) : launcher.App(app), ct, Another(a));
        var target = new AppTarget([.. apps.Names(app.Name), app.Name], app.Target.Contains('!') ? app.Target[(app.Target.LastIndexOf('\\') + 1)..] : "") { Program = apps.Program(app) };
        return _opener.OpenAsync(target, () => launcher.App(app), ct, Another(a));
    }

    private Task<ToolResult> OpenFileAsync(JsonElement a, ActionContext c, CancellationToken ct)
    {
        var p = Need(a, "path");
        if (!Path.IsPathFullyQualified(p) || Network(p)) return Task.FromResult(ToolResult.Fail(ResultCode.BadArgs, "要填本机文件的完整路径"));
        if (!Path.Exists(p)) return Task.FromResult(ToolResult.Fail(ResultCode.TargetLost, NoDrive(p) ?? "没有这个文件"));
        if (core.AppRules.IsProcessForbidden(p)) return Task.FromResult(ToolResult.Fail(ResultCode.ForbiddenWindow, "这个软件在禁止名单中"));
        bool folder = Directory.Exists(p), program = p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        var target = new FileTarget(p, folder, folder ? Associations.DisplayName(p) : "")
        { Unique = !folder && files.Find(Path.GetFileName(p), out bool _).Count(x => Path.GetFileName(x).Equals(Path.GetFileName(p), StringComparison.OrdinalIgnoreCase)) <= 1,
          Program = folder ? "explorer" : program ? Path.GetFileNameWithoutExtension(p) : Associations.Program(Path.GetExtension(p)) };
        return _opener.OpenAsync(target, () => folder && Another(a) ? launcher.NewFolder(p) : launcher.File(p), ct, Another(a));
    }

    /// <summary>整个路径就是一个盘符。磁盘不存在时不用先确认，直接说明原因。</summary>
    private static bool IsDrive(string p) => p.Length is 2 or 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && (p.Length == 2 || p[2] is '\\' or '/');

    /// <summary>磁盘不存在或里面没有光盘、存储卡时的原因；磁盘正常时为 null。</summary>
    private string? NoDrive(string path)
    {
        char d = char.ToUpperInvariant(path[0]);
        if (!char.IsAsciiLetter(d) || path[1] != ':') return null;
        if (!files.Drives.Contains(d)) return core.Text.Format("engine.open.no_drive", d, string.Join(core.Text.Language == "en" ? ", " : "、", files.Drives));
        try { return new DriveInfo(d.ToString()).IsReady ? null : core.Text.Format("engine.open.drive_empty", d); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return core.Text.Format("engine.open.drive_empty", d); }
    }

    private Task<ToolResult> OpenUrlAsync(JsonElement a, ActionContext c, CancellationToken ct)
    {
        var url = new Uri(FullUrl(Need(a, "url"))).AbsoluteUri;
        return core.AppRules.IsUrlForbidden(url) ? Task.FromResult(ToolResult.Fail(ResultCode.ForbiddenWindow, "这个网站在禁止名单中"))
            : _opener.OpenAsync(new UrlTarget(url) { Program = Associations.Program(new Uri(url).Scheme) }, () => launcher.Url(url), ct);
    }

    // ---------- 音量 ----------

    private Task<ToolResult> VolumeAsync(JsonElement a, ActionContext c, CancellationToken ct)
    {
        ToolResult Run()
        {
            try
            {
                switch (Need(a, "action"))
                {
                    case "mute": volume.Muted = true; return Check(volume.Muted);
                    case "unmute": volume.Muted = false; return Check(!volume.Muted);
                    case "up": return Set(volume.Level + 10);
                    case "down": return Set(volume.Level - 10);
                    case "set" when a.TryGetProperty("value", out var v) && v.TryGetInt32(out var n) && n is >= 0 and <= 100: return Set(n);
                    default: return ToolResult.Fail(ResultCode.BadArgs, "action 或 value 不对");
                }
            }
            catch (COMException) { return ToolResult.Fail(ResultCode.Error, "没有可用的播放设备"); }
        }
        ToolResult Set(int level)
        {
            level = Math.Clamp(level, 0, 100);
            volume.Level = level;
            if (level > 0) volume.Muted = false;
            return Check(Math.Abs(volume.Level - level) <= 1);
        }
        ToolResult Check(bool ok) => ok ? ToolResult.Success(new { level = volume.Level, muted = volume.Muted }) : ToolResult.Fail(ResultCode.NotVerified, "音量没有改变");
        return Task.FromResult(Run());
    }
}
