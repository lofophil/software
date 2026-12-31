using System.Collections.Concurrent;
using System.Text;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Interop;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Tools;

namespace OmniPilot.Core.Verify;

/// <summary>某一刻的画面状态，用来判断动作有没有效果。</summary>
internal sealed record Snapshot(string Title, nint Foreground, string FocusKey, string NodeDigest, int Popups, bool WindowAlive,
    uint Clipboard, RawImage? Image)
{
    /// <summary>输入文字之前，目标文字框的全部内容。</summary>
    public string? Text { get; init; }
    /// <summary>按方向键之前光标或选中文字的位置；读不到时为 null。</summary>
    public FlaUI.Core.ITextRange? Caret { get; init; }
}

/// <summary>Progress=null 表示没有变化但也不算失败：等待，或者要的结果本来就有。</summary>
public sealed record Outcome(StepState State, bool? Progress, string Note);

/// <summary>动作前后各取一次状态并比较。</summary>
public sealed class Verifier(Observer observer)
{
    /// <summary>少于这个数的像素变化可能只是光标闪烁。</summary>
    private const int MinPixels = 150;
    private static readonly int[] Polls = [40, 100, 200, 300, 400];

    internal async Task<Snapshot> TakeAsync(WindowRef w, bool image, CancellationToken ct)
    {
        var now = WindowService.Get(w.Hwnd);
        if (now is null || !now.SameWindow(w)) return new("", Native.GetForegroundWindow(), "", "", 0, false, Native.GetClipboardSequenceNumber(), null);
        var (nodes, _, failed) = await observer.ReadNodesAsync(now, ct).ConfigureAwait(false);
        var sb = new StringBuilder();
        foreach (var n in nodes) sb.Append(n.Type).Append('|').Append(n.Name).Append('|').Append(n.Value).Append('|').Append(n.State).Append('|')
            .Append(n.Enabled).Append(n.Bounds).Append('\n');
        RawImage? img = null;
        if (image && !now.Minimized && observer.Allowed())
        {
            var r = now.Bounds.Intersect(VirtualDesktop.Current().Bounds);
            if (!r.IsEmpty)
            {
                img = ScreenGrabber.Grab(r); // 只在内存中比较，不保存也不发送
                // 状态条自己会更新时间和步骤，不能算目标软件的变化
                foreach (var own in WindowService.TopLevel().Where(o => o.IsOwn && !observer.HarmlessWindows.ContainsKey(o.Hwnd))) img.FillBlack(own.Bounds);
            }
        }
        return new(now.Title, WindowService.Root(Native.GetForegroundWindow()), nodes.FirstOrDefault(n => n.Focused)?.Key ?? "",
            failed ? "" : sb.ToString(), WindowService.Popups(now).Count, true, Native.GetClipboardSequenceNumber(), img);
    }

    /// <summary>比较动作前后的状态；没有变化时继续等，最多约 1 秒。</summary>
    internal async Task<Outcome> CheckAsync(ActionItem a, WindowRef w, UiNode? target, Snapshot before, CancellationToken ct)
    {
        if (a.Kind == ActionKind.Wait) return new(StepState.Verified, null, "");
        if (a.Kind is ActionKind.Type or ActionKind.SetValue) return await CheckTextAsync(a, w, target, before, ct).ConfigureAwait(false);

        foreach (var ms in Polls)
        {
            await Task.Delay(ms, ct).ConfigureAwait(false);
            var after = await TakeAsync(w, before.Image is not null, ct).ConfigureAwait(false);
            var why = Difference(a, target, before, after);
            if (why.Length > 0) return new(StepState.Verified, true, why);
            if (ms >= Polls[1] && await AlreadyAsync(a, target, before.Caret, ct).ConfigureAwait(false) is { } ok) return ok;
        }
        return new(StepState.Failed, false, "画面没有变化");
    }

