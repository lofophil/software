using System.Collections.Concurrent;
using System.Text.Json;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Screen;

namespace OmniPilot.App.Games;

/// <summary>
/// 辅助打游戏：game_keys 按顺序按住几个键，适合剧情类和单机键盘游戏。和其他工具一样经过闸门。
/// 有反作弊或条款禁止代操作的网络游戏不发送按键，只能看画面和标注指导。
/// </summary>
public sealed class GameTool : IDisposable
{
    public const string Name = "game_keys", Origin = "OmniPilot";
    public const int MaxSteps = 20, MaxStepMs = 5000, MaxTotalMs = 15000;

    private sealed record Step(IReadOnlyList<ushort> Keys, int Ms);

    private static readonly Dictionary<string, ushort> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28, ["space"] = 0x20, ["shift"] = 0x10, ["tab"] = 0x09,
    };

    private readonly CoreServices _core;
    private readonly IGameDevice _device;
    private readonly object _lock = new();
    private readonly List<ushort> _held = [];
    /// <summary>已经给用户看过的请求，和当时的程序、网站，防止确认后换成别的窗口或网页。</summary>
    private readonly ConcurrentDictionary<string, string> _shown = new();

    internal GameTool(CoreServices core, IGameDevice? device)
    {
        (_core, _device) = (core, device ?? new SystemGameDevice(core));
        core.Stop.Stopped += OnStopped;
    }

    // ---------- 允许的游戏 ----------

    /// <summary>同意过一次的游戏。浏览器不算：同一个程序里可能是任何网页，所以每次都要确认，以前记下的也不再有效。</summary>
    public IReadOnlyList<string> Allowed => [.. _core.Settings.Get(AppKeys.Games, Array.Empty<string>()).Where(p => !Browsers.Is(p))];
    private bool IsAllowed(string process) => Allowed.Contains(process, StringComparer.OrdinalIgnoreCase);
    public void Forget(string process) => _core.Settings.Set(AppKeys.Games, Allowed.Where(g => !g.Equals(process, StringComparison.OrdinalIgnoreCase)).ToArray());

    // ---------- 工具 ----------

    internal void Register() => _core.Tools.Add(new(Name,
        "辅助玩单机键盘游戏：按顺序按住按键，最后返回新的画面。keys 可以同时按几个键，空数组表示等待。每次最多 15 秒，看过画面再决定下一次。"
        + "你有几秒延迟，不适合需要立即反应的操作。原神等网络游戏会被拒绝，这时用 observe 看画面，用 point_at 和文字指导。不要用它在普通软件中输入文字。",
        JsonDocument.Parse($$"""
            {"type":"object","additionalProperties":false,"required":["steps"],"properties":{
            "window":{"type":"string","description":"游戏的窗口标题或程序名；不填为正在用的窗口"},
            "steps":{"type":"array","minItems":1,"maxItems":{{MaxSteps}},"items":{"type":"object","additionalProperties":false,"required":["keys","ms"],"properties":{
            "keys":{"type":"array","maxItems":4,"items":{"type":"string","description":"left、right、up、down、space、shift、tab、一个字母或数字"} },
            "ms":{"type":"integer","minimum":30,"maximum":{{MaxStepMs}} } } } } } }
            """).RootElement, Risk.Normal, Origin, RunAsync)
    {
        ExtraRisk = a =>
        {
            Parse(a);
            return Target(a) switch
            {
                { } w when OnlineGames.MayBeGame(w) => Risk.UserOnly,
                { } w when IsAllowed(w.Process) => Risk.Normal,
                _ => Risk.MustConfirm, // 第一次使用要确认；浏览器每次都要确认
            };
        },
        Describe = a =>
        {
            var w = Target(a);
            bool browser = w is not null && Browsers.Is(w.Process);
            var url = browser ? Task.Run(() => _device.UrlAsync(w!, CancellationToken.None)).GetAwaiter().GetResult() : null;
            _shown[a.GetRawText()] = Mark(w, url);
            var t = _core.Text;
            var steps = string.Join(t.Language == "en" ? ", " : "，", Parse(a).Select(s => $"{(s.Keys.Count == 0 ? t["app.game.wait"] : string.Join("+", s.Keys.Select(KeyName)))} {s.Ms / 1000.0:0.##} s"));
            var items = new List<ConfirmDetail> { new(t["app.game.window"], w is null ? "" : $"{w.Title}（{w.Process}）"), new(t["app.game.keys"], steps) };
            if (browser)
            {
                items.Insert(1, new(t["app.game.page"], url is { Length: > 0 } ? url.Length > 120 ? url[..120] + "…" : url : t["app.game.page_unknown"]));
                items.Add(new(t["app.game.browser"], t["app.game.browser_text"]));
            }
            else if (w is not null && !IsAllowed(w.Process)) items.Add(new(t["app.game.first"], t["app.game.first_text"]));
            return new(t["app.game.ask"], items) { Brief = new(t["app.game.keys"], steps, "", string.Join(" · ", new[] { w?.Title ?? "", browser ? url is { Length: > 0 } ? url : t["app.game.page_unknown"] : "" }.Where(x => x.Length > 0))) };
        },
    });

    private WindowRef? Target(JsonElement a) => _device.Find(a.TryGetProperty("window", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null);

    /// <summary>程序和网站，确认时和按键前要相同。网页游戏的网址后半部分会变，所以只比较网站。</summary>
    private static string Mark(WindowRef? w, string? url) => (w?.Process ?? "") + "\n"
        + (url is not { Length: > 0 } ? "" : Uri.TryCreate(url.Contains("://") ? url : "https://" + url, UriKind.Absolute, out var u) ? u.Host : url);

    /// <summary>名单检查。浏览器要用现在的实际网址检查，并且必须是用户刚才确认的网站。</summary>
    private async Task<ToolResult?> RefuseAsync(WindowRef w, string? shown, CancellationToken ct)
    {
        bool browser = Browsers.Is(w.Process);
        var url = browser ? await _device.UrlAsync(w, ct).ConfigureAwait(false) : null;
        if (((AppRules)_core.AppRules).IsForbidden(w, url)) return ToolResult.Fail(ResultCode.ForbiddenWindow, "这个窗口在禁止名单中，请用户自己操作");
        return (browser || !IsAllowed(w.Process)) && (w.Process.Length == 0 || shown != Mark(w, url)) ? ToolResult.Fail(ResultCode.WindowChanged, "窗口或网页变了，没有按键") : null;
    }

    private static string KeyName(ushort vk) => Named.FirstOrDefault(p => p.Value == vk).Key ?? ((char)vk).ToString();

    /// <summary>只接受游戏常用的键；Ctrl、Alt、Win、Enter、Delete 等不能用，避免触发系统或软件的命令。</summary>
    private static List<Step> Parse(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("steps", out var all) || all.ValueKind != JsonValueKind.Array) throw new ArgumentException("缺少 steps");
        var steps = new List<Step>();
        foreach (var s in all.EnumerateArray())
        {
            if (!s.TryGetProperty("ms", out var m) || !m.TryGetInt32(out var ms) || ms is < 30 or > MaxStepMs) throw new ArgumentException($"ms 要在 30 到 {MaxStepMs} 之间");
            if (!s.TryGetProperty("keys", out var ks) || ks.ValueKind != JsonValueKind.Array || ks.GetArrayLength() > 4) throw new ArgumentException("keys 不对，最多同时按 4 个键");
            steps.Add(new([.. ks.EnumerateArray().Select(k => Key(k.GetString() ?? "")).Distinct()], ms));
        }
        if (steps.Count is 0 or > MaxSteps) throw new ArgumentException($"steps 要有 1 到 {MaxSteps} 项");
        if (steps.Sum(s => s.Ms) > MaxTotalMs) throw new ArgumentException($"总时间不能超过 {MaxTotalMs / 1000} 秒");
        return steps;
    }

    private static ushort Key(string s) => Named.TryGetValue(s, out var vk) ? vk
        : s.Length == 1 && char.IsAsciiLetterOrDigit(s[0]) ? char.ToUpperInvariant(s[0]) : throw new ArgumentException("不能使用这个键：" + s);

    private async Task<ToolResult> RunAsync(JsonElement args, ActionContext c, CancellationToken ct)
    {
        var steps = Parse(args);
        var screen = _core.Stop.ScreenToken;
        _shown.TryRemove(args.GetRawText(), out var shown);
        if (Target(args) is not { } w) return ToolResult.Fail(ResultCode.NoWindow, "没有找到游戏窗口");
        if (OnlineGames.MayBeGame(w)) return ToolResult.Fail(ResultCode.UserOnly, "这个网络游戏只能指导，不能代替操作");
        if (await RefuseAsync(w, shown, ct).ConfigureAwait(false) is { } no) return no;
        if (!Browsers.Is(w.Process) && !IsAllowed(w.Process)) _core.Settings.Set(AppKeys.Games, Allowed.Append(w.Process).ToArray());
        if (_device.Unavailable(w) is { } why) return ToolResult.Fail(why, why == ResultCode.Locked ? "屏幕已锁定或远程会话已断开" : "这个游戏以管理员身份运行，本软件不能操作");

        using var lease = await _core.Lease.AcquireAsync(ct).ConfigureAwait(false);
        await _device.MouseStillAsync(ct).ConfigureAwait(false);
        using var operation = _core.Stop.BeginOperation();
        if (!await _device.ActivateAsync(w, ct).ConfigureAwait(false)) return ToolResult.Fail(ResultCode.WindowChanged, "不能切换到游戏窗口，请用户先点一下游戏");
        // 排队等待期间网页可能变了
        if (Browsers.Is(w.Process) && await RefuseAsync(w, shown, ct).ConfigureAwait(false) is { } changed) return changed;
        int done = 0;
        bool away = false;
        try
        {
            foreach (var s in steps)
            {
                // 连续按住的键不松开再按，移动才不会停顿
                Hold(s.Keys, ct, screen);
                for (long end = Environment.TickCount64 + s.Ms; Environment.TickCount64 < end;)
                {
                    await Task.Delay((int)Math.Clamp(end - Environment.TickCount64, 1, 30), ct).ConfigureAwait(false);
                    if (screen.IsCancellationRequested) throw new OperationCanceledException(screen);
                    if (away = !_device.InFront(w)) break;
                }
                if (away) break;
                done++;
            }
        }
        finally { Release(); }
        if (away) return ToolResult.Fail(ResultCode.WindowChanged, $"前台换成了别的窗口，已松开按键。完成了 {done} 步，还有 {steps.Count - done} 步没有做");

        // 附上按键后的画面，模型不用再单独调用 observe
        var after = await _core.Gate.InvokeAsync("observe", JsonSerializer.SerializeToElement(new { window = w.Title.Length > 0 ? w.Title : w.Process, screenshot = true }), c, ct).ConfigureAwait(false);
        if (after.Code == ResultCode.Injection) return after;
        return ToolResult.Success(new { steps = done, after = JsonDocument.Parse(after.Json).RootElement }, after.ImagePng);
    }

    // ---------- 按键 ----------

    /// <summary>让按着的键正好是 keys。停止后不会再按下新的键。</summary>
    private void Hold(IReadOnlyList<ushort> keys, CancellationToken ct, CancellationToken screen)
    {
        lock (_lock)
        {
            ct.ThrowIfCancellationRequested();
            screen.ThrowIfCancellationRequested();
            foreach (var k in _held.Except(keys).ToList()) { _device.Send(k, true); _held.Remove(k); }
            foreach (var k in keys.Except(_held).ToList()) { _held.Add(k); _device.Send(k, false); }
        }
    }

    private void Release()
    {
        lock (_lock)
        {
            foreach (var k in _held.ToList())
                try { _device.Send(k, true); _held.Remove(k); }
                catch (InvalidOperationException e) { Core.Store.CoreLog.Warn("释放游戏按键失败：" + e.Message); }
        }
    }

    private void OnStopped(StopReason r) => Release();

    public void Dispose() { _core.Stop.Stopped -= OnStopped; Release(); }
}
