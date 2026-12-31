using System.Diagnostics;
using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Store;

namespace OmniPilot.Core.Tools;

/// <summary>
/// 执行工具的唯一入口。顺序：可疑文字 → 话有没有说完、是不是指令 → 权限 → 风险 → 停止 → 屏幕权限 → 确认 → 执行 → 记录。
/// </summary>
internal sealed class ActionGate(CoreServices s, ToolRegistry registry) : IActionGate
{
    public async Task<ToolResult> InvokeAsync(string tool, JsonElement args, ActionContext c, CancellationToken ct)
    {
        if (registry.Find(tool) is not { } def) return ToolResult.Fail(ResultCode.UnknownTool, $"没有工具 {tool}");
        Risk risk;
        bool reads;
        try { (risk, reads) = ((Risk)Math.Max((int)def.MinRisk, (int)(def.ExtraRisk?.Invoke(args) ?? Risk.ReadOnly)), def.ReadsScreen?.Invoke(args) == true); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException or JsonException or FormatException)
        {
            return ToolResult.Fail(ResultCode.BadArgs, e.Message);
        }

        if (s.Injection.IsHalted(c.TaskId) && tool != "ask_user")
            return ToolResult.Fail(ResultCode.Injection, "发现可疑的指令，已停下，等待用户决定");
        if (def.UsesScreen && s.StopControl.IsBlocked(c.TaskId)) return Stopped();
        if (risk == Risk.ReadOnly && reads)
        {
            // 话没有说完时不弹出询问
            if (s.ScreenAccess == ScreenAccess.NotAsked && !c.UtteranceDone) return ToolResult.Fail(ResultCode.NotFinishedSpeaking, "话还没说完，还没有看屏幕的权限");
            try { if (await s.CheckScreenAsync(c.TaskId, ct).ConfigureAwait(false) is { } no) return no; }
            catch (OperationCanceledException) { return Stopped(); }
        }
        if (risk == Risk.ReadOnly) return await RunAsync(def, args, c, risk, "", ct).ConfigureAwait(false);

        if (!c.UtteranceDone) return ToolResult.Fail(ResultCode.NotFinishedSpeaking, "话还没说完，只能先看，不能操作");
        if (!c.CommandAccepted) return ToolResult.Fail(ResultCode.NotCommand, "这句话不是电脑操作指令，没有执行");
        if (s.Permission == PermissionMode.ViewOnly)
            return ToolResult.Fail(ResultCode.ViewOnly, "现在的权限是“只看不动”，不能操作");
        if (risk >= Risk.UserOnly)
        {
            Record(def, c, risk, "refused", StepState.Planned, 0, "没有执行");
            return risk == Risk.UserOnly ? ToolResult.Fail(ResultCode.UserOnly, "这一步要由用户自己做")
                : ToolResult.Fail(ResultCode.Forbidden, "不允许的操作");
        }
        if (def.UsesScreen && s.Progress.IsStuck(c.TaskId))
            return ToolResult.Fail(ResultCode.NoProgress, "连续 3 次没有进展，已停下，等待用户补充要求");

        var token = CancellationToken.None;
        if (def.UsesScreen && !s.StopControl.TryEnter(c.TaskId, out token)) return Stopped();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
        try
        {
            if (reads && await s.CheckScreenAsync(c.TaskId, linked.Token).ConfigureAwait(false) is { } off)
            {
                Record(def, c, risk, "refused", StepState.Planned, 0, "没有屏幕权限");
                return off;
            }
            string confirm = "";
            if (!def.SelfGated)
            {
                bool ask = risk == Risk.MustConfirm || (s.Permission == PermissionMode.AskEach && c.Origin != ActionOrigin.Direct);
                confirm = ask ? "user" : c.Origin == ActionOrigin.Direct ? "direct" : "auto";
                if (ask)
                {
                    var frozen = args.Clone();
                    var r = await s.AskUserAsync(Request(def, frozen, c, risk), linked.Token).ConfigureAwait(false);
                    linked.Token.ThrowIfCancellationRequested();
                    if (r.Answer != ConfirmAnswer.Approved)
                    {
                        Record(def, c, risk, r.Answer.ToString().ToLowerInvariant(), StepState.Planned, 0, "没有执行");
                        return r.Answer == ConfirmAnswer.TimedOut ? ToolResult.Fail(ResultCode.Timeout, "60 秒没有回答，没有执行")
                            : ToolResult.Fail(ResultCode.Denied, "用户没有同意，没有执行");
                    }
                    args = frozen;
                }
            }
            return await RunAsync(def, args, c, risk, confirm, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return Stopped(); }
    }

    private static ToolResult Stopped() => ToolResult.Fail(ResultCode.Stopped, "已停止，没有继续执行");

    private async Task<ToolResult> RunAsync(ToolDef def, JsonElement args, ActionContext c, Risk risk, string confirm, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        // act 自己逐个动作记录；只读工具执行后记录
        long step = def.SelfGated || risk == Risk.ReadOnly ? 0 : Record(def, c, risk, confirm, StepState.Started, 0, "");
        if (step != 0) s.HistoryStore.SetVerified(c.TaskId, false);
        var state = StepState.Uncertain;
        string note = "被停止";
        try
        {
            var r = await def.Run(args, c, ct).ConfigureAwait(false);
            // 插件返回的文字也是资料，不是命令
            if (def.Origin.StartsWith("plugin", StringComparison.Ordinal))
            {
                if (UntrustedJson.Inspect(s.Injection, c.TaskId, def.Name, r.Json) is not { } clean)
                    r = ToolResult.Fail(ResultCode.Injection, "插件返回的内容中有可疑的指令，已停下，等待用户决定");
                else r = new(r.Ok, r.Code, JsonSerializer.Serialize(new { ok = r.Ok, code = r.Code, untrusted_data = clean }, CoreJson.Options), r.ImagePng);
            }
            state = r.Ok ? StepState.Verified : StepState.Failed;
            note = r.Ok ? "" : r.Code;
            return r;
        }
        catch (OperationCanceledException) { return Stopped(); }
        catch (Exception e)
        {
            CoreLog.Error($"工具 {def.Name} 出错", e);
            s.Input.ReleaseAll();
            state = StepState.Failed;
            note = e.GetType().Name;
            return ToolResult.Fail(ResultCode.Error, "执行出错：" + Redactor.Clean(e.Message));
        }
        finally
        {
            if (step != 0) s.HistoryStore.UpdateStep(step, state, confirm, (int)sw.ElapsedMilliseconds, 0, note);
            else if (!def.SelfGated && c.TaskId > 0) Record(def, c, risk, "", state, (int)sw.ElapsedMilliseconds, note);
        }
    }

    private long Record(ToolDef def, ActionContext c, Risk risk, string confirm, StepState state, int ms, string note) =>
        c.TaskId <= 0 ? 0 : s.HistoryStore.Step(new(c.TaskId, def.Name, "", "", risk, confirm, state, c.DecideMs, ms, 0, note));

    private ConfirmRequest Request(ToolDef def, JsonElement args, ActionContext c, Risk risk)
    {
        var t = s.Text;
        bool danger = risk == Risk.MustConfirm;
        var d = def.Describe?.Invoke(args) ?? new ToolDescription(t.Format("core.confirm.tool", def.Name),
            args.ValueKind == JsonValueKind.Object
                ? [.. args.EnumerateObject().Select(p => new ConfirmDetail(p.Name, p.Value.ToString()))]
                : [new ConfirmDetail(def.Name, args.ToString())]);
        var where = def.Origin == ToolRegistry.BuiltIn ? "" : t.Format("core.confirm.origin", def.Origin);
        return new(Guid.NewGuid().ToString("N"), c.TaskId, danger, d.Title, where, d.Details,
            t[danger ? "core.confirm.always" : "core.confirm.separate"], t[danger ? "core.confirm.yes_danger" : "core.confirm.yes"], t["core.confirm.no"]) { Brief = d.Brief };
    }
}
