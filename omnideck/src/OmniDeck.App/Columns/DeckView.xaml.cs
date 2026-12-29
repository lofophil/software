using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Shell;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.App.Columns;

/// <summary>The columns of one workspace: order, width, scrolling, maximising, and which one is current.</summary>
public partial class DeckView : UserControl
{
    private const double DragThreshold = 6;
    private const double AutoScrollZone = 32;

    /// <summary>Farther to the left than any screen is wide.</summary>
    internal const double OutOfSight = -8000;

    private readonly AppServices _services;
    private readonly List<ColumnView> _views = [];
    private readonly List<ColumnView> _leaving = [];
    private readonly DispatcherTimer _autoScroll = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private DeckSlot[] _slots = [];
    private bool _syncingScroller;
    private bool _restored;

    private enum Gesture { None, HeaderPressed, Moving, Resizing, MovingLine }
    private Gesture _gesture;
    private ColumnView? _gestureColumn;
    private Point _gestureStart;
    private double _gestureStartWidth;
    private double _gestureStartRatio;

    public DeckView(AppServices services, long workspaceId)
    {
        InitializeComponent();
        _services = services;
        WorkspaceId = workspaceId;
        services.Decks.Add(this);

        Strip.SizeChanged += (_, _) => Relayout();
        Strip.MouseMove += OnStripMouseMove;
        Strip.MouseLeftButtonDown += OnStripMouseDown;
        Strip.MouseLeftButtonUp += (_, _) => EndGesture(apply: true);
        Strip.LostMouseCapture += (_, _) => EndGesture(apply: false);
        Strip.MouseLeave += (_, _) => Strip.Cursor = null;
        Strip.MouseWheel += (_, e) => ScrollTo(ScrollIndex - Math.Sign(e.Delta));
        _autoScroll.Tick += (_, _) => AutoScroll();
    }

    public long WorkspaceId { get; }
    public IReadOnlyList<ColumnView> Views => _views;
    public ColumnView? Current { get; private set; }
    public ColumnView? Maximized { get; private set; }
    public int ScrollIndex { get; private set; }

    /// <summary>Lets other modules add entries to a column's menu before it opens.</summary>
    public event Action<ColumnView, ContextMenu>? ColumnMenuOpening;

    /// <summary>Lets other modules add entries to a page's right-click menu.</summary>
    public event Action<ColumnView, CoreWebView2ContextMenuRequestedEventArgs>? PageMenuOpening;

    /// <summary>Raised after columns were opened, added, closed or put in another order.</summary>
    public event Action? ColumnsChanged;

    internal void RaiseColumnMenuOpening(ColumnView column, ContextMenu menu) => ColumnMenuOpening?.Invoke(column, menu);
    internal void RaisePageMenuOpening(ColumnView column, CoreWebView2ContextMenuRequestedEventArgs e) => PageMenuOpening?.Invoke(column, e);

    // ---- Opening and closing ----

    /// <summary>Shows the saved columns and opens their pages. Completes when every page exists or has failed.</summary>
    public Task LoadAsync()
    {
        Restore();
        return Task.WhenAll(_views.Select(v => v.EnsureOpenAsync()));
    }

    /// <summary>Makes the saved columns without opening a page. Calling it again does nothing.</summary>
    internal void Restore()
    {
        if (_restored) return;
        _restored = true;
        var saved = _services.Columns.Workspace(WorkspaceId) ?? throw new InvalidOperationException("Workspace not found");
        RestoreLayout(saved);
        Split = new DeckSplit(saved.RowRatio, saved.GridRatio);
        foreach (var column in _services.Columns.Columns(WorkspaceId))
            Insert(column, _services.Accounts.Find(column.AccountId)!, _views.Count);

        Current = _views.Find(v => v.Column.Id == saved.ActiveColumnId) ?? _views.FirstOrDefault();
        if (Current is not null) Current.IsCurrent = true;
        Maximized = _views.Find(v => v.Column.Id == saved.MaximizedColumnId);
        if (Maximized is not null) Maximized.IsMaximized = true;
        ScrollIndex = saved.ScrollIndex;
        Relayout();
        ColumnsChanged?.Invoke();
    }

    /// <summary>The pages of this deck, also those just being closed. A task ends when its page exists or has failed.</summary>
    internal IEnumerable<Task> Creating => _views.Concat(_leaving).Select(v => v.Creating);

