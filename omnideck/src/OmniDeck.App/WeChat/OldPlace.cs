using OmniDeck.App.Workspaces;
using OmniDeck.Core.Data;
using OmniDeck.Core.WeChat;

namespace OmniDeck.App.WeChat;

/// <summary>
/// Remembers where WeChat was before it was docked, and puts it back. The place is saved before WeChat is moved for the first time and
/// forgotten only when WeChat has it again. If OmniDeck ends in any other way, the next start finds it here.
/// </summary>
internal sealed class OldPlace
{
    private const string Key = "wechat.place";
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(1000);

    /// <summary>For the last moment of the program, when the database may be closed already.</summary>
    private static WindowPlace? _open;

    private readonly Database _db;
    private WindowPlace? _mine;
    private Return? _returning;

    /// <summary>WeChat is on its way back.</summary>
    private sealed class Return(WindowPlace place)
    {
        private readonly CancellationTokenSource _stop = new();
        public WindowPlace Place { get; } = place;
        public Task<bool> Work { get; private set; } = Task.FromResult(false);

        public void Start() => Work = Task.Run(() => GiveBack(Place, _stop.Token));
        public void Stop() => _stop.Cancel();
    }

    static OldPlace()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => LastChance();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => LastChance();
    }

    public OldPlace(Database db) => _db = db;

    public void Remember(WeChatWindow window)
    {
        var place = OtherWindow.PlaceOf(window.Handle, window.ProcessId, window.Started.Ticks);
        // Docked again before it was back: the place it was going to is the right one.
        if (_returning is { } returning)
        {
            _returning = null;
            returning.Stop();
            if (returning.Place.Handle == place.Handle && !returning.Work.IsCompleted) place = returning.Place;
        }
        _db.SetSetting(Key, place.ToText());
        _open = _mine = place;
    }

    /// <summary>Puts WeChat back. Completes when it is there, or when it does not get there in time.</summary>
    public async Task GiveBackAsync()
    {
        if (Take() is not { } place) return;
        var returning = _returning = new Return(place);
        returning.Start();
        var isBack = await returning.Work;
        if (_returning != returning) return; // docked again, or the window was closed and has taken care of the rest
        _returning = null;
        if (isBack) Forget();
    }

    /// <summary>The same while the program ends.</summary>
    public void GiveBackNow()
    {
        if (Take() is { } place)
        {
            _returning = new Return(place);
            _returning.Start();
        }
        var returning = _returning;
        _returning = null;
        if (returning?.Work.GetAwaiter().GetResult() == true) Forget();
    }

    /// <summary>
    /// After OmniDeck was ended by force. A WeChat that was closed since opens at a place of its own, so there is nothing to do then.
    /// </summary>
    /// <returns>True when WeChat was put back.</returns>
    public async Task<bool> RecoverAsync()
    {
        if (_open is not null || WindowPlace.Parse(_db.GetSetting(Key)) is not { } place) return false;
        if (!IsSame(place))
        {
            Forget();
            return false;
        }
        _open = _mine = place;
        await GiveBackAsync();
        return true;
    }

    private WindowPlace? Take()
    {
        var place = _mine;
        if (place is not null) _open = _mine = null;
        return place;
    }

    private void Forget() => _db.SetSetting(Key, "");

    private static bool IsSame(WindowPlace place) =>
        OtherWindow.Exists((IntPtr)place.Handle) && OtherWindow.ProcessOf((IntPtr)place.Handle) == place.ProcessId
        && WeChatFinder.StartOf(place.ProcessId) is { } started && Math.Abs(started.Ticks - place.Started) < TimeSpan.TicksPerSecond;

    /// <returns>False when WeChat does not respond. The requests are left with it, but nobody knows whether it will follow them.</returns>
    private static bool GiveBack(WindowPlace place, CancellationToken stop)
    {
        var window = (IntPtr)place.Handle;
        if (!OtherWindow.Exists(window) || OtherWindow.ProcessOf(window) != place.ProcessId) return true;
        place = place.On(WindowPlacer.Screens());
        OtherWindow.PutBack(place);
        if (OtherWindow.IsHung(window)) return false;
        if (place.Show != 1) return true;

        var end = DateTime.UtcNow + Patience;
        for (var wait = 0; DateTime.UtcNow < end && !stop.IsCancellationRequested; wait++)
        {
            Thread.Sleep(20);
            if (!OtherWindow.Exists(window) || (OtherWindow.Bounds(window) == place.Bounds && !OtherWindow.IsMinimized(window))) return true;
            if (wait % 10 == 9) OtherWindow.PutBounds(place);
        }
        return !OtherWindow.IsHung(window); // it answers, but has decided on another size
    }

    private static void LastChance()
    {
        if (Interlocked.Exchange(ref _open, null) is { } place && OtherWindow.Exists((IntPtr)place.Handle) && OtherWindow.ProcessOf((IntPtr)place.Handle) == place.ProcessId)
            OtherWindow.PutBack(place.On(WindowPlacer.Screens()));
    }
}
