using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using OmniDeck.App.Columns;
using OmniDeck.App.Shell;
using OmniDeck.Core.Data;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.App.Workspaces;

/// <summary>
/// Knows every window and what it shows. A workspace is on screen in one window at most.
/// There is one manager per <see cref="AppServices"/>.
/// </summary>
public sealed class WorkspaceManager
{
    private static readonly ConditionalWeakTable<AppServices, WorkspaceManager> All = [];

    /// <summary>
    /// Windows closed within this time of the last one count as closed together, for example with
    /// "close all windows" in the taskbar, and all come back at the next start.
    /// </summary>
    internal static TimeSpan ClosedTogether { get; set; } = TimeSpan.FromSeconds(5);

    private readonly AppServices _services;
    private readonly List<WindowDecks> _windows = [];
    private readonly Dictionary<long, (long WorkspaceId, DispatcherTimer Timer)> _closedRows = [];
    private WindowDecks? _lastUsed;
    private DeckView? _active;

    private WorkspaceManager(AppServices services)
    {
        _services = services;
        Store = new WorkspaceStore(services.Db);
    }

    public static WorkspaceManager Of(AppServices services) => All.GetValue(services, s => new WorkspaceManager(s));

    public WorkspaceStore Store { get; }

    public IReadOnlyList<MainWindow> Windows => _windows.ConvertAll(w => w.Window);

    /// <summary>Raised when workspaces, their names, or their windows have changed.</summary>
    public event Action? Changed;

    /// <summary>Raised for each workspace that is opened, before its columns exist. Other modules attach to its events here.</summary>
    public event Action<DeckView>? DeckCreated;

    /// <summary>Raised after columns were opened, added, closed or put in another order, in any workspace that is open.</summary>
    public event Action? ColumnsChanged;

    internal void RaiseColumnsChanged() => ColumnsChanged?.Invoke();
    internal void RaiseChanged() => Changed?.Invoke();
    internal void RaiseDeckCreated(DeckView deck) => DeckCreated?.Invoke(deck);

    // ---- Starting ----

    /// <summary>The first window of the last session, or a new one. The caller shows it.</summary>
    public MainWindow CreateFirstWindow()
    {
        var saved = Store.Windows().FirstOrDefault();
        return NewWindow(saved?.WorkspaceId ?? Store.All()[0].Id, saved?.Bounds, saved?.Maximized ?? false, saved?.Id);
    }

    /// <summary>Opens the remaining windows of the last session and their pages.</summary>
    public Task OpenOtherWindowsAsync()
    {
        var loading = new List<Task>();
        foreach (var saved in Store.Windows().Where(s => FindShown(s.WorkspaceId) is null))
        {
            var window = NewWindow(saved.WorkspaceId, saved.Bounds, saved.Maximized, saved.Id);
            window.ShowActivated = false; // the first window keeps the keyboard
            window.Show();
            window.ShowActivated = true; // only meant for now: WPF refuses to show a maximised window again without it
            loading.Add(window.LoadAsync());
        }
        return Task.WhenAll(loading);
    }

    private MainWindow NewWindow(long workspaceId, PixelRect? bounds, bool maximized, long? savedId)
    {
        var window = new MainWindow(_services, workspaceId);
        var decks = window.Decks;
        decks.SavedId = savedId;
        decks.Placer = new WindowPlacer(window, bounds, maximized, () => SaveWindow(decks));
        return window;
    }

    // ---- Workspaces ----

    /// <summary>Shows a workspace in the given window, or brings forward the window that already shows it.</summary>
    public Task ShowAsync(long workspaceId, MainWindow window)
    {
        if (FindShown(workspaceId) is { } shown && shown.Window != window)
        {
            shown.Window.BringForward();
            return Task.CompletedTask;
        }
        return window.Decks.ShowAsync(workspaceId);
    }

    /// <summary>For the shortcuts Ctrl+1 to Ctrl+9. Numbers without a workspace do nothing.</summary>
    public Task ShowNumberAsync(int number, MainWindow window) =>
        Store.All().ElementAtOrDefault(number - 1) is { } workspace ? ShowAsync(workspace.Id, window) : Task.CompletedTask;

    /// <summary>Opens a workspace in a window of its own, on a free screen if there is one.</summary>
    public async Task<MainWindow> OpenInNewWindowAsync(long workspaceId, MainWindow from)
    {
        if (FindShown(workspaceId) is { } shown)
        {
            shown.Window.BringForward();
            return shown.Window;
        }
        PixelRect? place = from.Decks.Placer is { } placer
            ? ScreenRule.PlaceNew(placer.Bounds, _windows.Where(w => w.Placer is not null).Select(w => w.Placer!.Bounds), WindowPlacer.Screens())
            : null;
        var window = NewWindow(workspaceId, place, maximized: false, savedId: null);
        window.ShowActivated = from.ShowActivated;
        window.Show();
        RaiseChanged();
        await window.LoadAsync();
        return window;
    }

    /// <summary>Creates an empty workspace and shows it in the window.</summary>
    public async Task<long> CreateAsync(string name, MainWindow window)
    {
        var id = Store.Create(name);
        RaiseChanged();
        await window.Decks.ShowAsync(id);
        return id;
    }

    public void Rename(long workspaceId, string name)
    {
        Store.Rename(workspaceId, name);
        foreach (var window in _windows) window.UpdateTitle();
        RaiseChanged();
    }

