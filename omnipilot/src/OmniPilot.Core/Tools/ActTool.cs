using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Interop;
using OmniPilot.Core.Overlay;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using OmniPilot.Core.Verify;

namespace OmniPilot.Core.Tools;

/// <summary>同一时间只有一个任务操作屏幕，其他任务排队。</summary>
public sealed class ScreenLease
{
    private readonly SemaphoreSlim _one = new(1, 1);
    public async Task<IDisposable> AcquireAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        return new Release(_one);
    }
    private sealed class Release(SemaphoreSlim s) : IDisposable
    {
        private SemaphoreSlim? _s = s;
        public void Dispose() => Interlocked.Exchange(ref _s, null)?.Release();
    }
}

/// <summary>
/// 执行动作。每个动作：核对窗口和控件 → 判断风险 → 需要时确认 → 再核对 → 执行 → 检查结果。
/// 任何一步不对就停止这一批，并把没有执行的动作告诉模型。
/// </summary>
internal sealed class ActTool(CoreServices services)
{
    private readonly CoreServices s = services;
    private sealed record Plan(ActionItem Action, UiNode? Target, UiNode? Drop, PixelPoint? Point, PixelPoint? DropPoint, RiskVerdict Verdict, RiskInput Input);
    private sealed class Halt(string code, string message) : Exception(message) { public string Code { get; } = code; }

    public async Task<ToolResult> RunAsync(JsonElement args, ActionContext c, CancellationToken ct)
    {
        ActRequest req;
        try { req = ActRequest.Parse(args, c.ObservationId); }
        catch (ArgumentException e) { return ToolResult.Fail(ResultCode.BadArgs, e.Message); }

        if (req.OnlyMoves) return await MoveAsync(req.Actions, c, ct).ConfigureAwait(false);

        Observation? obs = s.Observer.Get(req.Observation);
        if (obs is null && (c.Origin != ActionOrigin.Direct || req.Observation != 0))
            return ToolResult.Fail(ResultCode.Stale, "观察编号不存在或已过期，请先调用 observe");
        // 用户直接说出的固定操作（如滚动、复制）不需要先观察，对正在用的窗口执行
        var window = obs?.Window ?? s.CurrentWindow();
        if (window is null) return ToolResult.Fail(ResultCode.NoWindow, "没有可以操作的窗口");

        using var lease = await s.Lease.AcquireAsync(ct).ConfigureAwait(false);
        await s.StopControl.WaitMouseStillAsync(ct).ConfigureAwait(false);
        using var operation = s.StopControl.BeginOperation();
        using var seeing = s.BeginSeeing(window);
        var done = new List<object>();
        Halt? halt = null;
        try
        {
            if (s.Monitor is { Installed: false }) throw new Halt(ResultCode.Error, "停止功能没有准备好，不能操作屏幕");
            var url = await CheckWindowAsync(window, ct).ConfigureAwait(false);
            Focus(window, ct);
            await ExecuteAllAsync(req.Actions, obs, window, url, c, done, ct).ConfigureAwait(false);
        }
        catch (Halt h) { halt = h; }
        finally { s.Input.ReleaseAll(); }

        // 附上新的观察，模型不用再单独调用 observe。只看目标窗口和它自己的对话框、菜单；窗口已经关闭时不看别的窗口
        ToolResult? after = null;
        s.Touched(c.TaskId, window);
        bool closed = !WindowService.IsOpen(window);
        if (!closed) s.NoteWindow(window);
        if (!closed && halt?.Code is not (ResultCode.ForbiddenWindow or ResultCode.ElevatedWindow))
        {
            try { after = await s.CoreTools.ObserveWindowAsync(Front(window), false, c.TaskId, ct).ConfigureAwait(false); }
            catch (InvalidOperationException e) { CoreLog.Info("操作后没有看到窗口：" + e.Message); }
            // 观察途中关闭的话，截到的可能是它后面的窗口
            if (closed = !WindowService.IsOpen(window)) after = null;
        }
        if (after?.Code == ResultCode.Injection) return after;
        var data = new { done, not_executed = req.Actions.Count - done.Count, window = closed ? "窗口已关闭" : null, after = after is null ? (JsonElement?)null : JsonDocument.Parse(after.Json).RootElement };
        return halt is null ? ToolResult.Success(data, after?.ImagePng) : ToolResult.Fail(halt.Code, closed && halt.Code == ResultCode.WindowChanged ? "窗口已关闭" : halt.Message, data, after?.ImagePng);
    }

    // ---------- 只移动鼠标 ----------

    /// <summary>“鼠标移到左边”“鼠标往下一点”等：不看屏幕，也不切换窗口。用户自己动鼠标时马上停下。</summary>
    private async Task<ToolResult> MoveAsync(IReadOnlyList<ActionItem> actions, ActionContext c, CancellationToken ct)
    {
        if (!WindowService.DesktopAvailable()) return ToolResult.Fail(ResultCode.Locked, "屏幕已锁定或远程会话已断开");
        if (s.Monitor is { Installed: false }) return ToolResult.Fail(ResultCode.Error, "停止功能没有准备好，不能操作屏幕");
        using var lease = await s.Lease.AcquireAsync(ct).ConfigureAwait(false);
        await s.StopControl.WaitMouseStillAsync(ct).ConfigureAwait(false);
        using var operation = s.StopControl.BeginOperation();
        foreach (var a in actions)
        {
            var sw = Stopwatch.StartNew();
            var from = s.Input.Cursor;
            var to = Goal(a, from, s.Input.Desktop);
            string confirm = c.Origin == ActionOrigin.Direct ? "direct" : "auto";
            long id = s.HistoryStore.Step(new(c.TaskId, "act.move", "", a.To ?? $"{a.Dx},{a.Dy}", Risk.Normal, confirm, StepState.Started, c.DecideMs));
            bool there = false;
            try { there = await s.Input.GlideAsync(to, ct).ConfigureAwait(false); }
            finally { s.HistoryStore.UpdateStep(id, there ? StepState.Verified : StepState.Failed, confirm, (int)sw.ElapsedMilliseconds, 0, there ? to == from ? "已经在屏幕边上" : "" : "鼠标没有到达"); }
            if (there) continue;
            // 没有到达只有一个原因：用户在动鼠标
            s.StopControl.Stop(StopReason.UserMouse);
            return ToolResult.Fail(ResultCode.Stopped, "用户移动了鼠标，已停止");
        }
        return ToolResult.Success();
    }

