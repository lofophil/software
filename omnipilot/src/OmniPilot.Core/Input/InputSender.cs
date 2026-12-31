using OmniPilot.Core.Interop;
using OmniPilot.Core.Screen;
using static OmniPilot.Core.Interop.Native;

namespace OmniPilot.Core.Input;

public enum MouseButton { Left, Right }

/// <summary>把输入交给系统。测试用替身代替，不会动到真实的鼠标键盘。</summary>
internal interface IInputDevice
{
    void Send(INPUT[] batch);
    PixelPoint Cursor { get; }
}

internal sealed unsafe class SystemInputDevice : IInputDevice
{
    public void Send(INPUT[] batch)
    {
        fixed (INPUT* p = batch)
            if (SendInput((uint)batch.Length, p, sizeof(INPUT)) != batch.Length)
                throw new InvalidOperationException("系统没有接受输入，可能是锁屏、授权提示或管理员窗口");
    }

    public PixelPoint Cursor
    {
        get { Dpi.EnsureThread(); GetCursorPos(out var p); return new(p.X, p.Y); }
    }
}

/// <summary>
/// 唯一发送鼠标键盘输入的地方。所有输入都带标记，按下的键和鼠标键记在账上，停止时全部释放。
/// 发送和释放使用同一把锁：令牌取消后不会再有新的按下。
/// </summary>
public sealed class InputSender
{
    /// <summary>写在 dwExtraInfo 中的标记，用来区分本软件和用户的输入。</summary>
    public const uint Tag = 0x4F4D4E49;

    private readonly IInputDevice _device;
    private readonly Func<VirtualDesktop> _desktop;
    private readonly object _lock = new();
    private readonly HashSet<ushort> _keys = [];
    private readonly HashSet<MouseButton> _buttons = [];
    private long _expected;
    private long _lastMove;

    public InputSender() : this(new SystemInputDevice(), VirtualDesktop.Current) { }
    internal InputSender(IInputDevice device, Func<VirtualDesktop> desktop) { _device = device; _desktop = desktop; }

    public PixelPoint Cursor => _device.Cursor;
    internal VirtualDesktop Desktop => _desktop();

    /// <summary>鼠标应该在的位置；偏离它说明用户动了鼠标。</summary>
    internal PixelPoint Expected
    {
        get { var v = Interlocked.Read(ref _expected); return new((int)(v >> 32), (int)v); }
        set => Interlocked.Exchange(ref _expected, Pack(value));
    }
    private static long Pack(PixelPoint p) => ((long)p.X << 32) | (uint)p.Y;

    /// <summary>
    /// 鼠标停在回传带回的位置时，以后就以这里为准。否则过了回传的有效时间，软件还在打字，会被当成用户移动。
    /// 软件同时又移动了鼠标时（预期位置已经不是 before）不改。
    /// </summary>
    internal void Settle(PixelPoint before, PixelPoint now) => Interlocked.CompareExchange(ref _expected, Pack(now), Pack(before));

    // 远程桌面的客户端会把我们移动后的位置再发回来，不带标记，还可能晚于下一次移动。
    // 用单独的锁：发送输入时持有 _lock 并等待钩子，钩子线程不能再等 _lock。
    private const int EchoMs = 2000, EchoTolerance = 2;
    private readonly Queue<(PixelPoint P, long At)> _trail = new();

    private void NoteSent(PixelPoint p)
    {
        long now = Environment.TickCount64;
        lock (_trail)
        {
            while (_trail.TryPeek(out var old) && now - old.At > EchoMs) _trail.Dequeue();
            _trail.Enqueue((p, now));
        }
    }

    /// <summary>这个位置是不是本软件刚刚移动到过的，即远程客户端的回传。用户真的移动时会离开这些位置。</summary>
    internal bool IsEcho(PixelPoint p, long now)
    {
        lock (_trail) return _trail.Any(t => now - t.At <= EchoMs && t.P.DistanceTo(p) <= EchoTolerance);
    }

    /// <summary>软件最近一次移动鼠标的时间。按键、点击和滚轮不算。</summary>
    internal long LastMoveTicks => Interlocked.Read(ref _lastMove);
    internal bool AnythingHeld { get { lock (_lock) return _keys.Count + _buttons.Count > 0; } }

