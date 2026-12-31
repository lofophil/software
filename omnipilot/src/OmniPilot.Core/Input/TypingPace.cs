using System.Diagnostics;

namespace OmniPilot.Core.Input;

/// <summary>输入文字时，向目标软件询问已经收到多少。</summary>
internal interface ITypingTarget
{
    /// <summary>发送每一段之前调用；前台换了窗口时抛出异常。</summary>
    void Check();
    /// <summary>
    /// 每次只能有一个字没有确认。用无障碍接口读内容时，目标可能取出一个字、还没有处理完又取出下一个，
    /// 前一个就会出错；实测每次发 16 字时，1500 字约错 1 个，逐字确认时没有出错。
    /// </summary>
    bool OneByOne { get; }
    /// <summary>重新找到现在有焦点的文字框。Tab 会换到下一个控件。</summary>
    Task RefocusAsync(CancellationToken ct);
    /// <summary>文字框现在的字数；读不到时返回 null。</summary>
    Task<int?> LengthAsync(CancellationToken ct);
    /// <summary>字数长时间不变时调用：焦点还在原来的文字框上吗。</summary>
    Task<bool> StillFocusedAsync(CancellationToken ct);
    /// <summary>
    /// 目标窗口回答消息用了多少毫秒，正忙着处理按键时会慢。null 表示没有响应：不能继续发送，否则恢复后会一下子全部输入。
    /// </summary>
    Task<int?> ReplyAsync(CancellationToken ct);
    /// <summary>和上一次看时相比，文字框的画面有没有变；第一次看返回 false，看不了时返回 null。光标闪烁不算。</summary>
    Task<bool?> ChangedAsync(CancellationToken ct);
}

/// <summary>读不到目标的情况：只限制速度。</summary>
internal sealed class NoTypingTarget : ITypingTarget
{
    public void Check() { }
    public bool OneByOne => false;
    public Task RefocusAsync(CancellationToken ct) => Task.CompletedTask;
    public Task<int?> LengthAsync(CancellationToken ct) => Task.FromResult<int?>(null);
    public Task<bool> StillFocusedAsync(CancellationToken ct) => Task.FromResult(true);
    public Task<int?> ReplyAsync(CancellationToken ct) => Task.FromResult<int?>(0);
    public Task<bool?> ChangedAsync(CancellationToken ct) => Task.FromResult<bool?>(null);
}

/// <summary>
/// 控制输入的速度。能读到字数时，确认收到后再发；读不到时每秒不超过约 90 字，并从目标回答消息的快慢看出它有没有处理完，处理完再发。
/// 有的软件一直马上回答消息，文字却出现得很慢，所以每输入一小段还要看画面有没有跟上，没有跟上就等。
/// 目标处理得越慢，没有确认的文字就越少，所以停止后很快不再有新的文字。
/// </summary>
internal sealed class TypingPace(ITypingTarget target)
{
    public const int MaxPending = 32;
    /// <summary>没有确认的文字，按目标的处理速度，要在这么多秒内全部出现。</summary>
    private const double Tail = 0.3;
    private const int First = 6, Chunk = 16, BlindChunk = 4, BlindDelay = 45, SteadyMs = 100, StallMs = 1500, HungMs = 5000;

    /// <summary>回答消息不超过这么多毫秒时，当作没有在处理按键。</summary>
    public const int Quick = 3;
    /// <summary>刚发出的按键要过一会才到目标，这之前的回答不能说明问题。</summary>
    private const int Arrive = 15;
    /// <summary>读不到字数时，没有处理的文字要在这么多毫秒内全部出现。</summary>
    private const int BlindTail = 250;

    /// <summary>没有看过画面的文字，按目标显示的速度，要在这么多秒内全部出现。</summary>
    private const double LookTail = 0.4;
    /// <summary>画面这么多毫秒没有变化，才算跟上了；一直没有变化或一直在变时，最多等多久。</summary>
    private const int LookQuiet = 120, LookNothing = 1500, LookLimit = 2500;
    private const int FirstLook = 2, MostLook = 24;

    private bool _blind;
    /// <summary>画面能用来判断；已经有可以比较的画面；上次看过以后又发了多少字、从什么时候开始；再发多少字就要看；连续几次看不出。</summary>
    private bool _look = true, _watching;
    private int _unseen, _sight = FirstLook, _strikes;
    private long _unseenSince;
    /// <summary>读不到字数时，发出后还不知道有没有处理完的字数；处理一个字要的毫秒数，-1 为还不知道。</summary>
    private int _owed, _cost = -1;
    /// <summary>刚开始，或刚按过 Enter、Tab：可能有选中的文字被替换，字数还不能直接比较。</summary>
    private bool _fresh;
    private int _base, _sent, _seen, _window = First;
    private double _rate; // 目标每秒处理的字数，0 为还不知道
    private long _lastChange, _lastSend;

