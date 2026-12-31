using System.Runtime.InteropServices;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using static OmniPilot.Core.Interop.Native;

namespace OmniPilot.Core.Input;

/// <summary>
/// 低级鼠标键盘钩子，放在专用线程。没有本软件标记的输入都算用户的输入，
/// 包括远程控制软件送来的输入，因此不看 INJECTED 标志。
/// </summary>
public sealed class InputMonitor : IDisposable
{
    private const int DoubleEscMs = 500;
    private readonly InputSender _input;
    private readonly StopController _stop;
    private readonly ManualResetEventSlim _ready = new();
    private readonly Thread _thread;
    private readonly HashSet<uint> _swallowed = [];
    private HookProc? _mouseProc, _keyProc; // 保持引用，避免被回收
    private uint _threadId;
    private long _lastEsc = long.MinValue / 2;
    private bool _escDown, _ctrl;
    private long _lastPress = long.MinValue / 2;

    /// <summary>用户最近一次按下按键或鼠标键的时间（TickCount64），不含本软件发出的。用来判断用户有没有自己换过窗口。</summary>
    internal long LastPress => Volatile.Read(ref _lastPress);

    /// <summary>钩子是否装好；没有装好时不允许操作屏幕。</summary>
    public bool Installed { get; private set; }

    /// <summary>确认卡用它接收 Enter 和 Ctrl+Enter。返回 true 表示已处理，不再传给其他软件。</summary>
    internal Func<uint, bool, bool>? KeyFilter { get; set; }

    public InputMonitor(InputSender input, StopController stop) : this(input, stop, true) { }

    /// <summary>install=false 只用于单元测试：直接调用处理方法，不受电脑上真实输入的影响。</summary>
    internal InputMonitor(InputSender input, StopController stop, bool install)
    {
        _input = input;
        _stop = stop;
        _thread = new Thread(Loop) { IsBackground = true, Name = "OmniPilot hooks", Priority = ThreadPriority.Highest };
        if (!install) return;
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    private void Loop()
    {
        Dpi.EnsureThread();
        _threadId = GetCurrentThreadId();
        _mouseProc = OnMouse;
        _keyProc = OnKey;
        var mod = GetModuleHandleW(null);
        nint mh = SetWindowsHookExW(WH_MOUSE_LL, _mouseProc, mod, 0), kh = SetWindowsHookExW(WH_KEYBOARD_LL, _keyProc, mod, 0);
        Installed = mh != 0 && kh != 0;
        if (!Installed) CoreLog.Warn("不能安装输入钩子，错误 " + Marshal.GetLastWin32Error());
        // 系统可能悄悄停用反应慢的钩子，所以再用定时器核对鼠标位置
        SetTimer(0, 0, 100, 0);
        _ready.Set();
        while (GetMessageW(out var m, 0, 0, 0) > 0)
        {
            if (m.message == WM_TIMER) PollCursor();
            DispatchMessageW(ref m);
        }
        if (mh != 0) UnhookWindowsHookEx(mh);
        if (kh != 0) UnhookWindowsHookEx(kh);
    }

    /// <summary>
    /// 光标位置可能被直接改变而没有移动事件，只有这里能发现。软件刚移动过鼠标时位置可能还没有更新，先不核对；
    /// 正在打字时照样核对。
    /// </summary>
    internal void PollCursor()
    {
        var expected = _input.Expected;
        long now = Environment.TickCount64;
        if (!_stop.WatchingMouse || now - _input.LastMoveTicks < 150) return;
        var p = _input.Cursor;
        if (_input.IsEcho(p, now)) _input.Settle(expected, p);
        else CheckMouse(p);
    }

    private nint OnMouse(int code, nint w, nint l)
    {
        // 左、右、中键按下
        if (code >= 0 && w is 0x201 or 0x204 or 0x207 && Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l).dwExtraInfo != InputSender.Tag)
            Volatile.Write(ref _lastPress, Environment.TickCount64);
        if (code >= 0 && w == 0x200)
        {
            var s = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
            HandleMouseMove(new(s.pt.X, s.pt.Y), s.dwExtraInfo == InputSender.Tag);
        }
        return CallNextHookEx(0, code, w, l);
    }

    internal void HandleMouseMove(PixelPoint p, bool own)
    {
        if (own || _input.IsEcho(p, Environment.TickCount64)) return;
        _stop.NoteUserMove();
        CheckMouse(p);
    }

    private void CheckMouse(PixelPoint p)
    {
        if (_stop.WatchingMouse && !_stop.ScreenToken.IsCancellationRequested
            && p.DistanceTo(_input.Expected) > StopController.MouseTolerance) _stop.Request(StopReason.UserMouse);
    }

    private nint OnKey(int code, nint w, nint l)
    {
        if (code >= 0)
        {
            var s = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(l);
            if (HandleKey(s.vkCode, w is 0x100 or 0x104, s.dwExtraInfo == InputSender.Tag, Environment.TickCount64)) return 1;
        }
        return CallNextHookEx(0, code, w, l);
    }

    /// <summary>返回 true 表示不再把这个键传给其他软件。</summary>
    internal bool HandleKey(uint vk, bool down, bool own, long now)
    {
        if (own) return false; // 本软件发出的按键不能触发停止，也不能回答确认卡
        if (down) Volatile.Write(ref _lastPress, now);
        if (vk is 0x11 or 0xA2 or 0xA3) _ctrl = down;
        if (vk == KeyChord.Escape)
        {
            if (down && !_escDown)
            {
                if (now - _lastEsc <= DoubleEscMs) { _lastEsc = long.MinValue / 2; _stop.Request(StopReason.EscTwice); }
                else _lastEsc = now;
            }
            _escDown = down;
        }
        else if (down) _lastEsc = long.MinValue / 2;

        if (!down) return _swallowed.Remove(vk);
        if (_swallowed.Contains(vk)) return true; // 按住不放产生的重复
        if (KeyFilter?.Invoke(vk, _ctrl) != true) return false;
        _swallowed.Add(vk);
        return true;
    }

    public void Dispose()
    {
        if (_threadId == 0) return;
        PostThreadMessageW(_threadId, WM_QUIT, 0, 0);
        _thread.Join(1000);
    }
}
