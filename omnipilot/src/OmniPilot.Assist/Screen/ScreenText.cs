using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;

namespace OmniPilot.Assist.Screen;

/// <summary>Window 是文字所在的窗口，写回时使用。</summary>
public sealed record SelectedText(string Text, WindowRef Window);

/// <summary>失败时 Value 为空，Error 是给用户看的原因。</summary>
public sealed record Got<T>(T? Value, string Error = "") where T : class;

/// <summary>读取选中的文字、把译文写回，以及截取屏幕区域。都遵守禁止名单和当前权限。</summary>
public sealed class ScreenText : IDisposable
{
    [DllImport("user32")] private static extern short GetAsyncKeyState(int vk);

    private readonly CoreServices _core;
    private readonly Dispatcher _ui;
    private readonly UiaWorker _uia = new();
    private readonly Observer _observer;
    private readonly AppRules? _rules;

    public ScreenText(CoreServices core, Dispatcher ui)
    {
        (_core, _ui, _rules) = (core, ui, core.AppRules as AppRules);
        _observer = new(_uia, _rules ?? throw new ArgumentException("需要 Core 的软件名单")) { Allowed = () => core.ScreenAccess == ScreenAccess.Allowed };
    }

    private string T(string key) => _core.Text["assist." + key];

    private async Task<string?> RefuseAsync(WindowRef w, CancellationToken ct) =>
        _rules!.IsForbidden(w, await _observer.UrlAsync(w, ct).ConfigureAwait(false)) ? T("screen.forbidden") : null;

    /// <summary>截图和读取窗口之前：第一次使用时询问，关闭后不看。可以看时返回 null，否则是给用户看的原因。</summary>
    private async Task<string?> NoScreenAsync(CancellationToken ct) => await _core.CheckScreenAsync(0, ct).ConfigureAwait(false) switch
    {
        null => null, { Code: ResultCode.ScreenOff } => _core.Text["core.screen.off"], _ => T("screen.denied"),
    };