    /// <summary>
    /// Deletes a workspace and its columns. A window that shows it changes to a workspace that is not on screen,
    /// or closes when there is none. Accounts and favourites stay.
    /// </summary>
    public async Task DeleteAsync(long workspaceId)
    {
        var all = Store.All();
        if (all.Count < 2) return;
        if (FindShown(workspaceId) is { } shown)
        {
            if (all.Find(w => w.Id != workspaceId && FindShown(w.Id) is null) is { } free) _ = shown.ShowAsync(free.Id);
            else shown.Window.Close();
        }
        Store.Delete(workspaceId);
        RaiseChanged();
        foreach (var window in _windows.ToList()) await window.RetireAsync(workspaceId);
        _services.RaiseAccountsChanged();
    }

    /// <summary>Closes every window. All of them come back at the next start.</summary>
    public void CloseAllWindows()
    {
        foreach (var window in Windows) window.Close();
    }

    public void BringForward() => (_lastUsed ?? _windows.FirstOrDefault())?.Window.BringForward();

    /// <summary>The window used last.</summary>
    public MainWindow? ActiveWindow => (_lastUsed ?? _windows.FirstOrDefault())?.Window;

    internal bool IsShownElsewhere(long workspaceId, WindowDecks here) => FindShown(workspaceId) is { } shown && shown != here;

    private WindowDecks? FindShown(long workspaceId) => _windows.Find(w => w.Current.WorkspaceId == workspaceId);

    /// <summary>
    /// A saved column, wherever it is. If its workspace was not opened yet, that happens out of sight in <paramref name="window"/>;
    /// its pages stay closed. Null when the column was closed meanwhile.
    /// </summary>
    internal ColumnView? FindColumn(long columnId, MainWindow window)
    {
        if (_services.Columns.Column(columnId) is not { } saved) return null;
        var deck = _windows.SelectMany(w => w.All).FirstOrDefault(d => d.WorkspaceId == saved.WorkspaceId) ?? window.Decks.Prepare(saved.WorkspaceId);
        deck.Restore();
        return deck.Views.FirstOrDefault(v => v.Column.Id == columnId);
    }

    internal void OnUseChanged(DeckView deck) => _windows.Find(w => w.All.Contains(deck))?.UpdateBackground();

    internal DeckView? TakeFromBackground(long workspaceId) => _windows.Select(w => w.Detach(workspaceId)).FirstOrDefault(d => d is not null);

    // ---- Windows ----

    internal void Add(WindowDecks window)
    {
        if (_windows.Count == 0) SystemEvents.DisplaySettingsChanged += OnScreensChanged;
        _windows.Add(window);
        if (_active is null) Use(window.Current);
    }

    internal void Remove(WindowDecks window)
    {
        _windows.Remove(window);
        if (_lastUsed == window) _lastUsed = null;
        if (_active is not null && window.All.Contains(_active)) _active = null;
        if (_windows.Count == 0)
        {
            SystemEvents.DisplaySettingsChanged -= OnScreensChanged;
            KeepClosedWindows();
            return;
        }
        if (_active is null) Use(_windows[^1].Current);
        if (window.SavedId is { } row) ForgetLater(row, window.Current.WorkspaceId);
        RaiseChanged();
    }

    /// <summary>The program ends or goes to the tray: whatever was closed just now opens again next time.</summary>
    internal void KeepClosedWindows()
    {
        foreach (var (_, timer) in _closedRows.Values) timer.Stop();
        _closedRows.Clear();
    }

    private void ForgetLater(long row, long workspaceId)
    {
        var timer = new DispatcherTimer { Interval = ClosedTogether };
        timer.Tick += (_, _) => Forget(row);
        _closedRows[row] = (workspaceId, timer);
        timer.Start();
    }

    private void Forget(long row)
    {
        if (!_closedRows.Remove(row, out var closed)) return;
        closed.Timer.Stop();
        Store.RemoveWindow(row);
    }

    internal void SaveWindow(WindowDecks window)
    {
        if (window.Placer is not { } placer || !window.Window.IsLoaded) return;
        var (workspace, bounds, maximized) = (window.Current.WorkspaceId, placer.Bounds, placer.IsMaximized);
        foreach (var (row, _) in _closedRows.Where(c => c.Value.WorkspaceId == workspace).ToList()) Forget(row);
        if (window.SavedId is { } id) Store.SaveWindow(new SavedWindow(id, workspace, bounds, maximized));
        else window.SavedId = Store.AddWindow(workspace, bounds, maximized);
    }

    internal void WindowActivated(WindowDecks window) => _lastUsed = window;

    /// <summary>Only one deck is in use at a time; its current column is the one that is heard.</summary>
    internal void Use(DeckView deck)
    {
        if (_active == deck) return;
        _active = deck;
        foreach (var other in _windows.SelectMany(w => w.All)) other.IsActive = other == deck;
        deck.IsActive = true;
    }

    private void OnScreensChanged(object? sender, EventArgs e) => Application.Current?.Dispatcher.InvokeAsync(CheckScreens);

    /// <summary>After a screen was removed or changed, brings back every window that can no longer be reached.</summary>
    internal void CheckScreens()
    {
        foreach (var window in _windows) window.Placer?.CheckScreens();
        foreach (var panel in Application.Current.Windows.OfType<PanelWindow>().ToList()) WindowPlacer.CheckScreens(panel);
    }
}