    /// <summary>move 要去的位置：现在这块屏幕的左边、右边等，离边缘留一点距离；或者从现在的位置移动一段，不会离开屏幕。</summary>
    internal static PixelPoint Goal(ActionItem a, PixelPoint from, VirtualDesktop d)
    {
        var m = d.MonitorOf(from);
        var k = m.Work;
        if (a.To is not { } to)
        {
            var p = new PixelPoint(from.X + (int)(a.Dx * m.Scale), from.Y + (int)(a.Dy * m.Scale));
            return d.OnScreen(p) ? p : new(Math.Clamp(p.X, m.Bounds.X, m.Bounds.Right - 1), Math.Clamp(p.Y, m.Bounds.Y, m.Bounds.Bottom - 1));
        }
        int gap = (int)(40 * m.Scale);
        return new(to.EndsWith("left") ? k.X + gap : to.EndsWith("right") ? k.Right - gap : to == "center" ? k.Center.X : from.X,
            to.StartsWith("top") ? k.Y + gap : to.StartsWith("bottom") ? k.Bottom - gap : to == "center" ? k.Center.Y : from.Y);
    }

    /// <summary>名单、管理员窗口和锁屏检查。返回浏览器网址。</summary>
    private async Task<string?> CheckWindowAsync(WindowRef w, CancellationToken ct)
    {
        if (!WindowService.DesktopAvailable()) throw new Halt(ResultCode.Locked, "屏幕已锁定或远程会话已断开");
        var now = WindowService.Get(w.Hwnd);
        if (now is null || !now.SameWindow(w)) throw new Halt(ResultCode.WindowChanged, "窗口已关闭");
        var url = await s.Observer.UrlAsync(now, ct).ConfigureAwait(false);
        if (s.Rules.IsForbidden(now, url)) throw new Halt(ResultCode.ForbiddenWindow, "这个窗口在禁止名单中，请用户自己操作");
        if (OnlineGames.IsGameWindow(now)) throw new Halt(ResultCode.UserOnly, "这个网络游戏只能看画面和指导，不能代替操作");
        if (WindowService.IsElevatedAbove(now)) throw new Halt(ResultCode.ElevatedWindow, "这是管理员窗口，本软件不能操作，请用户处理");
        return url;
    }

    private void Focus(WindowRef w, CancellationToken ct)
    {
        if (!Activate(w, ct)) throw new Halt(ResultCode.WindowChanged, "不能把目标窗口切换到前面");
    }

    /// <summary>把窗口切换到前台，返回是否成功。</summary>
    internal bool Activate(WindowRef w, CancellationToken ct)
    {
        for (int i = 0; i < 3; i++)
        {
            var fg = WindowService.Foreground();
            if (fg is not null && (fg.Hwnd == w.Hwnd || WindowService.IsPopupOf(fg, w))) return true;
            if (Native.IsIconic(w.Hwnd)) Native.ShowWindow(w.Hwnd, 9);
            s.Input.Nudge(ct);
            if (i > 0 && fg is not null)
            {
                uint mine = Native.GetCurrentThreadId(), other = Native.GetWindowThreadProcessId(fg.Hwnd, out _);
                Native.AttachThreadInput(mine, other, true);
                Native.BringWindowToTop(w.Hwnd);
                Native.SetForegroundWindow(w.Hwnd);
                Native.AttachThreadInput(mine, other, false);
            }
            else Native.SetForegroundWindow(w.Hwnd);
            for (int j = 0; j < 40 && WindowService.Foreground()?.Hwnd != w.Hwnd; j++) ct.WaitHandle.WaitOne(5);
            ct.ThrowIfCancellationRequested();
        }
        return StillInFront(w);
    }

    /// <summary>前台必须是目标窗口或它的菜单、对话框，否则键盘输入会进入别的软件。</summary>
    private static bool StillInFront(WindowRef w) =>
        WindowService.Foreground() is { } fg && (fg.Hwnd == w.Hwnd || WindowService.IsPopupOf(fg, w));

    private async Task ExecuteAllAsync(IReadOnlyList<ActionItem> actions, Observation? obs, WindowRef w, string? url,
        ActionContext c, List<object> done, CancellationToken ct)
    {
        var mode = s.Permission;
        var approved = new Dictionary<int, string>(); // 动作序号 → 确认时的摘要
        for (int i = 0; i < actions.Count; i++)
        {
            var step = Stopwatch.StartNew();
            if (i > 0) url = await CheckWindowAsync(w, ct).ConfigureAwait(false);
            if (!StillInFront(w))
            {
                if (i > 0) throw new Halt(ResultCode.WindowChanged, "前台换成了别的窗口，其余动作没有执行");
                Focus(w, ct);
            }
            string confirm = "";
            Plan p;
            for (int round = 0; ; round++)
            {
                p = await PrepareAsync(actions[i], obs, w, url, c, null, ct).ConfigureAwait(false);
                Refuse(p, c, w);
                bool danger = p.Verdict.Risk == Risk.MustConfirm;
                bool ask = danger || (c.Origin != ActionOrigin.Direct && mode == PermissionMode.AskEach) || (p.Verdict.Unknown && mode == PermissionMode.Auto && c.Origin != ActionOrigin.Direct);
                if (!ask) { confirm = c.Origin == ActionOrigin.Direct ? "direct" : "auto"; break; }
                var digest = Digest(p, w, danger ? await FieldsAsync(w, ct).ConfigureAwait(false) : null);
                if (approved.TryGetValue(i, out var ok) && ok == digest) { confirm = "user"; break; }
                if (round >= 3) throw new Halt(ResultCode.TargetLost, "内容一直在变化，没有执行");
                await AskAsync(actions, i, p, obs, w, url, c, danger, approved, ct).ConfigureAwait(false);
                // 确认后回到循环开头，重新核对窗口、控件和内容
                await CheckWindowAsync(w, ct).ConfigureAwait(false);
                if (!StillInFront(w)) Focus(w, ct);
            }
            await RunOneAsync(p, i, actions.Count, w, c, confirm, step, done, ct).ConfigureAwait(false);
        }
    }

