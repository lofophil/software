using System.Runtime.InteropServices;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Screen;

namespace OmniPilot.App.Games;

/// <summary>游戏窗口和按键。测试用替身代替，不会动到真实的键盘。</summary>
internal interface IGameDevice
{
    /// <summary>query 为空白时返回正在用的窗口。</summary>
    WindowRef? Find(string? query);
    bool InFront(WindowRef w);
    /// <summary>浏览器窗口当前的网址；不是浏览器或读不到时为 null。</summary>
    Task<string?> UrlAsync(WindowRef w, CancellationToken ct);
    Task<bool> ActivateAsync(WindowRef w, CancellationToken ct);
    /// <summary>不能操作时返回原因 locked 或 elevated_window。</summary>
    string? Unavailable(WindowRef w);
    /// <summary>刚点完“执行”时手还在动，等鼠标停下，否则会马上被当作停止。</summary>
    Task MouseStillAsync(CancellationToken ct);
    void Send(ushort vk, bool up);
}

internal sealed class SystemGameDevice(CoreServices core) : IGameDevice
{
    [StructLayout(LayoutKind.Sequential)] private struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public nuint Extra; }
    /// <summary>系统的 INPUT 结构；键盘部分比鼠标部分短，大小按 64 位的 40 字节。</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)] private struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public KeyInput Key; }

    [DllImport("user32", SetLastError = true)] private static extern uint SendInput(uint n, in Input input, int size);
    [DllImport("user32")] private static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern int SetForegroundWindow(nint h);
    [DllImport("user32")] private static extern int GetCursorPos(out long p);
    private const uint Extended = 1, KeyUp = 2, ScanCode = 8;

    public WindowRef? Find(string? query) => string.IsNullOrWhiteSpace(query) ? WindowService.UserWindow() : WindowService.Find(query);

    public bool InFront(WindowRef w) => WindowService.Root(GetForegroundWindow()) == w.Hwnd;

    public Task<string?> UrlAsync(WindowRef w, CancellationToken ct) => core.BrowserUrlAsync(w, ct);

    public async Task<bool> ActivateAsync(WindowRef w, CancellationToken ct)
    {
        if (WindowService.Get(w.Hwnd) is not { } now || !now.SameWindow(w)) return false;
        if (now.Minimized) WindowService.Show(w, "restore");
        for (int i = 0; i < 25; i++)
        {
            if (InFront(w)) return true;
            if (i % 8 == 0) _ = SetForegroundWindow(w.Hwnd);
            await Task.Delay(40, ct).ConfigureAwait(false);
        }
        return InFront(w);
    }

    public string? Unavailable(WindowRef w) => !WindowService.DesktopAvailable() ? ResultCode.Locked : WindowService.IsElevatedAbove(w) ? ResultCode.ElevatedWindow : null;

    public async Task MouseStillAsync(CancellationToken ct)
    {
        _ = GetCursorPos(out var last);
        for (int i = 0, still = 0; i < 30 && still < 5; i++)
        {
            await Task.Delay(50, ct).ConfigureAwait(false);
            _ = GetCursorPos(out var now);
            still = now == last ? still + 1 : 0;
            last = now;
        }
    }

    /// <summary>用扫描码发送，多数游戏只认扫描码。带有本软件的标记，不会被当作用户的输入。</summary>
    public void Send(ushort vk, bool up)
    {
        var i = new Input { Type = 1, Key = new() { Scan = (ushort)MapVirtualKeyW(vk, 0), Flags = ScanCode | (up ? KeyUp : 0) | (KeyChord.IsExtended(vk) ? Extended : 0), Extra = InputSender.Tag } };
        if (SendInput(1, i, Marshal.SizeOf<Input>()) != 1) throw new InvalidOperationException("系统没有接受输入，可能是锁屏、授权提示或管理员窗口");
    }
}