    /// <summary>
    /// 画面没有变化，但要的结果本来就有：焦点已经在文字框里、列表项已经选中、内容已经全选。
    /// 这些不算失败，也不算进展（Progress=null），反复做同一步仍会被发现。
    /// </summary>
    private async Task<Outcome?> AlreadyAsync(ActionItem a, UiNode? target, FlaUI.Core.ITextRange? was, CancellationToken ct)
    {
        if (a.Kind is ActionKind.Click or ActionKind.Double && target is { IsTextInput: true, IsButtonLike: false })
            return await TryRunAsync(u => UiReader.Focused(u) is { } f && (f.Key == target.Key || UiReader.IsInside(f, target)) ? "" : null, ct).ConfigureAwait(false) is null
                ? null : new(StepState.Verified, null, "光标在这个文字框里");
        if (a.Kind is ActionKind.Click && target is { Type: "ListItem" or "TreeItem" or "DataItem" or "TabItem" or "RadioButton" })
            return await TryRunAsync(u => UiReader.Refresh(u, target), ct).ConfigureAwait(false) is { } now && now.State.Split(',').Contains("selected")
                ? new(StepState.Verified, null, "已经选中") : null;
        if (a.Kind != ActionKind.Keys || a.Keys is not { } k) return null;
        bool all = k.Is('A', KeyChord.Ctrl);
        // 方向键、Home、End：光标已经在边上时没有变化
        bool caret = MovesCaret(k);
        bool erase = k.Main is KeyChord.Backspace or KeyChord.Delete && k.NoModifiers;
        if (!all && !caret && !erase) return null;
        var state = await TryRunAsync(u => UiReader.Focused(u) is not { IsTextInput: true, IsPassword: false } f ? null
            : all ? UiReader.AllSelected(f) switch { true => "yes", false => null, null => "unknown" } : caret ? (UiReader.CaretMoved(f, was) is true ? "moved" : "unknown") : UiReader.FullText(f) is "" ? "yes" : null, ct).ConfigureAwait(false);
        return state switch
        {
            "moved" => new(StepState.Verified, true, "光标移动了"), // 光标太小，画面比较看不出来
            "yes" => new(StepState.Verified, null, all ? "内容已经全部选中，或没有内容" : "文字框里已经没有内容"),
            "unknown" => new(StepState.Uncertain, null, "没有看到变化，可能本来就是这样"),
            _ => null,
        };
    }

    private static bool MovesCaret(KeyChord k) => k.Main is >= 0x21 and <= 0x28 && !k.Has(KeyChord.Alt) && !k.Has(KeyChord.Win);

    /// <summary>动作会移动光标时，记下现在的位置。</summary>
    internal async Task<FlaUI.Core.ITextRange?> CaretAsync(ActionItem a, CancellationToken ct) => a.Kind == ActionKind.Keys && a.Keys is { } k && MovesCaret(k)
        ? await TryRunAsync(u => UiReader.Focused(u) is { IsTextInput: true, IsPassword: false } f ? UiReader.Caret(f) : null, ct).ConfigureAwait(false) : null;

    /// <summary>目标文字框的全部内容；不是文字框或读不到时返回 null。</summary>
    internal async Task<string?> TextAsync(UiNode? target, CancellationToken ct) => target is { IsTextInput: true }
        ? await TryRunAsync(_ => UiReader.FullText(target), ct).ConfigureAwait(false) : null;

    internal static string Difference(ActionItem a, UiNode? target, Snapshot b, Snapshot n)
    {
        if (!n.WindowAlive) return "窗口已关闭";
        if (b.Title != n.Title) return "窗口标题变了";
        if (b.Foreground != n.Foreground) return "前台窗口变了";
        if (b.Popups != n.Popups) return "菜单或对话框变了";
        if (b.NodeDigest != n.NodeDigest && n.NodeDigest.Length > 0) return "控件内容变了";
        // 复制不会改变画面，看剪贴板
        if (a.Kind == ActionKind.Keys && b.Clipboard != n.Clipboard) return "剪贴板变了";
        // 点按钮只让它得到焦点，不算有效果
        bool focusCounts = a.Kind == ActionKind.Keys || target is null or { IsTextInput: true } or { Type: "ListItem" or "TreeItem" or "TabItem" };
        if (focusCounts && b.FocusKey != n.FocusKey && n.FocusKey.Length > 0) return "焦点变了";
        if (b.Image is not null && n.Image is not null)
        {
            // 按钮自身的悬停和按下效果不算
            var ignore = target is { IsButtonLike: true } ? target.Bounds.Inflate(6) : default;
            if (n.Image.DiffCount(b.Image, ignore) > MinPixels) return "画面变了";
        }
        return "";
    }