    private void Refuse(Plan p, ActionContext c, WindowRef w)
    {
        if (p.Verdict.Risk < Risk.UserOnly) return;
        var why = s.Text["core.risk." + p.Verdict.Category];
        Record(p, w, c, StepState.Planned, "refused", 0, 0, why);
        throw p.Verdict.Risk == Risk.UserOnly
            ? new Halt(ResultCode.UserOnly, $"这一步要由用户自己做：{why}")
            : new Halt(ResultCode.Forbidden, $"不允许的操作：{why}");
    }

    // ---------- 找到目标 ----------

    private async Task<T> UiaAsync<T>(Func<FlaUI.UIA3.UIA3Automation, T> f, T fallback, CancellationToken ct, int ms = 800)
    {
        try { return await s.Observer.Uia.RunAsync(f, TimeSpan.FromMilliseconds(ms), ct).ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException && UiReader.IsGone(e)) { return fallback; }
    }

    /// <summary>predictedFocus 只在列出一批动作时使用：前面的点击还没有执行，先假定焦点会到那里。</summary>
    private async Task<Plan> PrepareAsync(ActionItem a, Observation? obs, WindowRef w, string? url, ActionContext c, UiNode? predictedFocus, CancellationToken ct)
    {
        UiNode? target = null, drop = null;
        PixelPoint? point = null, dropPoint = null;
        if (a.Kind is ActionKind.Type or ActionKind.Keys && !a.HasTarget)
            target = predictedFocus ?? await UiaAsync(UiReader.Focused, null, ct).ConfigureAwait(false);
        else if (a.HasTarget)
            (target, point) = await LocateAsync(a.Node, a.X, a.Y, obs, w, ct).ConfigureAwait(false);
        else if (a.Kind == ActionKind.Scroll) point = w.Bounds.Center;
        else if (a.Kind == ActionKind.Move) point = Goal(a, s.Input.Cursor, VirtualDesktop.Current());
        // 用户直接说“输入……”时没有看过窗口：光标明显不在可以写字的地方就不输入，否则每个字母都可能是快捷键
        if (a.Kind == ActionKind.Type && !a.HasTarget && c.Origin == ActionOrigin.Direct && target is { IsOpaque: false, IsTextInput: false })
            throw new Halt(ResultCode.TargetLost, s.Text["core.type.no_caret"]);
        if (a.HasTarget && !AcceptsText(a.Kind, target)) throw new Halt(ResultCode.BadArgs, NotTextBox(target!));
        if (a.Kind == ActionKind.Drag) (drop, dropPoint) = await LocateAsync(a.ToNode, a.ToX, a.ToY, obs, w, ct).ConfigureAwait(false);

        var nodes = obs?.Nodes ?? [];
        var front = Front(w);
        // 对话框可能是刚弹出来的，“确定”和快捷键要按现在的内容判断
        if (a.Kind == ActionKind.Keys || target is { IsButtonLike: true })
        {
            // 动作落在对话框里时只看对话框，不把后面主窗口的文字当作它在问的内容；分不清时两边都看
            bool inFront = front.Hwnd != w.Hwnd && (a.Kind == ActionKind.Keys || point is { } at && WindowService.AtPoint(at)?.Hwnd == front.Hwnd);
            nodes = (await s.Observer.ReadNodesAsync(inFront ? front : w, ct).ConfigureAwait(false)).Nodes is { Count: > 0 } fresh ? fresh : nodes;
        }
        var input = new RiskInput(a, front, c.Origin) { Target = target, DropTarget = drop, Nodes = nodes, Url = url, ExtensionsHidden = ExtensionsHidden(front) };
        var v = RiskRules.Assess(input);
        if (a.ModelRisk > v.Risk) v = v with { Risk = a.ModelRisk, Category = "model" };
        return new(a, target, drop, point, dropPoint, v, input);
    }

    /// <summary>
    /// type 和 set_value 在需要时会先点一下目标，所以目标只能是文字框，或看不清的控件（风险按点击和输入中较高的算）。
    /// 按钮、链接、勾选框、列表项等点了就会起作用，不能当作输入的目标，用户同意也不行。
    /// </summary>
    internal static bool AcceptsText(ActionKind kind, UiNode? target) =>
        kind is not (ActionKind.Type or ActionKind.SetValue) || target is null || target.IsOpaque || target is { IsTextInput: true, IsButtonLike: false };

    private static string NotTextBox(UiNode n) =>
        $"目标{(n.Name.Length > 0 ? $"“{n.Name}”" : "")}是 {n.Type}，不是文字框，没有点击，也没有输入。要点它请用 click；要输入请把目标换成文字框";

    /// <summary>接收按键的窗口：目标窗口，或它弹出的对话框和菜单。</summary>
    private static WindowRef Front(WindowRef w) =>
        WindowService.Foreground() is { } fg && WindowService.IsPopupOf(fg, w) ? fg : WindowService.Get(w.Hwnd) ?? w;

    /// <summary>资源管理器是否隐藏扩展名。没有这项设置时，Windows 默认隐藏。</summary>
    private static bool ExtensionsHidden(WindowRef w) => w.Process.Equals("explorer", StringComparison.OrdinalIgnoreCase)
        && Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", 1) is not 0;