    /// <summary>Closes all pages at once so the browser can save its data and exit.</summary>
    public void CloseAll()
    {
        _autoScroll.Stop();
        _services.Decks.Remove(this);
        foreach (var view in _views.Concat(_leaving)) view.WindowClosed();
    }

    private ColumnView Insert(DeckColumn column, Account account, int index)
    {
        var view = new ColumnView(_services, this, column, account);
        _views.Insert(index, view);
        Strip.Children.Add(view);
        return view;
    }

    public async Task ShowAddDialogAsync()
    {
        var model = new AddColumnModel(_services.Accounts, Texts.Get, Texts.SiteName);
        var window = Window.GetWindow(this);
        var dialog = new AddColumnWindow(model) { Owner = window };
        if (dialog.ShowDialog() != true) return;
        if (model.Docks)
        {
            (window as MainWindow)?.WeChat.Open();
            return;
        }
        var (account, url) = model.Commit();
        await AddAsync(account, url, signInFirst: model.OpensSignIn);
    }

    /// <summary>Adds a column, makes it current and scrolls to it.</summary>
    /// <param name="signInFirst">Shows the platform's sign-in page this once; <paramref name="url"/> stays the start address.</param>
    public async Task<ColumnView> AddAsync(Account account, Uri url, int? index = null, bool signInFirst = false)
    {
        var at = Math.Clamp(index ?? _views.Count, 0, _views.Count);
        var view = Insert(_services.Columns.Add(WorkspaceId, account.Id, url.AbsoluteUri, at), account, at);
        if (Maximized is not null) SetMaximized(null);
        SetCurrent(view);
        Relayout();
        ScrollTo(Cells.ScrollToShow(ScrollIndex, at));
        ColumnsChanged?.Invoke();
        _services.RaiseAccountsChanged();
        await view.OpenAsync(signInFirst ? view.SignInUrl : null);
        return view;
    }

    /// <summary>Adds a column at the end without taking the user there. Its page stays closed until somebody needs it.</summary>
    internal ColumnView AddAtEnd(Account account, Uri url)
    {
        var view = Insert(_services.Columns.Add(WorkspaceId, account.Id, url.AbsoluteUri, _views.Count), account, _views.Count);
        if (Current is null) SetCurrent(view);
        Relayout();
        ColumnsChanged?.Invoke();
        _services.RaiseAccountsChanged();
        return view;
    }

    /// <summary>Takes the user to a column.</summary>
    internal void Show(ColumnView view)
    {
        var at = _views.IndexOf(view);
        if (at < 0) return;
        if (Maximized is not null && Maximized != view) SetMaximized(null);
        SetCurrent(view);
        ScrollTo(Cells.ScrollToShow(ScrollIndex, at));
    }

    /// <summary>
    /// Opens a link beside its column: same account on the same site, otherwise that site's first account. An article found with the search
    /// for WeChat articles keeps the account too, because Sogou shows it only to whom it has shown the list.
    /// </summary>
    public Task<ColumnView> OpenLinkAsync(ColumnView from, Uri link)
    {
        var site = Platform.SiteOf(link);
        var account = from.Account.Site == site || (from.Account.Site == Platform.WeChatArticles && ArticleSearch.IsArticle(link))
            ? from.Account
            : _services.Accounts.ForSite(site).FirstOrDefault() ?? _services.Accounts.Create(site, Texts.Get("Default.Account"));
        return AddAsync(account, link, _views.IndexOf(from) + 1);
    }

    /// <summary>Closes a column. The account and its login stay.</summary>
    public void Remove(ColumnView view)
    {
        var index = _views.IndexOf(view);
        if (index < 0) return;
        EndGesture(apply: false);
        _services.Columns.Remove(view.Column.Id);
        _views.RemoveAt(index);
        view.Visibility = Visibility.Hidden;
        _ = TakeOutAsync(view);
        if (Maximized == view) Maximized = null;
        if (Current == view)
        {
            Current = null;
            if (_views.Count > 0) SetCurrent(_views[Math.Min(index, _views.Count - 1)]);
        }
        Relayout();
        SaveView();
        ColumnsChanged?.Invoke();
        _services.RaiseAccountsChanged();
    }

    /// <summary>A page that is still starting needs its window; taken out too early it would never finish or close.</summary>
    private async Task TakeOutAsync(ColumnView view)
    {
        _leaving.Add(view);
        await view.ReleaseAsync(forGood: true);
        _leaving.Remove(view);
        Strip.Children.Remove(view);
    }