    /// <summary>填写的内容和原来相同：不算失败，也不算进展。</summary>
    private static readonly Outcome Same = new(StepState.Verified, null, "内容本来就是这样");

    private async Task<Outcome> CheckTextAsync(ActionItem a, WindowRef w, UiNode? target, Snapshot before, CancellationToken ct)
    {
        var want = Normalize(a.Text!);
        string? was = before.Text is { } v ? Normalize(v) : null, last = null;
        bool changed = false, read = false;
        // 目标可能还在处理前面的文字：连续几次读到的内容相同才下结论，文字越长等得越久
        long start = Environment.TickCount64, limit = 1500 + Math.Min(a.Text!.Length * 12L, 20000);
        for (int same = 0, missed = 0; same < 6 && missed < 6 && Environment.TickCount64 - start < limit;)
        {
            await Task.Delay(last is null ? 40 : 120, ct).ConfigureAwait(false);
            if (await TextAsync(target, ct).ConfigureAwait(false) is not { } raw) { missed++; continue; }
            var text = Normalize(raw);
            if (a.Kind == ActionKind.SetValue ? text == want : text != was && text.Contains(want)) return a.Kind == ActionKind.SetValue && was == want ? Same : new(StepState.Verified, true, "内容正确");
            (read, changed) = (true, text != was);
            same = text == last ? same + 1 : 0;
            last = text;
        }
        if (changed) return new(StepState.Uncertain, true, "内容变了，但和输入的不完全相同");
        if (!read)
        {
            var after = await TakeAsync(w, true, ct).ConfigureAwait(false);
            var why = Difference(a, target, before, after);
            if (why.Length > 0) return new(StepState.Uncertain, true, "读不到内容；" + why);
        }
        return a.Kind == ActionKind.SetValue && was == want ? Same : new(StepState.Failed, false, "内容没有变化");
    }

    private async Task<T?> TryRunAsync<T>(Func<FlaUI.UIA3.UIA3Automation, T?> f, CancellationToken ct) where T : class
    {
        try { return await observer.Uia.RunAsync(f, TimeSpan.FromMilliseconds(600), ct).ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException && UiReader.IsGone(e)) { return null; }
    }

    internal static string Normalize(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\v', '\n').TrimEnd('\n');
}

/// <summary>连续 3 次没有进展就停下，直到用户补充要求或选择再试。换着目标做、都没有变化时也会停下，只是多等几步。</summary>
public sealed class ProgressTracker
{
    public const int Limit = 3;
    /// <summary>在几处来回做同样的事，到这么多步停下；每次目标都不同（例如核对已经填好的表格），多等几步。</summary>
    private const int CycleLimit = 6, DifferentLimit = 10;
    private readonly ConcurrentDictionary<long, int> _misses = new();

    /// <summary>上次有进展以后，结果本来就有的动作，从旧到新。</summary>
    private readonly ConcurrentDictionary<long, string[]> _idle = new();

    /// <summary>
    /// 返回 true 表示刚好到达上限。progress 为 null 时 what 写明对什么做了什么：一直在做已经做到的事，也是没有进展；等待不写。
    /// </summary>
    internal bool Report(long taskId, bool? progress, string? what = null)
    {
        if (progress is null)
        {
            if (what is null || IsStuck(taskId)) return false;
            var idle = _idle.AddOrUpdate(taskId, [what], (_, old) => [.. old, what]);
            bool stuck = idle.Length >= Limit && idle[^Limit..].All(x => x == what)
                || idle.Length >= CycleLimit && idle[^CycleLimit..].Distinct().Count() <= CycleLimit / 2 || idle.Length >= DifferentLimit;
            if (!stuck) return false;
            _misses[taskId] = Limit;
            return true;
        }
        if (progress == true) { _misses[taskId] = 0; _idle.TryRemove(taskId, out _); return false; }
        return _misses.AddOrUpdate(taskId, 1, (_, n) => n + 1) == Limit;
    }

    public bool IsStuck(long taskId) => _misses.TryGetValue(taskId, out var n) && n >= Limit;
    /// <summary>用户补充要求或选择“再试一次”时调用。</summary>
    public void Reset(long taskId) { _misses.TryRemove(taskId, out _); _idle.TryRemove(taskId, out _); }
}