    private async Task<(UiNode?, PixelPoint?)> LocateAsync(int? node, double? x, double? y, Observation? obs, WindowRef w, CancellationToken ct)
    {
        if (obs is null) throw new Halt(ResultCode.Stale, "要先调用 observe 才能指定控件或坐标");
        if (node is { } id)
        {
            var old = obs.Node(id) ?? throw new Halt(ResultCode.BadArgs, $"没有编号为 {id} 的控件");
            var now = await UiaAsync(u => UiReader.Refresh(u, old), null, ct).ConfigureAwait(false)
                ?? throw new Halt(ResultCode.TargetLost, $"控件 {id} 已经不在了，请重新 observe");
            if (now.Type != old.Type || now.Name != old.Name) throw new Halt(ResultCode.TargetLost, $"控件 {id} 已经变成别的内容，请重新 observe");
            if (!now.Enabled) throw new Halt(ResultCode.TargetLost, $"控件 {id} 现在不能用");
            var visible = now.Bounds.Intersect(VirtualDesktop.Current().Bounds);
            if (visible.IsEmpty) throw new Halt(ResultCode.TargetLost, $"控件 {id} 不在屏幕上，请先滚动");
            return (now, visible.Center);
        }
        var p = obs.Map.ToScreen(x!.Value, y!.Value);
        // 观察之后窗口可能移动过，坐标要跟着移动
        if (WindowService.Get(w.Hwnd) is { } cur && cur.Bounds != obs.Window.Bounds)
        {
            if (cur.Bounds.Width != obs.Window.Bounds.Width || cur.Bounds.Height != obs.Window.Bounds.Height)
                throw new Halt(ResultCode.Stale, "窗口大小变了，请重新 observe");
            p = new(p.X + cur.Bounds.X - obs.Window.Bounds.X, p.Y + cur.Bounds.Y - obs.Window.Bounds.Y);
        }
        if (!VirtualDesktop.Current().OnScreen(p)) throw new Halt(ResultCode.BadArgs, "坐标不在屏幕上");
        await CheckPointAsync(p, w, ct).ConfigureAwait(false);
        return (await UiaAsync(u => UiReader.AtPoint(u, p), null, ct).ConfigureAwait(false), p);
    }

    /// <summary>
    /// 这一点上看得见的必须是目标窗口，不能点到盖在上面的其他软件。
    /// 刚切换过来的窗口已经是前台，但可能还没有显示到最上层，所以稍等一下再下结论。
    /// </summary>
    private async Task CheckPointAsync(PixelPoint p, WindowRef w, CancellationToken ct)
    {
        s.Overlay?.KeepClear(p);
        if (!await OnTopAsync(() => WindowService.AtPoint(p) is { } at && (at.Hwnd == w.Hwnd || WindowService.IsPopupOf(at, w)), () => StillInFront(w), ct).ConfigureAwait(false))
            throw new Halt(ResultCode.TargetLost, "目标被别的窗口挡住了");
    }

    /// <summary>等目标窗口显示到这一点的最上层，最多约 0.3 秒。前台已经是别的窗口时不等。</summary>
    internal static async Task<bool> OnTopAsync(Func<bool> onTop, Func<bool> inFront, CancellationToken ct)
    {
        for (var sw = Stopwatch.StartNew(); ; await Task.Delay(15, ct).ConfigureAwait(false))
        {
            if (onTop()) return true;
            if (sw.ElapsedMilliseconds >= 300 || !inFront()) return false;
        }
    }

    // ---------- 确认 ----------