    /// <summary>已经发送、还没有确认收到的字数。</summary>
    internal int Pending => _blind ? 0 : Math.Max(0, _base + _sent - _seen);
    internal bool Blind => _blind;

    private static long Now => Environment.TickCount64;

    public void Check() => target.Check();

    public async Task StartAsync(CancellationToken ct)
    {
        await target.RefocusAsync(ct).ConfigureAwait(false);
        var sw = Stopwatch.StartNew();
        // 正文太长、每次都要很久才能读完时，按读不到处理
        _blind = await target.LengthAsync(ct).ConfigureAwait(false) is not { } n || sw.ElapsedMilliseconds > 250 || !Set(n);
        _fresh = true;
        _window = target.OneByOne ? 1 : First;
        _lastChange = Now;

        bool Set(int length) { (_base, _seen, _sent) = (length, length, 0); return true; }
    }

    /// <summary>按过 Enter 或 Tab 之后：等它生效（字数不再变化），再从新的位置算起。</summary>
    public async Task RestartAsync(CancellationToken ct)
    {
        int last = _seen;
        for (long since = Now, end = since + 1000; !_blind && Now < end && Now - since < 60;)
        {
            await Task.Delay(15, ct).ConfigureAwait(false);
            if (await target.LengthAsync(ct).ConfigureAwait(false) is { } n && n != last) (last, since) = (n, Now);
        }
        if (_blind)
        {
            await Task.Delay(BlindDelay, ct).ConfigureAwait(false);
            (_owed, _lastSend) = (_owed + 1, Now); // 按键本身也要处理
            await SettleAsync(ct).ConfigureAwait(false);
            _watching = false; // 换行或换了控件，画面已经不同
        }
        await StartAsync(ct).ConfigureAwait(false);
    }