    /// <summary>Writes the titles again, because the name of a platform depends on the language.</summary>
    internal void ShowAccounts()
    {
        foreach (var view in _views) view.ShowAccount();
    }

    internal async Task ReleaseAccountAsync(long accountId)
    {
        foreach (var view in _leaving.Where(v => v.Account.Id == accountId).ToList()) await view.ReleaseAsync(forGood: true);
        foreach (var view in _views.Where(v => v.Account.Id == accountId).ToList()) await view.ReleaseAsync();
    }

    internal void ReopenAccount(long accountId)
    {
        foreach (var view in _views.Where(v => v.Account.Id == accountId).ToList()) _ = view.OpenAsync();
    }

    // ---- Current, maximised, order, width, scroll ----

    /// <summary>The current column is the one last clicked or focused. Automatic sound follows it.</summary>
    public void SetCurrent(ColumnView view)
    {
        if (!_views.Contains(view)) return;
        RaiseUsed();
        if (Current == view) return;
        if (Current is { } previous) previous.IsCurrent = false;
        Current = view;
        view.IsCurrent = true;
        SaveView();
    }

    public void ToggleMaximize(ColumnView view)
    {
        SetMaximized(Maximized == view ? null : view);
        SetCurrent(view);
    }

    private void SetMaximized(ColumnView? view)
    {
        EndGesture(apply: false);
        if (Maximized is { } previous) previous.IsMaximized = false;
        Maximized = view;
        if (view is not null) view.IsMaximized = true;
        Relayout();
        SaveView();
    }

    public void Move(ColumnView view, int newIndex)
    {
        var index = _views.IndexOf(view);
        newIndex = Math.Clamp(newIndex, 0, _views.Count - 1);
        if (index < 0 || index == newIndex) return;
        _views.RemoveAt(index);
        _views.Insert(newIndex, view);
        _services.Columns.SaveOrder(_views.ConvertAll(v => v.Column.Id));
        Relayout();
        ColumnsChanged?.Invoke();
    }

    public void SetWidth(ColumnView view, double width, bool save = true)
    {
        view.SetWidth(DeckLayout.ClampWidth(width, Strip.ActualWidth), save);
        Relayout();
    }

    public void ScrollTo(int index)
    {
        index = Math.Clamp(index, 0, MaxScroll());
        if (index == ScrollIndex) return;
        ScrollIndex = index;
        Relayout();
        SaveView();
    }

    private void SaveView() => _services.Columns.SaveView(WorkspaceId, Current?.Column.Id, Maximized?.Column.Id, ScrollIndex);

    private int MaxScroll() => Cells.MaxScroll();

    private void Relayout()
    {
        if (Strip.ActualWidth <= 0) return;
        var cells = Cells;
        var max = cells.MaxScroll();
        ScrollIndex = Math.Clamp(ScrollIndex, 0, max);
        int? maximized = Maximized is null ? null : _views.IndexOf(Maximized);
        _slots = cells.Compute(ScrollIndex, maximized);
        if (maximized is null) Split.Apply(Layout, _slots, Strip.ActualHeight);
        for (var i = 0; i < _views.Count; i++)
        {
            var (view, slot) = (_views[i], _slots[i]);
            if (slot.Visible)
            {
                Canvas.SetLeft(view, slot.X);
                Canvas.SetTop(view, slot.Y);
                view.Width = slot.Width;
                view.Height = slot.Height;
            }
            else if (view.IsInUse)
            {
                Canvas.SetLeft(view, OutOfSight);
                Canvas.SetTop(view, 0);
                view.Width = view.Column.Width;
                view.Height = Strip.ActualHeight;
            }
            view.Visibility = slot.Visible || view.IsInUse ? Visibility.Visible : Visibility.Hidden;
            SkipWithTab(view, !slot.Visible);
        }

        EmptyPanel.Visibility = _views.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _syncingScroller = true;
        Scroller.Maximum = max;
        Scroller.ViewportSize = Math.Max(1, cells.Units - max);
        Scroller.Value = ScrollIndex;
        // Hidden rather than collapsed, so pages do not resize when it comes and goes.
        Scroller.Visibility = max > 0 && Maximized is null ? Visibility.Visible : Visibility.Hidden;
        _syncingScroller = false;
    }