    /// <summary>确认绑定的内容。执行前重新计算，有任何不同就重新确认。</summary>
    private static string Digest(Plan p, WindowRef w, List<(string Label, string Text)>? fields)
    {
        var a = p.Action;
        var sb = new StringBuilder();
        sb.Append(a.Kind).Append(a.Node).Append('|').Append(a.X).Append(',').Append(a.Y).Append('|').Append(a.ToNode).Append(a.ToX).Append(a.ToY).Append('|')
            .Append(a.Text).Append('|').Append(a.Keys).Append('|').Append(a.Dx).Append(a.Dy).Append('|').Append(w.Hwnd).Append(w.Pid).Append(w.ProcessStart);
        foreach (var n in new[] { p.Target, p.Drop }) sb.Append('|').Append(n?.Key).Append(n?.Type).Append(n?.Name);
        if (fields is not null)
        {
            sb.Append('|').Append(WindowService.Get(w.Hwnd)?.Title).Append(p.Verdict.Category);
            foreach (var (label, text) in fields) sb.Append('|').Append(label).Append('=').Append(text);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>窗口中已经填写的内容，例如收件人、主题和正文，以及选中的文件。</summary>
    private List<(string Label, string Text)> Fields(IReadOnlyList<UiNode> nodes)
    {
        var all = nodes.Where(n => n is { IsTextInput: true, IsPassword: false, Value.Length: > 0 }).Take(8).Select(n => (n.Name, n.Value!)).ToList();
        // 选中的文件也要一起核对：等待确认时用户换了选中的文件，要重新确认
        if (ConfirmBriefs.Chosen(nodes) is { Count: > 0 } chosen) all.Add((s.Text["core.confirm.chosen"], string.Join('\n', chosen)));
        return all;
    }

    private async Task<List<(string Label, string Text)>> FieldsAsync(WindowRef w, CancellationToken ct) => Fields((await s.Observer.ReadNodesAsync(w, ct).ConfigureAwait(false)).Nodes);

    private async Task AskAsync(IReadOnlyList<ActionItem> actions, int i, Plan p, Observation? obs, WindowRef w, string? url, ActionContext c,
        bool danger, Dictionary<int, string> approved, CancellationToken ct)
    {
        var t = s.Text;
        var items = new List<ConfirmDetail>();
        var batch = new List<(int Index, Plan Plan)> { (i, p) };
        // 摘要在显示之前算好：显示的内容和确认的内容是同一份，等待期间有变化就会重新确认
        var digests = new List<string>();
        string where = t.Format("core.confirm.where", w.Process, w.Title), title, note, yes;
        ConfirmBrief brief;
        if (danger)
        {
            var cat = p.Verdict.Category;
            title = t["core.confirm.ask." + cat];
            items.Add(new(t["core.confirm.action"], DescribeAction(p)));
            items.Add(new(t["core.confirm.app"], $"{w.Title}（{w.Process}）"));
            var nodes = (await s.Observer.ReadNodesAsync(w, ct).ConfigureAwait(false)).Nodes;
            var fields = Fields(nodes);
            digests.Add(Digest(p, w, fields));
            foreach (var (label, text) in fields)
                items.Add(new(label.Length > 0 ? label : t["core.confirm.content"], text));
            brief = ConfirmBriefs.Danger(t, cat, p.Action, p.Target, DescribeTarget(p), nodes, p.Input.Nodes, fields, w.Title);
            note = t["core.confirm.always"];
            yes = t["core.confirm.yes_danger"];
        }
        else
        {
            // 把后面连续的普通动作一起列出；遇到必须确认的就停，留到后面单独问
            var focus = Predict(p, null);
            for (int j = i + 1; j < actions.Count; j++)
            {
                Plan q;
                try { q = await PrepareAsync(actions[j], obs, w, url, c, focus, ct).ConfigureAwait(false); }
                catch (Halt) { break; } // 目标要等前面的动作执行后才会出现，到时再问
                if (q.Verdict.Risk != Risk.Normal) break;
                batch.Add((j, q));
                focus = Predict(q, focus);
            }
            digests.AddRange(batch.Select(b => Digest(b.Plan, w, null)));
            title = t.Format("core.confirm.batch", batch.Count);
            items.AddRange(batch.Select(b => new ConfirmDetail(t["core.action." + JsonNamingPolicy.SnakeCaseLower.ConvertName(b.Plan.Action.Kind.ToString())], DescribeTarget(b.Plan))));
            brief = new(items[0].Label, items[0].Text, batch.Count > 1 ? t.Format("core.brief.actions", batch.Count) : "", t.Format("core.brief.window", w.Title));
            note = t["core.confirm.separate"];
            yes = t["core.confirm.yes"];
        }
        var r = await s.AskUserAsync(new(Guid.NewGuid().ToString("N"), c.TaskId, danger, title, where, items, note, yes, t["core.confirm.no"], w.Hwnd) { Brief = brief, Point = p.Point }, ct).ConfigureAwait(false);
        if (r.Answer != ConfirmAnswer.Approved)
        {
            foreach (var (_, q) in batch) Record(q, w, c, StepState.Planned, r.Answer.ToString().ToLowerInvariant(), 0, 0, "没有执行");
            throw r.Answer == ConfirmAnswer.TimedOut ? new Halt(ResultCode.Timeout, "60 秒没有回答，没有执行") : new Halt(ResultCode.Denied, "用户没有同意，没有执行");
        }
        for (int k = 0; k < batch.Count; k++) approved[batch[k].Index] = digests[k];
    }

    private static UiNode? Predict(Plan p, UiNode? before) => p.Action.Kind switch
    {
        ActionKind.Click or ActionKind.SetValue or ActionKind.Type when p.Target is { IsTextInput: true } => p.Target,
        ActionKind.Type or ActionKind.Scroll or ActionKind.Wait => before ?? p.Target,
        _ => null,
    };

    private string DescribeAction(Plan p) =>
        s.Text["core.action." + JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Action.Kind.ToString())] + "：" + DescribeTarget(p);

    private string DescribeTarget(Plan p)
    {
        var a = p.Action;
        string name = p.Target is null || p.Target.IsOpaque ? a.HasPoint ? s.Text.Format("core.action.at", (int)a.X!, (int)a.Y!) : s.Text["core.action.unknown"]
            : p.Target.Name.Length > 0 ? $"“{p.Target.Name}”" : p.Target.Type;
        return a.Kind switch
        {
            ActionKind.Type => a.HasTarget ? $"{a.Text}（{name}）" : a.Text!,
            ActionKind.SetValue => $"{name} ← {a.Text}",
            ActionKind.Keys => a.HasTarget ? $"{a.Keys}（{name}）" : a.Keys!.ToString(),
            ActionKind.Scroll => s.Text.Format(a.Dy != 0 ? a.Dy > 0 ? "core.action.down" : "core.action.up" : a.Dx > 0 ? "core.action.right_by" : "core.action.left_by", Math.Abs(a.Dy != 0 ? a.Dy : a.Dx)),
            ActionKind.Drag => $"{name} → {(p.Drop is { IsOpaque: false, Name.Length: > 0 } d ? $"“{d.Name}”" : s.Text["core.action.position"])}",
            ActionKind.Wait => $"{a.Ms} ms",
            ActionKind.Move when !a.HasTarget => s.Text["core.action.position"],
            _ => name,
        };
    }

    // ---------- 执行和检查 ----------

    private long Record(Plan p, WindowRef w, ActionContext c, StepState state, string confirm, int msAct, int msVerify, string note) =>
        s.HistoryStore.Step(new(c.TaskId, "act." + JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Action.Kind.ToString()),
            $"{w.Process}：{(p.Target is { IsOpaque: false } n ? n.Name.Length > 40 ? n.Name[..40] : n.Name : "")}",
            p.Action.Text is null ? p.Action.Keys?.ToString() ?? "" : Redactor.Length(p.Action.Text),
            p.Verdict.Risk, confirm, state, c.DecideMs, msAct, msVerify, note));