    /// <summary>等到可以再发送，返回这一段最多多少字。</summary>
    public async Task<int> RoomAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (_blind)
            {
                var wait = BlindDelay - (Now - _lastSend);
                if (wait > 0) await Task.Delay((int)wait, ct).ConfigureAwait(false);
                if (_owed > 0) await SettleAsync(ct).ConfigureAwait(false);
                else await WaitResponseAsync(ct).ConfigureAwait(false);
                if (_look && _unseen >= _sight) await LookAsync(ct).ConfigureAwait(false);
                if (_look && !_watching) (_watching, _look) = (true, await target.ChangedAsync(ct).ConfigureAwait(false) is not null);
                int room = _cost < 0 ? 1 : Math.Clamp(BlindTail / Math.Max(1, _cost), 1, BlindChunk);
                return _look ? Math.Clamp(_sight - _unseen, 1, room) : room;
            }
            if (Pending == 0) return Math.Min(_window, Chunk);
            // 剩一半时就发下一段，不用等全部收到
            if (!_fresh && Pending <= _window / 2) return Math.Clamp(_window - Pending, 1, Chunk);
            await PollAsync(ct).ConfigureAwait(false);
        }
    }

    public void Sent(int n)
    {
        if (Pending == 0) _lastChange = Now;
        _sent += n;
        _lastSend = Now;
        if (!_blind) return;
        _owed += n;
        if (_unseen == 0) _unseenSince = Now;
        _unseen += n;
    }

    /// <summary>等已经发送的文字全部收到。</summary>
    public async Task DrainAsync(CancellationToken ct)
    {
        while (!_blind && Pending > 0) await PollAsync(ct).ConfigureAwait(false);
        if (!_blind) return;
        await SettleAsync(ct).ConfigureAwait(false);
        if (_look && _watching && _unseen > 0) await LookAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 等画面跟上：文字出现后不再变化，才继续发送，并从用了多久算出下次可以先发多少字。
    /// 一直没有变化，或一直在变（例如播放动画）的软件看不出来，连续两次就不再看，只靠限速。
    /// </summary>
    private async Task LookAsync(CancellationToken ct)
    {
        long start = Now, last = 0, gap = 0;
        while (true)
        {
            target.Check();
            if (await target.ChangedAsync(ct).ConfigureAwait(false) is not { } changed) { _look = false; break; }
            long now = Now;
            // 一个字一个字出现时，两次变化之间会停一下，要等得比这个间隔更久
            if (changed) (gap, last) = (Math.Max(gap, now - (last == 0 ? _lastSend : last)), now);
            else if (last > 0 && now - last >= Math.Max(LookQuiet, gap * 5 / 2))
            {
                double perSecond = _unseen * 1000.0 / Math.Max(1, last - _unseenSince);
                (_sight, _strikes) = (Math.Clamp((int)(perSecond * LookTail), 1, Math.Min(MostLook, _sight * 2 + 2)), 0);
                break;
            }
            if (now - start >= (last == 0 ? LookNothing : LookLimit + gap * 5 / 2))
            {
                _sight = FirstLook;
                if (++_strikes < 2) break;
                Store.CoreLog.Info(last == 0 ? "输入后画面没有变化，看不出文字有没有出现，只限制速度" : "画面一直在变，看不出文字有没有出现，只限制速度");
                _look = false;
                break;
            }
            await Task.Delay(20, ct).ConfigureAwait(false);
        }
        _unseen = 0;
    }

    /// <summary>
    /// 读不到字数时，等目标处理完已经发送的文字。连续答得快就是处理完了；一直答得慢的软件（例如不停播放动画）
    /// 分不清是不是按键造成的，按“每个字都要这么久”算时间，不会一直等下去。
    /// </summary>
    private async Task SettleAsync(CancellationToken ct)
    {
        for (int calm = 0, slowest = 0; _owed > 0;)
        {
            target.Check();
            if (await target.ReplyAsync(ct).ConfigureAwait(false) is not { } ms)
            {
                await WaitResponseAsync(ct).ConfigureAwait(false);
                (slowest, calm) = (Math.Max(slowest, 300), 0);
                continue;
            }
            long since = Now - _lastSend;
            if (ms > Quick) (slowest, calm) = (Math.Max(slowest, ms), 0);
            else if (since >= Arrive) calm++;
            if (calm >= 2 || slowest > 0 && since > Arrive + _owed * slowest * 5L / 4) (_owed, _cost) = (0, slowest);
            else await Task.Delay(calm > 0 ? 1 : 5, ct).ConfigureAwait(false);
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        await Task.Delay(target.OneByOne ? 1 : 8, ct).ConfigureAwait(false);
        target.Check();
        var length = await target.LengthAsync(ct).ConfigureAwait(false);
        long quiet = Now - _lastChange;
        if (length is not { } n)
        {
            await WaitResponseAsync(ct).ConfigureAwait(false);
            if (quiet > StallMs) TurnBlind();
            return;
        }
        if (n != _seen)
        {
            if (n > _seen)
            {
                double r = (n - _seen) * 1000.0 / Math.Max(1, quiet);
                _rate = _rate == 0 ? r : (_rate + r) / 2;
                if (!target.OneByOne) _window = Math.Clamp((int)(_rate * Tail), 2, MaxPending);
            }
            (_seen, _lastChange) = (n, Now);
            if (_fresh && Pending == 0) _fresh = false;
            return;
        }
        if (_fresh)
        {
            // 选中的文字被替换时，字数增加得比发送的少，甚至变少；不再变化就算收到了
            if (quiet < (n == _base ? 5 * SteadyMs : SteadyMs)) return;
            if (n == _base && !await target.StillFocusedAsync(ct).ConfigureAwait(false)) await target.RefocusAsync(ct).ConfigureAwait(false);
            if (await target.LengthAsync(ct).ConfigureAwait(false) is { } from) (_base, _seen, _sent) = (from, from, 0);
            _fresh = false;
            return;
        }
        if (quiet < StallMs) return;
        if (!await target.StillFocusedAsync(ct).ConfigureAwait(false)) throw new InvalidOperationException("光标离开了输入的位置，后面的文字没有输入");
        // 文字框自己改动了内容（例如加分隔符或限制字数），字数对不上：改为限速
        Store.CoreLog.Info($"输入时字数对不上，改为限速，相差 {Pending} 字");
        TurnBlind();
    }

    private void TurnBlind() => (_owed, _cost, _blind) = (Pending, -1, true);

    private async Task WaitResponseAsync(CancellationToken ct)
    {
        for (var sw = Stopwatch.StartNew(); await target.ReplyAsync(ct).ConfigureAwait(false) is null;)
        {
            target.Check();
            if (sw.ElapsedMilliseconds > HungMs) throw new InvalidOperationException("目标软件没有响应，后面的文字没有输入");
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
    }
}