    /// <summary>先用控件接口读取，不碰剪贴板；软件不支持时才发送 Ctrl+C，读完立即还原剪贴板。</summary>
    public async Task<Got<SelectedText>> ReadSelectionAsync(CancellationToken ct)
    {
        if (!WindowService.DesktopAvailable()) return new(null, T("screen.locked"));
        if (WindowService.UserWindow() is not { Minimized: false } w) return new(null, T("screen.no_window"));
        if (await NoScreenAsync(ct).ConfigureAwait(false) is { } off) return new(null, off);
        if (await RefuseAsync(w, ct).ConfigureAwait(false) is { } no) return new(null, no);

        var (text, password) = await FromControlAsync(w, ct).ConfigureAwait(false);
        if (password) return new(null, T("screen.password"));
        // 控件能报告“没有选中”时就不用再复制
        text ??= await FromCopyAsync(ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(text) ? new(null, T("screen.no_selection")) : new(new(text, w));
    }

    /// <summary>Text 为 null 表示这个控件读不到选中的文字。</summary>
    private async Task<(string? Text, bool Password)> FromControlAsync(WindowRef w, CancellationToken ct)
    {
        try
        {
            return await _uia.RunAsync<(string?, bool)>(a =>
            {
                var f = a.FocusedElement();
                if (f is null || f.Properties.ProcessId.ValueOrDefault != w.Pid) return (null, false);
                if (f.Properties.IsPassword.ValueOrDefault) return (null, true);
                if (f.Patterns.Text.PatternOrDefault is not { } p) return (null, false);
                var parts = p.GetSelection().Select(r => r.GetText(100_000)).Where(s => s.Length > 0).ToList();
                return (string.Join("\n", parts), false);
            }, TimeSpan.FromMilliseconds(1200), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException) { CoreLog.Info("控件接口读不到选中的文字：" + e.GetType().Name); return (null, false); }
    }

    internal async Task<string?> FromCopyAsync(CancellationToken ct)
    {
        // 快捷键还没有松开时，Ctrl+C 会变成别的组合
        for (int i = 0; i < 60 && new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(k => GetAsyncKeyState(k) < 0); i++) await Task.Delay(25, ct).ConfigureAwait(false);
        var restore = await ClipText.On(_ui, ClipText.Keep).ConfigureAwait(false);
        var before = ClipText.GetClipboardSequenceNumber();
        long task = _core.History.BeginTask(T("screen.copy"), "direct", "");
        try
        {
            var r = await _core.Gate.InvokeAsync("act", Json(new { observation = 0, actions = new[] { new { type = "keys", keys = "ctrl+c" } } }),
                new ActionContext { TaskId = task, Origin = ActionOrigin.Direct }, ct).ConfigureAwait(false);
            for (int i = 0; i < 12 && ClipText.GetClipboardSequenceNumber() == before; i++) await Task.Delay(25, ct).ConfigureAwait(false);
            bool copied = ClipText.GetClipboardSequenceNumber() != before;
            _core.History.EndTask(task, r.Ok && copied ? TaskState.Completed : TaskState.Unfinished, "");
            return copied ? await ClipText.On(_ui, ClipText.GetText).ConfigureAwait(false) : null;
        }
        finally { if (ClipText.GetClipboardSequenceNumber() != before) await ClipText.On(_ui, () => { restore(); return true; }).ConfigureAwait(false); }
    }

    private static JsonElement Json(object o) => JsonSerializer.SerializeToElement(o);

    /// <summary>
    /// 用 text 替换原来选中的文字。先核对选中的内容没有变；输入动作按当前权限询问用户。返回空字符串表示成功。
    /// </summary>
    public async Task<string> WriteBackAsync(SelectedText from, string text, CancellationToken ct)
    {
        if (WindowService.Get(from.Window.Hwnd) is not { } w || !w.SameWindow(from.Window)) return T("screen.window_gone");
        long task = _core.History.BeginTask(T("translate.write_back"), "text", "");
        _core.Stop.Arm(task);
        string Done(string error)
        {
            _core.History.EndTask(task, error.Length == 0 ? TaskState.Completed : TaskState.Unfinished, error);
            return error;
        }
        string Reason(ToolResult r) => r.Code switch
        {
            ResultCode.Denied or ResultCode.Timeout => T("screen.denied"), ResultCode.ViewOnly => T("screen.view_only"), ResultCode.UserOnly => T("screen.user_only"),
            ResultCode.ForbiddenWindow => T("screen.forbidden"), ResultCode.Stopped => T("screen.stopped"), ResultCode.Injection => T("screen.suspicious"),
            _ => T("screen.not_written"),
        };
        // 切换到原来的窗口是用户点按钮直接要求的
        var act = await _core.Gate.InvokeAsync("window", Json(new { action = "activate", window = w.Title }), new ActionContext { TaskId = task, Origin = ActionOrigin.Direct }, ct).ConfigureAwait(false);
        if (!act.Ok) return Done(Reason(act));
        if (WindowService.Foreground() is not { } front || !front.SameWindow(w)) return Done(T("screen.window_gone"));

        var now = await ReadSelectionAsync(ct).ConfigureAwait(false);
        if (now.Value is null || now.Value.Text != from.Text) return Done(T("screen.changed"));
        var seen = await _core.Gate.InvokeAsync("observe", Json(new { }), new ActionContext { TaskId = task, Origin = ActionOrigin.Model }, ct).ConfigureAwait(false);
        if (!seen.Ok) return Done(Reason(seen));
        long id = JsonDocument.Parse(seen.Json).RootElement.GetProperty("data").GetProperty("observation").GetInt64();
        var r = await _core.Gate.InvokeAsync("act", Json(new { observation = id, actions = new[] { new { type = "type", text } } }), new ActionContext { TaskId = task, Origin = ActionOrigin.Model }, ct).ConfigureAwait(false);
        if (!r.Ok) return Done(Reason(r));
        // 没有 finish 这一步，用同样的检查确认内容已经写进去
        var first = text.ReplaceLineEndings("\n").Split('\n').First(l => l.Trim().Length > 0);
        await _core.Gate.InvokeAsync("finish", Json(new { success = true, summary = T("translate.write_back"), checks = new[] { new { kind = "text_present", value = first } } }),
            new ActionContext { TaskId = task, Origin = ActionOrigin.Model }, ct).ConfigureAwait(false);
        return Done("");
    }

    /// <summary>让用户拖出一个区域并截图。禁止的窗口和本软件的窗口会涂黑。取消时 Value 和 Error 都为空。</summary>
    public async Task<Got<byte[]>> PickRegionAsync(CancellationToken ct)
    {
        if (!WindowService.DesktopAvailable()) return new(null, T("screen.locked"));
        if (await NoScreenAsync(ct).ConfigureAwait(false) is { } off) return new(null, off);
        _core.Annotator?.Clear();
        var r = await _ui.InvokeAsync(() => RegionPicker.PickAsync(_core.Text["assist.screen.pick"])).Task.Unwrap().ConfigureAwait(false);
        return r is { } rect ? await GrabAsync(rect, ct).ConfigureAwait(false) : new(null);
    }

    public async Task<Got<byte[]>> GrabAsync(PixelRect r, CancellationToken ct)
    {
        if (await NoScreenAsync(ct).ConfigureAwait(false) is { } off) return new(null, off);
        try
        {
            var img = await _observer.GrabMaskedAsync(r.Intersect(VirtualDesktop.Current().Bounds), ct).ConfigureAwait(false);
            return new(img.ToPng(ScaleMap.For(img.Region).Scale));
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { CoreLog.Error("截图失败", e); return new(null, T("screen.grab_failed")); }
    }

    public void Dispose() => _observer.Dispose();
}