    private async Task RunOneAsync(Plan p, int index, int total, WindowRef w, ActionContext c, string confirm, Stopwatch step, List<object> done, CancellationToken ct)
    {
        var a = p.Action;
        s.HistoryStore.SetVerified(c.TaskId, false);
        long id = Record(p, w, c, StepState.Started, confirm, 0, 0, "");
        s.Overlay?.SetStep(s.Text.Format("core.status.step", index + 1, total, DescribeActionShort(p)));
        var outcome = new Outcome(StepState.Uncertain, false, "被停止");
        int msAct = 0;
        try
        {
            // 勾选框和单选框用鼠标点：通过接口切换只改变外观，有些软件（如 WPF）收不到点击，设置不会生效
            bool viaUia = a.Kind is ActionKind.Click && p.Target is { IsButtonLike: true, Type: not ("CheckBox" or "RadioButton") };
            if (p.Point is { } pt && !viaUia && a.Kind is ActionKind.Click or ActionKind.Double or ActionKind.Right)
            {
                // 先移过去等悬停效果出现，再取“动作前”的画面
                await CheckPointAsync(p.Point!.Value, w, ct).ConfigureAwait(false);
                s.Input.MoveTo(p.Point.Value, ct);
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
            if (a.Kind == ActionKind.Move)
            {
                if (a.HasTarget) await CheckPointAsync(p.Point!.Value, w, ct).ConfigureAwait(false);
                if (!await s.Input.GlideAsync(p.Point!.Value, ct).ConfigureAwait(false)) { s.StopControl.Stop(StopReason.UserMouse); ct.ThrowIfCancellationRequested(); }
                msAct = (int)step.ElapsedMilliseconds;
                outcome = new(StepState.Verified, null, "");
                await Task.Delay(120, ct).ConfigureAwait(false); // 等提示、菜单等悬停效果出现，后面的观察才看得到
                done.Add(new { index, action = a.Kind, state = outcome.State, note = outcome.Note });
                return;
            }
            var before = await s.Verifier.TakeAsync(w, a.Kind != ActionKind.Wait, ct).ConfigureAwait(false);
            var target = p.Target;
            int t0 = (int)step.ElapsedMilliseconds;
            if (a.Kind == ActionKind.Type && a.HasTarget) target = await FocusAsync(p, w, ct).ConfigureAwait(false);
            else if (a.Kind == ActionKind.Keys && a.HasTarget) await FocusForKeysAsync(p, w, ct).ConfigureAwait(false);
            if (a.Kind is ActionKind.Type or ActionKind.SetValue) before = before with { Text = await s.Verifier.TextAsync(target, ct).ConfigureAwait(false) };
            else if (a.Kind == ActionKind.Keys) before = before with { Caret = await s.Verifier.CaretAsync(a, ct).ConfigureAwait(false) };
            await PerformAsync(p, target, w, viaUia, confirm, ct).ConfigureAwait(false);
            msAct = (int)step.ElapsedMilliseconds - t0;
            outcome = await s.Verifier.CheckAsync(a, w, target, before, ct).ConfigureAwait(false);
        }
        catch (Halt h) { outcome = new(StepState.Failed, false, h.Message); throw; }
        catch (Exception e) when (e is InvalidOperationException or ArgumentOutOfRangeException)
        {
            outcome = new(StepState.Failed, false, e.Message);
            throw new Halt(ResultCode.Error, e.Message);
        }
        finally
        {
            s.HistoryStore.UpdateStep(id, outcome.State, confirm, msAct, Math.Max(0, (int)step.ElapsedMilliseconds - msAct), outcome.Note);
        }
        done.Add(new { index, action = a.Kind, state = outcome.State, note = outcome.Note });
        if (s.Progress.Report(c.TaskId, outcome.Progress, a.Kind == ActionKind.Wait ? null : $"{a.Kind} {a.Keys} {w.Hwnd} {p.Target?.Key}"))
        {
            var what = DescribeActionShort(p);
            s.Notifier.Show(new(NoticeKind.Warning, s.Text["core.stuck.title"], s.Text.Format("core.stuck.text", what, w.Title), [],
                [new("retry", s.Text["core.stuck.retry"], () => s.Progress.Reset(c.TaskId), true)], c.TaskId));
            throw new Halt(ResultCode.NoProgress, $"连续 {ProgressTracker.Limit} 次没有进展，已停下。最后一步：{what}");
        }
        if (outcome.State == StepState.Failed) throw new Halt(ResultCode.NotVerified, $"第 {index + 1} 个动作没有效果：{outcome.Note}");
    }

    /// <summary>状态条和提示中不显示输入的正文。</summary>
    private string DescribeActionShort(Plan p) => p.Action.Text is null ? DescribeAction(p)
        : s.Text["core.action." + JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Action.Kind.ToString())] + Redactor.Length(p.Action.Text);

    /// <summary>让文字框得到焦点，并确认焦点真的在那里。</summary>
    private async Task<UiNode?> FocusAsync(Plan p, WindowRef w, CancellationToken ct)
    {
        var n = p.Target;
        if (n is { IsTextInput: true })
            await UiaAsync(_ => { n.Element!.Focus(); return true; }, false, ct).ConfigureAwait(false);
        var f = await UiaAsync(UiReader.Focused, null, ct).ConfigureAwait(false);
        if (n is null || f?.Key != n.Key)
        {
            bool byNode = p.Action.Node is not null;
            await CheckHitAsync(n, byNode, p.Point!.Value, w, ct).ConfigureAwait(false);
            // 判断之后这里可能换成了按钮；网页正文这类大的文字控件，中间也可能正好是按钮或链接
            var (at, button) = await UiaAsync(u => (UiReader.AtPoint(u, p.Point.Value), UiReader.ButtonAt(u, p.Point.Value, n)), default((UiNode?, UiNode?)), ct).ConfigureAwait(false);
            if (button is not null && !(byNode && n!.Type == "ComboBox")) throw new Halt(ResultCode.TargetLost, NotTextBox(button));
            if (!byNode && at is not null && at.Key != n?.Key && !AcceptsText(ActionKind.Type, at)) throw new Halt(ResultCode.TargetLost, NotTextBox(at));
            s.Input.Click(p.Point.Value, MouseButton.Left, 1, ct);
            await Task.Delay(60, ct).ConfigureAwait(false);
            f = await UiaAsync(UiReader.Focused, null, ct).ConfigureAwait(false);
        }
        if (n is { IsOpaque: false } && f is not null && f.Key != n.Key && !(n.Type == "ComboBox" && f.IsTextInput))
            throw new Halt(ResultCode.TargetLost, "光标不在要输入的位置");
        if (f is { IsPassword: true }) throw new Halt(ResultCode.UserOnly, "密码要由用户自己输入");
        return f ?? n;
    }