    private void Send(CancellationToken ct, params INPUT[] batch)
    {
        lock (_lock)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var i in batch) Track(i);
            if (batch.Any(i => i.type == INPUT_MOUSE && (i.u.mi.dwFlags & MOUSEEVENTF_MOVE) != 0)) Interlocked.Exchange(ref _lastMove, Environment.TickCount64);
            _device.Send(batch);
        }
    }

    private void Track(INPUT i)
    {
        if (i.type == INPUT_KEYBOARD)
        {
            if ((i.u.ki.dwFlags & KEYEVENTF_UNICODE) != 0) return;
            if ((i.u.ki.dwFlags & KEYEVENTF_KEYUP) != 0) _keys.Remove(i.u.ki.wVk); else _keys.Add(i.u.ki.wVk);
            return;
        }
        var f = i.u.mi.dwFlags;
        if ((f & MOUSEEVENTF_LEFTDOWN) != 0) _buttons.Add(MouseButton.Left);
        if ((f & MOUSEEVENTF_LEFTUP) != 0) _buttons.Remove(MouseButton.Left);
        if ((f & MOUSEEVENTF_RIGHTDOWN) != 0) _buttons.Add(MouseButton.Right);
        if ((f & MOUSEEVENTF_RIGHTUP) != 0) _buttons.Remove(MouseButton.Right);
    }

    /// <summary>
    /// 释放全部还按着的键。停止、出错和退出时调用，可以重复调用。
    /// 系统不接受输入时（如正在锁屏）返回 false 并保留记录，解锁后再释放。
    /// </summary>
    public bool ReleaseAll()
    {
        lock (_lock)
        {
            if (_keys.Count + _buttons.Count == 0) return true;
            var ups = _keys.Select(k => Key(k, true)).Concat(_buttons.Select(b => Button(b, false))).ToArray();
            try { _device.Send(ups); }
            catch (InvalidOperationException e)
            {
                Store.CoreLog.Warn("释放按键失败：" + e.Message);
                return false;
            }
            _keys.Clear();
            _buttons.Clear();
            return true;
        }
    }

    private static INPUT Mouse(uint flags, int x = 0, int y = 0, int data = 0) => new()
    {
        type = INPUT_MOUSE, u = { mi = new() { dx = x, dy = y, dwFlags = flags, mouseData = (uint)data, dwExtraInfo = Tag } },
    };
    private static INPUT Button(MouseButton b, bool down) => Mouse(b == MouseButton.Left
        ? down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP
        : down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP);
    private static INPUT Key(ushort vk, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = { ki = new() { wVk = vk, wScan = (ushort)MapVirtualKeyW(vk, 0), dwExtraInfo = Tag,
            dwFlags = (up ? KEYEVENTF_KEYUP : 0) | (KeyChord.IsExtended(vk) ? KEYEVENTF_EXTENDEDKEY : 0) } },
    };
    private static INPUT Unicode(char c, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = { ki = new() { wScan = c, dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0), dwExtraInfo = Tag } },
    };

    private INPUT MoveInput(PixelPoint p, VirtualDesktop d)
    {
        var (ax, ay) = d.ToAbsolute(p);
        return Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, ax, ay);
    }

    /// <summary>移动鼠标并核对位置，差超过 1 像素时再移动一次。返回实际位置。</summary>
    public PixelPoint MoveTo(PixelPoint p, CancellationToken ct)
    {
        var d = _desktop();
        if (!d.OnScreen(p)) throw new ArgumentOutOfRangeException(nameof(p), $"({p.X},{p.Y}) 不在任何屏幕上");
        for (int i = 0; ; i++)
        {
            Expected = p;
            NoteSent(p);
            Send(ct, MoveInput(p, d));
            var now = _device.Cursor;
            if (now.DistanceTo(p) <= 1 || i == 2) return now;
        }
    }

    /// <summary>
    /// 平滑地移到 to，约 0.1 到 0.2 秒。途中鼠标离开了软件放的位置（用户在动它），就停在那里并返回 false。
    /// </summary>
    public async Task<bool> GlideAsync(PixelPoint to, CancellationToken ct)
    {
        var from = _device.Cursor;
        int steps = (int)Math.Clamp(from.DistanceTo(to) / 60, 1, 10);
        for (int i = 1; i <= steps; i++)
        {
            if (i > 1)
            {
                await Task.Delay(10, ct).ConfigureAwait(false);
                if (_device.Cursor is var now && now.DistanceTo(Expected) > Safety.StopController.MouseTolerance && !IsEcho(now, Environment.TickCount64)) return false;
            }
            var p = new PixelPoint(from.X + (to.X - from.X) * i / steps, from.Y + (to.Y - from.Y) * i / steps);
            // 几块屏幕高低不齐时，直线会经过不属于任何屏幕的地方
            if (i == steps || _desktop().OnScreen(p)) MoveTo(p, ct);
        }
        return _device.Cursor.DistanceTo(to) <= 2;
    }

    /// <summary>移动、按下和抬起放在同一次发送中，中间不会被打断。</summary>
    public void Click(PixelPoint p, MouseButton b, int count, CancellationToken ct)
    {
        if (MoveTo(p, ct).DistanceTo(p) > 2) throw new InvalidOperationException("鼠标没有到达目标位置");
        var move = MoveInput(p, _desktop());
        var batch = new List<INPUT> { move };
        for (int i = 0; i < count; i++) { batch.Add(Button(b, true)); batch.Add(Button(b, false)); }
        Send(ct, [.. batch]);
    }

    public async Task DragAsync(PixelPoint from, PixelPoint to, CancellationToken ct)
    {
        MoveTo(from, ct);
        try
        {
            Send(ct, Button(MouseButton.Left, true));
            await Task.Delay(60, ct).ConfigureAwait(false);
            const int steps = 14;
            for (int i = 1; i <= steps; i++)
            {
                MoveTo(new(from.X + (to.X - from.X) * i / steps, from.Y + (to.Y - from.Y) * i / steps), ct);
                await Task.Delay(16, ct).ConfigureAwait(false);
            }
            await Task.Delay(60, ct).ConfigureAwait(false);
            Send(ct, MoveInput(to, _desktop()), Button(MouseButton.Left, false)); // 回传可能把鼠标带回上一个位置
        }
        finally { ReleaseAll(); }
    }

    /// <summary>dy 为正向下，dx 为正向右，单位是滚轮格数。</summary>
    public async Task ScrollAsync(PixelPoint p, int dx, int dy, CancellationToken ct)
    {
        MoveTo(p, ct);
        // 被回传带走时移回来，否则会滚到别的控件；用户移动的不能移回来，要留给停止功能判断
        void Back() { if (_device.Cursor is var c && c.DistanceTo(p) > EchoTolerance && IsEcho(c, Environment.TickCount64)) MoveTo(p, ct); }
        for (int i = 0; i < Math.Abs(dy); i++)
        {
            Back();
            Send(ct, Mouse(MOUSEEVENTF_WHEEL, data: dy > 0 ? -120 : 120));
            await Task.Delay(12, ct).ConfigureAwait(false);
        }
        for (int i = 0; i < Math.Abs(dx); i++)
        {
            Back();
            Send(ct, Mouse(MOUSEEVENTF_HWHEEL, data: dx > 0 ? 120 : -120));
            await Task.Delay(12, ct).ConfigureAwait(false);
        }
    }

    /// <summary>不知道目标收到多少时使用：只限制速度。</summary>
    public Task TypeAsync(string text, CancellationToken ct) => TypeAsync(text, new TypingPace(new NoTypingTarget()), ct);

    /// <summary>
    /// 逐字发送 Unicode，不受输入法影响。换行发送 Enter，Tab 发送 Tab 键。
    /// 交给系统的文字收不回来，所以由 pace 确认目标收到前面的，才发下一段；没有确认的不超过约 32 字。
    /// </summary>
    internal async Task TypeAsync(string text, TypingPace pace, CancellationToken ct)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        await pace.StartAsync(ct).ConfigureAwait(false);
        for (int i = 0; i < text.Length;)
        {
            if (text[i] is '\n' or '\t')
            {
                // Enter 和 Tab 可能换行、缩进或换到下一个控件，前后的字数不能连着算
                await pace.DrainAsync(ct).ConfigureAwait(false);
                pace.Check();
                Press(new KeyChord([], text[i] == '\n' ? KeyChord.Enter : KeyChord.Tab), ct);
                if (++i < text.Length) await pace.RestartAsync(ct).ConfigureAwait(false);
                continue;
            }
            int max = await pace.RoomAsync(ct).ConfigureAwait(false), n = 0;
            while (n < max && i + n < text.Length && text[i + n] is not ('\n' or '\t')) n++;
            if (char.IsHighSurrogate(text[i + n - 1]) && i + n < text.Length) n++; // 表情等占两个字符，不能拆开
            pace.Check();
            Send(ct, [.. text.Substring(i, n).SelectMany(c => new[] { Unicode(c, false), Unicode(c, true) })]);
            pace.Sent(n);
            i += n;
        }
        if (text.Length > 0 && text[^1] is not ('\n' or '\t')) await pace.DrainAsync(ct).ConfigureAwait(false);
    }

    public void Press(KeyChord k, CancellationToken ct)
    {
        var batch = k.Modifiers.Select(m => Key(m, false)).ToList();
        batch.Add(Key(k.Main, false));
        batch.Add(Key(k.Main, true));
        batch.AddRange(k.Modifiers.Reverse().Select(m => Key(m, true)));
        Send(ct, [.. batch]);
    }

    /// <summary>发送一个没有作用的键，让系统允许本软件切换前台窗口。</summary>
    internal void Nudge(CancellationToken ct) => Send(ct, Key(0xE8, false), Key(0xE8, true));
}