    /// <summary>What stands outside the window for the assistant must not get the keyboard.</summary>
    internal static void SkipWithTab(DependencyObject place, bool skip)
    {
        if (skip) KeyboardNavigation.SetTabNavigation(place, KeyboardNavigationMode.None);
        else place.ClearValue(KeyboardNavigation.TabNavigationProperty);
    }

    private void OnScrollerChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_syncingScroller) ScrollTo((int)Math.Round(e.NewValue));
    }

    private async void OnAdd(object sender, RoutedEventArgs e) => await ShowAddDialogAsync();

    // ---- Mouse: drag a title to reorder, drag a gap to resize. The lines inside "main" and "grid": DeckView.Split.cs ----

    internal void BeginDrag(ColumnView view, MouseButtonEventArgs e)
    {
        if (Maximized is null) BeginGesture(Gesture.HeaderPressed, view, e);
    }

    private void OnStripMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_gesture != Gesture.None || Maximized is not null || e.OriginalSource != Strip) return;
        var at = e.GetPosition(Strip);
        if (BeginLine(at, e)) return;
        var gap = Cells.ResizeAt(_slots, at.X);
        if (gap >= 0) BeginGesture(Gesture.Resizing, _views[gap], e);
    }

    private void BeginGesture(Gesture gesture, ColumnView view, MouseButtonEventArgs e)
    {
        if (!Strip.CaptureMouse()) return;
        _gesture = gesture;
        _gestureColumn = view;
        _gestureStart = e.GetPosition(Strip);
        _gestureStartWidth = _slots[_views.IndexOf(view)].Width;
        _gestureStartRatio = MainRatio;
        e.Handled = true;
    }

    private void OnStripMouseMove(object sender, MouseEventArgs e)
    {
        var at = e.GetPosition(Strip);
        switch (_gesture)
        {
            case Gesture.None:
                Strip.Cursor = Maximized is null && e.OriginalSource == Strip ? CursorAt(at) : null;
                break;
            case Gesture.HeaderPressed when (at - _gestureStart).Length > DragThreshold:
                _gesture = Gesture.Moving;
                Strip.Cursor = Cursors.SizeAll;
                _autoScroll.Start();
                ShowDropMarker(at);
                break;
            case Gesture.Moving:
                ShowDropMarker(at);
                break;
            case Gesture.Resizing:
                var width = _gestureStartWidth + at.X - _gestureStart.X;
                if (Layout == LayoutKind.Main) SetMainRatio(Cells.RatioFor(width), save: false);
                else SetWidth(_gestureColumn!, width, save: false);
                break;
            case Gesture.MovingLine:
                MoveLine(at);
                break;
        }
    }

    private void ShowDropMarker(Point at)
    {
        var marker = Cells.DropAt(_slots, at.X, at.Y).Marker;
        Canvas.SetLeft(DropMarker, marker.X);
        Canvas.SetTop(DropMarker, marker.Y);
        DropMarker.Width = marker.Width;
        DropMarker.Height = marker.Height;
        DropMarker.Visibility = Visibility.Visible;
    }

    private void AutoScroll()
    {
        var at = Mouse.GetPosition(Strip);
        if (at.X < AutoScrollZone) ScrollTo(ScrollIndex - 1);
        else if (at.X > Strip.ActualWidth - AutoScrollZone) ScrollTo(ScrollIndex + 1);
        else return;
        ShowDropMarker(at);
    }

    private void EndGesture(bool apply)
    {
        var (gesture, view) = (_gesture, _gestureColumn);
        if (gesture == Gesture.None || view is null) return;
        _gesture = Gesture.None; // first: releasing the capture calls this method again
        _gestureColumn = null;
        _autoScroll.Stop();
        DropMarker.Visibility = Visibility.Collapsed;
        Strip.Cursor = null;
        var at = Mouse.GetPosition(Strip);
        Strip.ReleaseMouseCapture();

        if (gesture == Gesture.MovingLine) EndLine(apply);
        else if (gesture == Gesture.Resizing && Layout == LayoutKind.Main) SetMainRatio(apply ? MainRatio : _gestureStartRatio);
        else if (gesture == Gesture.Resizing) SetWidth(view, apply ? view.Column.Width : _gestureStartWidth);
        if (gesture == Gesture.Moving && apply)
        {
            var drop = Cells.DropAt(_slots, at.X, at.Y).Index;
            Move(view, drop > _views.IndexOf(view) ? drop - 1 : drop);
        }
    }
}