    /// <summary>keys 写了目标：先把焦点移过去。不是文字框的控件不能用鼠标点，否则会直接按下它。是否真的移到了，由 CheckFocusAsync 核对。</summary>
    private async Task FocusForKeysAsync(Plan p, WindowRef w, CancellationToken ct)
    {
        if (p.Target is not { } n) throw new Halt(ResultCode.TargetLost, "看不出这个位置是什么控件，没有发送按键。请先点击它，再单独发送按键");
        if (n is { IsTextInput: true, IsButtonLike: false }) { await FocusAsync(p, w, ct).ConfigureAwait(false); return; }
        await UiaAsync(_ => { n.Element!.Focus(); return true; }, false, ct).ConfigureAwait(false);
        await Task.Delay(60, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 键盘输入总是进入当前焦点，不一定是计划中的控件。发送之前按实际焦点再判断一次：
    /// 焦点不是写明的目标、焦点在确认之后变了，或风险比判断时高，都不发送。
    /// </summary>
    private async Task CheckFocusAsync(Plan p, ActionItem a, WindowRef w, string confirm, CancellationToken ct)
    {
        var (focus, onTarget) = await UiaAsync(u =>
        {
            var f = UiReader.Focused(u);
            return (f, f is not null && p.Target is { } t && (f.Key == t.Key || t.Type == "ComboBox" && f.IsTextInput && UiReader.IsInside(f, t)));
        }, default((UiNode?, bool)), ct).ConfigureAwait(false);
        if (a.Kind == ActionKind.Keys && a.HasTarget && !onTarget) throw new Halt(ResultCode.TargetLost, "目标控件没有得到焦点，没有发送按键");
        if (!a.HasTarget && confirm == "user" && focus?.Key != p.Target?.Key) throw new Halt(ResultCode.TargetLost, "确认之后光标换了位置，没有发送按键");
        var front = Front(w);
        if (front.Hwnd != p.Input.Window.Hwnd) throw new Halt(ResultCode.WindowChanged, "弹出了别的窗口，没有发送按键");
        // 有的软件读不到焦点。FocusAsync 已经点过目标，这时按目标判断
        var now = RiskRules.Assess(p.Input with { Action = a, Window = front, Target = focus ?? (a.HasTarget ? p.Target : null) });
        if (!StillAllowed(RiskRules.Assess(p.Input), now, confirm)) throw new Halt(ResultCode.TargetLost, "光标所在的控件和判断风险时不同，没有发送按键，请重新 observe");
    }

    /// <summary>按实际焦点判断的结果 now，是否没有超出已经允许的范围。没有问过用户时，也不能变成看不清的控件。</summary>
    internal static bool StillAllowed(RiskVerdict planned, RiskVerdict now, string confirm) =>
        now.Risk <= planned.Risk && (confirm != "auto" || !now.Unknown || planned.Unknown);

    /// <summary>用鼠标点控件之前，核对这一点上确实是它，不是盖在上面的别的控件。</summary>
    private async Task CheckHitAsync(UiNode? n, bool byNode, PixelPoint p, WindowRef w, CancellationToken ct)
    {
        await CheckPointAsync(p, w, ct).ConfigureAwait(false);
        if (byNode && n is not null && !await UiaAsync(u => UiReader.IsHitAt(u, n, p), true, ct).ConfigureAwait(false))
            throw new Halt(ResultCode.TargetLost, "目标被别的控件挡住了，或者已经滚出去了");
    }

    private async Task PerformAsync(Plan p, UiNode? target, WindowRef w, bool viaUia, string confirm, CancellationToken ct)
    {
        var a = p.Action;
        bool byNode = a.Node is not null;
        if (a.Kind is ActionKind.Type or ActionKind.Keys)
        {
            await CheckFocusAsync(p, a, w, confirm, ct).ConfigureAwait(false);
            if (!StillInFront(w)) throw new Halt(ResultCode.WindowChanged, "前台换成了别的窗口");
        }
        switch (a.Kind)
        {
            case ActionKind.Click:
                if (viaUia && await InvokeAsync(target!, ct).ConfigureAwait(false)) return;
                await CheckHitAsync(target, byNode, p.Point!.Value, w, ct).ConfigureAwait(false);
                s.Input.Click(p.Point.Value, MouseButton.Left, 1, ct);
                return;
            case ActionKind.Double:
                await CheckHitAsync(target, byNode, p.Point!.Value, w, ct).ConfigureAwait(false);
                s.Input.Click(p.Point.Value, MouseButton.Left, 2, ct);
                return;
            case ActionKind.Right:
                await CheckHitAsync(target, byNode, p.Point!.Value, w, ct).ConfigureAwait(false);
                s.Input.Click(p.Point.Value, MouseButton.Right, 1, ct);
                return;
            case ActionKind.Drag:
                await CheckHitAsync(target, byNode, p.Point!.Value, w, ct).ConfigureAwait(false);
                await CheckPointAsync(p.DropPoint!.Value, w, ct).ConfigureAwait(false);
                await s.Input.DragAsync(p.Point.Value, p.DropPoint.Value, ct).ConfigureAwait(false);
                return;
            case ActionKind.Scroll:
                await CheckPointAsync(p.Point!.Value, w, ct).ConfigureAwait(false);
                await s.Input.ScrollAsync(p.Point.Value, a.Dx, a.Dy, ct).ConfigureAwait(false);
                return;
            case ActionKind.Type: await TypeAsync(a.Text!, w, ct).ConfigureAwait(false); return;
            case ActionKind.Keys: s.Input.Press(a.Keys!, ct); return;
            case ActionKind.SetValue: await SetValueAsync(p, target!, w, confirm, ct).ConfigureAwait(false); return;
            case ActionKind.Wait: await Task.Delay(a.Ms, ct).ConfigureAwait(false); return;
        }
    }

    /// <summary>直接操作控件，不移动鼠标。控件不支持时返回 false，改用坐标点击。</summary>
    private async Task<bool> InvokeAsync(UiNode n, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        bool started = false;
        try
        {
            return await s.Observer.Uia.RunAsync(_ =>
            {
                ct.ThrowIfCancellationRequested();
                var pat = n.Element!.Patterns;
                if (n.Type is "TabItem" &&pat.SelectionItem.PatternOrDefault is { } sel) { started = true; sel.Select(); return true; }
                if (n.Type is "MenuItem" && n.State != "expanded" && pat.ExpandCollapse.PatternOrDefault is { } ex
                    && ex.ExpandCollapseState.ValueOrDefault == FlaUI.Core.Definitions.ExpandCollapseState.Collapsed) { started = true; ex.Expand(); return true; }
                if (pat.Invoke.PatternOrDefault is { } inv) { started = true; inv.Invoke(); return true; }
                return false;
            }, TimeSpan.FromMilliseconds(1500), ct).ConfigureAwait(false);
        }
        // 按钮弹出对话框时，有些软件要等对话框关闭才返回。已经按下了，不能再点一次
        catch (Exception e) when (e is not OperationCanceledException && UiReader.IsGone(e)) { return started; }
    }

    private async Task SetValueAsync(Plan p, UiNode n, WindowRef w, string confirm, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        bool ok = await UiaAsync(_ =>
        {
            if (n.Element!.Patterns.Value.PatternOrDefault is not { } v || v.IsReadOnly.ValueOrDefault) return false;
            v.SetValue(p.Action.Text!);
            return true;
        }, false, ct, 1500).ConfigureAwait(false);
        if (ok) return;
        await FocusAsync(p, w, ct).ConfigureAwait(false);
        // 改用键盘输入后，换行会变成 Enter，所以按 type 重新判断
        await CheckFocusAsync(p, p.Action with { Kind = ActionKind.Type }, w, confirm, ct).ConfigureAwait(false);
        if (!StillInFront(w)) throw new Halt(ResultCode.WindowChanged, "前台换成了别的窗口");
        s.Input.Press(new([KeyChord.Ctrl], 'A'), ct);
        if (p.Action.Text!.Length == 0) s.Input.Press(new([], KeyChord.Delete), ct);
        else await TypeAsync(p.Action.Text, w, ct).ConfigureAwait(false);
    }

    private Task TypeAsync(string text, WindowRef w, CancellationToken ct) => s.Input.TypeAsync(text, new TypingPace(new TypingTarget(this, w)), ct);

    /// <summary>正在输入的文字框：输入每一段之前核对窗口和停止，并读出它已经收到多少字。</summary>
    private sealed class TypingTarget(ActTool act, WindowRef w) : ITypingTarget
    {
        private UiNode? _node;
        private nint _edit;
        private RawImage? _seen;
        /// <summary>光标最多这么宽（像素），变化不超过它时当作光标闪烁。</summary>
        private const int CaretWidth = 4;

        public bool OneByOne => _edit == 0;

        public void Check()
        {
            if (!StillInFront(w)) throw new Halt(ResultCode.WindowChanged, "前台换成了别的窗口，后面的文字没有输入");
        }

        public async Task RefocusAsync(CancellationToken ct)
        {
            (_node, _edit) = await act.UiaAsync(u => UiReader.Focused(u) is { } f ? (f, UiReader.EditHandle(f)) : default((UiNode?, nint)), default, ct).ConfigureAwait(false);
            if (_node is { IsPassword: true }) throw new Halt(ResultCode.UserOnly, "密码要由用户自己输入");
        }

        /// <summary>系统消息会先于键盘输入处理，所以读到的就是现在真正出现的字数。</summary>
        private static Task<int?> AskAsync(nint h, uint message, CancellationToken ct) => Task.Run(() =>
            Native.SendMessageTimeoutW(h, message, 0, 0, Native.SMTO_ABORTIFHUNG, 300, out var r) != 0 ? (int)r : (int?)null, ct);

        public Task<int?> LengthAsync(CancellationToken ct) =>
            _edit != 0 ? AskAsync(_edit, Native.WM_GETTEXTLENGTH, ct)
            : _node is { IsTextInput: true } n ? act.UiaAsync(_ => UiReader.FullText(n)?.Length, null, ct)
            : Task.FromResult<int?>(null);

        public Task<bool> StillFocusedAsync(CancellationToken ct) => act.UiaAsync(u => UiReader.Focused(u)?.Key == _node?.Key, true, ct);

        /// <summary>
        /// 目标一次处理一个按键，处理的时候不回答消息，处理完、取下一个之前才回答。所以连续问几次：都答得快，说明没有积压；
        /// 答得慢时，那段时间就是处理一个按键要多久。
        /// </summary>
        public Task<int?> ReplyAsync(CancellationToken ct) => Task.Run<int?>(() =>
        {
            double most = 0;
            for (int i = 0, slow = 0; i < 6 && slow < 2; i++)
            {
                long from = Stopwatch.GetTimestamp();
                if (Native.SendMessageTimeoutW(w.Hwnd, Native.WM_NULL, 0, 0, Native.SMTO_ABORTIFHUNG, 300, out _) == 0) return null;
                var ms = Stopwatch.GetElapsedTime(from).TotalMilliseconds;
                if (ms > TypingPace.Quick) slow++;
                most = Math.Max(most, ms);
            }
            return (int)Math.Ceiling(most);
        }, ct);

        /// <summary>只在内存中比较，不保存也不发送。有焦点的控件知道位置时只看它，减少其他部分的影响。</summary>
        public Task<bool?> ChangedAsync(CancellationToken ct) => Task.Run<bool?>(() =>
        {
            if (WindowService.Get(w.Hwnd) is not { Minimized: false } now) return null;
            var area = now.Bounds.Intersect(VirtualDesktop.Current().Bounds);
            if (_node is { } n && n.Bounds.Intersect(area) is { IsEmpty: false } box) area = box;
            if (area.IsEmpty) return null;
            RawImage img;
            try { img = ScreenGrabber.Grab(area); }
            catch (InvalidOperationException) { return null; }
            foreach (var own in WindowService.TopLevel().Where(o => o.IsOwn && !act.s.Observer.HarmlessWindows.ContainsKey(o.Hwnd))) img.FillBlack(own.Bounds);
            var before = _seen;
            _seen = img;
            return before is not null && img.ChangedWider(before, CaretWidth);
        }, ct);
    }
}
