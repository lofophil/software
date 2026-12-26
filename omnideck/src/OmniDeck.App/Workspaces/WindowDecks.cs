using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Columns;
using OmniDeck.App.Layouts;
using OmniDeck.App.Shell;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.App.Workspaces
{
    /// <summary>
    /// The workspaces of one window: one is shown, those shown earlier stay open in the background.
    /// Also fills the places the main window keeps free for the rail, the layout buttons and notices.
    /// </summary>
    internal sealed class WindowDecks
    {
        private readonly AppServices _services;
        private readonly WorkspaceManager _manager;
        private readonly Grid _stage = new();
        private readonly List<DeckView> _decks = [];
        private readonly LayoutBar _layouts = new();
        private readonly WorkspaceRail _rail;
        private readonly OfflineBar _offline;
        private bool _started;

        public WindowDecks(MainWindow window, AppServices services, long workspaceId)
        {
            Window = window;
            _services = services;
            _manager = WorkspaceManager.Of(services);
            _rail = new WorkspaceRail(_manager, this);
            _offline = new OfflineBar(services.Network());

            window.DeckHost.Content = _stage;
            window.TitleTools.Children.Insert(0, _layouts);
            window.RailTop.Children.Clear();
            window.RailTop.Children.Add(_rail);
            window.NoticeHost.Children.Add(_offline);
            window.SizeChanged += (_, _) => FitRail();
            window.RailBottom.SizeChanged += (_, _) => FitRail();

            window.Activated += (_, _) => OnActivated();
            window.StateChanged += (_, _) => UpdateBackground();
            window.IsVisibleChanged += (_, _) => UpdateBackground();
            window.Closed += (_, _) => OnClosed();

            Current = NewDeck(workspaceId);
            _manager.Add(this);
            ShowCurrent();
        }

        public MainWindow Window { get; }

        /// <summary>The workspace on screen.</summary>
        public DeckView Current { get; private set; }

        /// <summary>Every open workspace of this window.</summary>
        public IReadOnlyList<DeckView> All => _decks;

        /// <summary>Set by the manager right after the window was made.</summary>
        public WindowPlacer? Placer { get; set; }

        /// <summary>Row in the table of windows to open at the next start.</summary>
        public long? SavedId { get; set; }

        /// <summary>Opens the pages of the workspace on screen. Until then a switch opens nothing.</summary>
        public Task LoadAsync()
        {
            _started = true;
            return Current.EnsureLoadedAsync();
        }

        /// <summary>Shows a workspace here. The previous one stays open in the background and is paused later.</summary>
        internal Task ShowAsync(long workspaceId)
        {
            if (Current.WorkspaceId != workspaceId)
            {
                Current = _decks.Find(d => d.WorkspaceId == workspaceId) ?? NewDeck(workspaceId);
                ShowCurrent();
                _manager.Use(Current);
                _manager.SaveWindow(this);
                _manager.RaiseChanged();
            }
            return _started ? Current.EnsureLoadedAsync() : Task.CompletedTask;
        }

        private DeckView NewDeck(long workspaceId)
        {
            // Another window may still have it open in the background. Moving it does not reload its pages.
            if (_manager.TakeFromBackground(workspaceId) is { } moved)
            {
                _decks.Add(moved);
                _stage.Children.Add(moved);
                return moved;
            }
            var deck = new DeckView(_services, workspaceId) { IsActive = false, Visibility = Visibility.Hidden };
            deck.ColumnMenuOpening += (column, menu) => menu.Items.Insert(IndexAfterSound(menu), column.KeepAliveEntry());
            deck.Used += _manager.Use;
            deck.UseChanged += _manager.OnUseChanged;
            deck.ColumnsChanged += _manager.RaiseColumnsChanged;
            _decks.Add(deck);
            _stage.Children.Add(deck);
            _manager.RaiseDeckCreated(deck);
            return deck;
        }

        /// <summary>Makes a workspace that was not shown yet, with its columns but without opening a page.</summary>
        internal DeckView Prepare(long workspaceId)
        {
            var deck = NewDeck(workspaceId);
            UpdateBackground();
            deck.Restore();
            _stage.UpdateLayout(); // a page needs a place before it can start
            return deck;
        }

        /// <summary>The mockup puts "do not pause" right below the sound entry.</summary>
        private static int IndexAfterSound(ContextMenu menu)
        {
            for (var i = menu.Items.Count - 1; i >= 0; i--)
                if (menu.Items[i] is Separator) return i;
            return menu.Items.Count;
        }

        /// <summary>Gives a background workspace to another window.</summary>
        internal DeckView? Detach(long workspaceId)
        {
            if (_decks.Find(d => d.WorkspaceId == workspaceId && d != Current) is not { } deck) return null;
            _decks.Remove(deck);
            _stage.Children.Remove(deck);
            return deck;
        }

        /// <summary>Closes a background workspace for good. Pages that are still starting are waited for.</summary>
        internal async Task RetireAsync(long workspaceId)
        {
            if (_decks.Find(d => d.WorkspaceId == workspaceId && d != Current) is not { } deck) return;
            _decks.Remove(deck);
            deck.StopBackgroundWork();
            await Task.WhenAll(deck.Views.ToList().Select(v => v.ReleaseAsync(forGood: true)));
            deck.CloseAll();
            _stage.Children.Remove(deck);
        }

        private void ShowCurrent()
        {
            _layouts.Deck = Current;
            UpdateBackground();
            UpdateTitle();
            // A page needs a place on screen before it can start.
            if (_started) _stage.UpdateLayout();
        }

        internal void UpdateTitle() => Window.Title = $"{_services.Columns.Workspace(Current.WorkspaceId)?.Name} — OmniDeck";

        internal void UpdateBackground()
        {
            var windowHidden = !Window.IsVisible || Window.WindowState == WindowState.Minimized;
            foreach (var deck in _decks)
            {
                // While the assistant reads a page of a workspace in the background, the workspace stands outside the window.
                var outside = deck != Current && deck.IsInUse;
                deck.Margin = outside ? new Thickness(DeckView.OutOfSight, 0, -DeckView.OutOfSight, 0) : default;
                DeckView.SkipWithTab(deck, outside);
                deck.Visibility = deck == Current || outside ? Visibility.Visible : Visibility.Hidden;
                deck.SetBackground(deck != Current || windowHidden);
            }
        }

        private void FitRail() => _rail.MaxHeight = Math.Max(80,
            ((FrameworkElement)Window.RailTop.Parent).ActualHeight - Window.RailBottom.ActualHeight
            - Window.RailBottom.Margin.Top - Window.RailBottom.Margin.Bottom - Window.RailTop.Margin.Top - Window.RailTop.Margin.Bottom);

        private void OnActivated()
        {
            _manager.WindowActivated(this);
            // With the mouse, the click decides: pressing the sound button of a silent column must turn
            // its sound on, which would fail if the click on the window had already done so.
            if (GetAsyncKeyState(LeftButton) >= 0) _manager.Use(Current);
        }

        private void OnClosed()
        {
            _offline.Detach();
            _layouts.Deck = null;
            foreach (var deck in _decks)
            {
                deck.StopBackgroundWork();
                deck.CloseAll();
            }
            _manager.Remove(this);
        }

        private const int LeftButton = 0x01;

        /// <summary>Negative while the button is down.</summary>
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);
    }
}

namespace OmniDeck.App.Shell
{
    public partial class MainWindow
    {
        internal WindowDecks Decks { get; private set; } = null!;
    }
}
