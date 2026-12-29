using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.WeChat;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.WeChat;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.App.WeChat
{
    /// <summary>
    /// The place for the WeChat program at the right side of a main window. It does not scroll with the columns. WeChat itself stays a
    /// program of its own that lies over this place, see <see cref="DockedWindow"/>; OmniDeck never starts it, reads it or types into it.
    /// Only one window of OmniDeck has WeChat at a time.
    /// </summary>
    public sealed class WeChatDock
    {
        private const string ShownKey = "wechat.shown", WidthKey = "wechat.width";
        private const double KeyboardStep = 20;
        private const double Rail = 72;
        private static readonly ConditionalWeakTable<AppServices, Shared> All = [];

        /// <summary>How often a WeChat window is looked for while there is none. Changed by tests.</summary>
        internal static TimeSpan SearchEvery { get; set; } = TimeSpan.FromSeconds(1);

        private sealed class Shared
        {
            public WeChatDock? Owner;
            public bool HasStarted;
        }

        /// <summary>What the place shows while WeChat is not in it.</summary>
        private enum Reason { NotFound, Closed, MainClosed, Hidden, Minimized, Hung, Several, Recovered, NotAllowed, NoRoom }

        private readonly MainWindow _window;
        private readonly AppServices _services;
        private readonly Shared _shared;
        private readonly OldPlace _old;
        private readonly DockPanel _frame = new() { Visibility = Visibility.Collapsed };
        private readonly Thumb _grip = new();
        private readonly Button _button;
        private readonly DispatcherTimer _search = new();
        private readonly DockWidth _width;
        private readonly (double Width, double Height) _smallest;
        private DockedWindow? _docked;
        private WeChatWindow? _last;
        private Reason _reason;
        private bool _isOpen;
        private bool _isDragging;
        private long _draggedAt = long.MinValue / 2;
        private double _dragWidth, _dragX, _dragBefore;
        private int _border = 8;
        private double _smallestHeight;
        private bool _isFitting;

        public WeChatDock(MainWindow window, AppServices services)
        {
            (_window, _services) = (window, services);
            _shared = All.GetValue(services, _ => new Shared());
            _old = new OldPlace(services.Db);
            _width = new DockWidth(SavedWidth ?? DockWidth.AtFirst);
            _smallest = (window.MinWidth, window.MinHeight);

            _grip.SetResourceReference(FrameworkElement.StyleProperty, "PanelGrip");
            _grip.SetResourceReference(AutomationProperties.NameProperty, "WeChat.Resize");
            _grip.SetResourceReference(FrameworkElement.ToolTipProperty, "WeChat.Resize");
            _grip.DragStarted += (_, _) =>
            {
                BeginDrag();
                // The mouse may have moved on since the button went down. The edge must stay under it.
                _dragX = MessageX;
            };
            _grip.DragDelta += (_, _) => DragTo(_dragWidth + _dragX - MouseX);
            _grip.DragCompleted += (_, e) =>
            {
                if (!e.Canceled) DragTo(_dragWidth + _dragX - MessageX); // the last bit before the button went up may not have been reported
                EndDrag(e.Canceled);
            };
            _grip.KeyDown += OnGripKey;
            DockPanel.SetDock(_grip, Dock.Left);
            _frame.Children.Add(_grip);
            _frame.Children.Add(Panel);
            Grid.SetRow(_frame, 1);
            Grid.SetColumn(_frame, 2);
            window.Root.Children.Add(_frame);

            Panel.CollapseButton.Click += (_, _) => Collapse();
            Panel.UndockButton.Click += async (_, _) => await UndockAsync();
            Panel.DockButton.Click += (_, _) => DockAgain();
            Panel.ToFrontButton.Click += (_, _) => BringToFront();
            Panel.Chosen += Attach;
            Panel.ShowRequested += chosen => OtherWindow.Present(chosen.Handle);
            Panel.Area.SizeChanged += (_, _) => _docked?.Fit();
            Tools = new WeChatTools(window, services, Panel);

            _button = TitleButton();
            _button.Click += (_, _) => Toggle();
            window.TitleTools.Children.Add(_button);

            _search.Interval = SearchEvery;
            _search.Tick += (_, _) => Search();
            window.Root.SizeChanged += (_, _) => ApplyWidth();
            // Later, because the window can still be on its way to another size.
            window.SizeChanged += (_, _) => window.Dispatcher.InvokeAsync(CheckRoomAsync, DispatcherPriority.Background);
            window.DeckHost.SizeChanged += (_, _) => ApplyWidth(); // also when a side panel was opened
            window.IsVisibleChanged += async (_, _) => await OnWindowVisible();
            window.Loaded += async (_, _) => await StartAsync();
            window.Closed += (_, _) => End();
            var preferences = Preferences.Of(services);
            preferences.LanguageChanged += Panel.Refresh;
            window.Closed += (_, _) => preferences.LanguageChanged -= Panel.Refresh;
        }

        public WeChatPanel Panel { get; } = new();
        internal WeChatTools Tools { get; }
        internal Thumb Grip => _grip;
        internal Button TitleBarButton => _button;
        internal DockedWindow? Docked => _docked;

        /// <summary>The place can be seen, with or without WeChat.</summary>
        public bool IsOpen => _isOpen;

        /// <summary>WeChat lies over the place.</summary>
        public bool IsDocked => _isOpen && _docked is { State: DockedState.Shown };

        /// <summary>The place in which WeChat can be seen now, in any window of OmniDeck. Null when it is docked nowhere.</summary>
        internal static WeChatDock? DockedNow(AppServices services) => All.TryGetValue(services, out var shared) && shared.Owner is { IsDocked: true } dock ? dock : null;

        /// <summary>The keywords of a search are on the clipboard. The user pastes them; OmniDeck only says so.</summary>
        internal void OfferSearch() => Panel.OfferSearch();

        private void BringToFront()
        {
            if (_docked is null || _last is not { } window) return;
            _docked.BringBack();
            OtherWindow.Activate(window.Handle);
        }

        // ---- Opening and closing ----

        /// <summary>The button in the title bar.</summary>
        public void Toggle()
        {
            if (_isOpen) Collapse();
            else Open();
        }

        /// <summary>Shows the place and docks WeChat, or explains what to do when it is not running.</summary>
        public void Open()
        {
            if (_isOpen)
            {
                if (_docked is not { State: DockedState.Shown }) DockAgain();
                return;
            }
            ShowPlace();
            _services.Db.SetSetting(ShownKey, "1");
            if (_docked is { } waiting) waiting.IsPaused = false;
            else Search(isAsked: true);
            ShowState();
        }

        private void ShowPlace()
        {
            if (_shared.Owner is { } other && other != this) other.HandOver();
            _shared.Owner = this;
            _isOpen = true;
            _frame.Visibility = Visibility.Visible;
            ((FrameworkElement)_window.DeckHost.Parent).ClipToBounds = true;
            ApplyWidth();
            _frame.UpdateLayout();
            MarkButton();
        }

        private void HidePlace()
        {
            _isOpen = false;
            _search.Stop();
            _frame.Visibility = Visibility.Collapsed;
            ((FrameworkElement)_window.DeckHost.Parent).ClipToBounds = false;
            (_window.MinWidth, _window.MinHeight) = _smallest;
            MarkButton();
        }

        /// <summary>Puts the place and WeChat away. WeChat is minimised and comes back together with the place.</summary>
        public void Collapse()
        {
            if (!_isOpen) return;
            HidePlace();
            _services.Db.SetSetting(ShownKey, "");
            if (_docked is { } docked) docked.IsPaused = true;
        }

        /// <summary>Closes the place. WeChat goes back to where it was before.</summary>
        public async Task UndockAsync()
        {
            HidePlace();
            _services.Db.SetSetting(ShownKey, "");
            await ReleaseAsync();
        }

        /// <summary>Another window of OmniDeck gets WeChat.</summary>
        private void HandOver()
        {
            HidePlace();
            LetGo();
            _old.GiveBackNow();
        }

        private void DockAgain()
        {
            _reason = Reason.NotFound;
            if (_docked is { State: DockedState.Minimized or DockedState.Shown or DockedState.Hung } docked) docked.BringBack();
            else Search(isAsked: true);
            ShowState();
        }

        /// <summary>Only for the first window after the start: puts right what an interrupted run has left, or opens the place again.</summary>
        private async Task StartAsync()
        {
            if (_shared.HasStarted) return;
            _shared.HasStarted = true;
            var wasShown = _services.Db.GetSetting(ShownKey) == "1";
            if (await _old.RecoverAsync())
            {
                _services.Log.Write("wechat-recovered");
                ShowPlace();
                _services.Db.SetSetting(ShownKey, "1");
                _reason = Reason.Recovered;
                ShowState();
            }
            else if (wasShown) Open();
        }

        /// <summary>While only the icon in the notification area is left, WeChat is free again.</summary>
        private async Task OnWindowVisible()
        {
            if (!_window.IsLoaded) return;
            if (!_window.IsVisible) await ReleaseAsync();
            else if (_isOpen && _docked is null)
            {
                Search();
                ShowState();
            }
        }

        private void End()
        {
            Panel.Stop();
            _search.Stop();
            LetGo();
            _old.GiveBackNow();
            if (_shared.Owner == this) _shared.Owner = null;
        }

        // ---- WeChat ----

        /// <summary>The program whose main window was docked is still running, with or without that window.</summary>
        private bool LastRuns => _last is { } last && WeChatFinder.StartOf(last.ProcessId) == last.Started;

        /// <param name="isAsked">The user wants to dock now. Otherwise this only waits for the window.</param>
        private void Search(bool isAsked = false)
        {
            // As long as the same WeChat runs, its hidden main window is the one to wait for. All other windows it has, for example a chat
            // in a window of its own, look the same from outside, and none of them may take its place.
            if (_docked is not null && (_docked.State != DockedState.Hidden || LastRuns)) return;
            var windows = WeChatFinder.Find();
            if (_docked is not null)
            {
                if (windows.Count == 0) return;
                LetGo(); // WeChat was started again
                _old.GiveBackNow();
            }
            if (windows.FirstOrDefault(w => w.Handle == _last?.Handle && w.ProcessId == _last.ProcessId) is { } known) Attach(known);
            else if (LastRuns)
            {
                // The main window may come back as another one. Only the user can tell which one it is.
                if (windows.Count > 0 && (isAsked || _reason == Reason.Several)) ShowChoices(windows);
                else if (_reason is not (Reason.Recovered or Reason.NotAllowed or Reason.NoRoom)) _reason = OtherWindow.Exists(_last!.Handle) ? Reason.Hidden : Reason.MainClosed;
            }
            else if (windows.Count == 1) Attach(windows[0]);
            else if (windows.Count > 1) ShowChoices(windows);
            else if (_reason is Reason.Several or Reason.MainClosed or Reason.Hidden) _reason = _last is null ? Reason.NotFound : Reason.Closed;
            ShowState();
        }

        private void Attach(WeChatWindow window)
        {
            _search.Stop();
            LetGo();
            _reason = Reason.NotFound;
            _last = window;
            _old.Remember(window);
            _width.ForgetMinimum();
            _smallestHeight = 0;
            var docked = new DockedWindow(_window, window, Place);
            docked.WidthFound += OnWidth;
            docked.TooHigh += OnTooHigh;
            docked.BorderFound += OnBorder;
            docked.StateChanged += OnState;
            docked.CameBack += OnCameBack;
            docked.Refused += OnRefused;
            _docked = docked;
            docked.Start();
            ShowState();
        }

        private void LetGo()
        {
            _docked?.Dispose();
            _docked = null;
        }

        private Task ReleaseAsync()
        {
            LetGo();
            return _old.GiveBackAsync();
        }

        private async void OnState()
        {
            if (_docked is { State: DockedState.Gone })
            {
                _reason = LastRuns ? Reason.MainClosed : Reason.Closed;
                await ReleaseAsync();
            }
            ShowState();
        }

        /// <summary>WeChat was opened from the taskbar or by a message. OmniDeck comes along.</summary>
        private void OnCameBack()
        {
            if (!_window.IsVisible) return; // then WeChat is free anyway
            if (_window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(_window);
            if (!_isOpen) Open();
        }

        private async void OnRefused()
        {
            _services.Log.Write("wechat-not-allowed");
            _reason = Reason.NotAllowed;
            await ReleaseAsync();
            ShowState();
        }

        // ---- Place and width ----

        /// <summary>The free place on the screen, in pixels.</summary>
        private PixelRect? Place()
        {
            var place = (FrameworkElement)Panel.Area.Child;
            if (!_isOpen || !place.IsVisible || PresentationSource.FromVisual(place) is null) return null;
            var (a, b) = (place.PointToScreen(new Point()), place.PointToScreen(new Point(place.ActualWidth, place.ActualHeight)));
            var (x, y) = ((int)Math.Round(a.X), (int)Math.Round(a.Y));
            return new PixelRect(x, y, (int)Math.Round(b.X) - x, (int)Math.Round(b.Y) - y);
        }

        /// <summary>The usable part of the screen on which most of the window is, in pixels.</summary>
        private PixelRect? Screen
        {
            get
            {
                var own = OtherWindow.Bounds(new WindowInteropHelper(_window).Handle);
                return WindowPlacer.Screens().MaxBy(s => s.Work.Intersect(own).Area)?.Work;
            }
        }

        private double Scale =>VisualTreeHelper.GetDpi(_window).DpiScaleX;
        private double Gap => _border / Scale;

        /// <summary>For the columns and WeChat together.</summary>
        private double Room => Math.Max(0, Inside - Rail - _grip.Width - Gap);

        /// <summary>What the window has. A grid whose contents do not fit says that it is wider than that.</summary>
        private double Inside => LayoutInformation.GetLayoutSlot(_window.Root).Width - _window.Root.Margin.Left - _window.Root.Margin.Right;

        /// <summary>Taken by a side panel at the left.</summary>
        private double PanelRoom => _window.Docks.Any(d => d.IsOpen && !d.IsDetached) ? SideDock.LeastRoom : 0;

        private void ApplyWidth()
        {
            if (!_isOpen || _isFitting || _window.Root.ActualWidth <= 0) return;
            _isFitting = true;
            try
            {
                // WeChat can be pulled by its invisible border. The grip stands beside it, or it could not be reached.
                _grip.Margin = new Thickness(0, 0, Gap, 0);
                Panel.Width = _width.In(Room, PanelRoom);
                if (_docked is not null)
                {
                    // Never more than the screen has, or the window would stand out of it.
                    var (most, highest) = Screen is { } work ? (work.Width / Scale, work.Height / Scale) : (double.PositiveInfinity, double.PositiveInfinity);
                    _window.MinWidth = Math.Max(_smallest.Width, Math.Min(most, Rail + _grip.Width + Gap + _width.Least + DockWidth.LeastForColumns));
                    _window.MinHeight = Math.Max(_smallest.Height, Math.Min(highest, _smallestHeight));
                }
                _window.Root.UpdateLayout();
            }
            finally
            {
                _isFitting = false;
            }
            _docked?.Fit();
        }

        private async void OnWidth(int pixels, WidthCause cause)
        {
            var width = pixels / Scale;
            switch (cause)
            {
                case WidthCause.User:
                    _width.ForgetMinimum();
                    ShowLimit(_width.Choose(width, Room, PanelRoom));
                    ApplyWidth();
                    SaveWidth();
                    return;
                case WidthCause.Refused:
                    _width.Refused(width);
                    var isByUser = _isDragging || Environment.TickCount64 - _draggedAt < 1500;
                    if (isByUser) ShowLimit(WidthLimit.Narrowest);
                    MakeRoom();
                    ApplyWidth();
                    if (isByUser) SaveWidth();
                    break;
                default:
                    _width.Follow(width);
                    MakeRoom();
                    ApplyWidth();
                    break;
            }
            await CheckRoomAsync();
        }

        /// <summary>WeChat must never stand out of the window. Rather it is not docked.</summary>
        private async Task CheckRoomAsync()
        {
            if (!_isOpen || _docked is null || _window.WindowState == WindowState.Minimized || _width.Least <= Room) return;
            _services.Log.Write("wechat-no-room");
            _reason = Reason.NoRoom;
            await ReleaseAsync();
            ShowState();
        }

        /// <summary>WeChat needs so much that hardly anything is left for the columns. The window becomes wider if its screen allows it.</summary>
        private void MakeRoom()
        {
            var missing = _width.Missing(Room, PanelRoom);
            if (missing <= 0 || _window.WindowState != WindowState.Normal) return;
            var own = OtherWindow.Bounds(new WindowInteropHelper(_window).Handle);
            if (Screen is not { } work) return;
            var width = Math.Min(own.Width + (int)Math.Ceiling(missing * Scale), Math.Max(own.Width, work.Width));
            if (width == own.Width) return;
            _window.Left = Math.Max(work.X, Math.Min(own.X, work.Right - width)) / Scale;
            _window.Width = width / Scale;
            _window.UpdateLayout();
        }

        /// <summary>WeChat does not get lower than this. The window must not either.</summary>
        private void OnTooHigh(int pixels)
        {
            var above = Panel.Area.Child.TranslatePoint(new Point(), _window.Root).Y;
            _smallestHeight = above + pixels / Scale;
            if (_window.WindowState == WindowState.Normal && _window.ActualHeight < _smallestHeight) _window.Height = _smallestHeight;
            ApplyWidth();
        }

        private void OnBorder(int pixels)
        {
            _border = Math.Max(1, pixels);
            ApplyWidth();
        }

        private double MouseX => Mouse.GetPosition(_window.Root).X;
        private double MessageX => _window.Root.PointFromScreen(OtherWindow.MouseOfLastMessage).X;

        internal void BeginDrag()
        {
            _isDragging = true;
            _width.ForgetMinimum();
            (_dragWidth, _dragX, _dragBefore) = (Panel.Width, MouseX, _width.Target);
        }

        internal void DragTo(double width)
        {
            ShowLimit(_width.Choose(width, Room, PanelRoom));
            ApplyWidth();
        }

        internal void EndDrag(bool isCanceled = false)
        {
            (_isDragging, _draggedAt) = (false, Environment.TickCount64);
            if (isCanceled) DragTo(_dragBefore);
            else SaveWidth();
        }

        /// <summary>The place is at the right side, so the left key makes it wider.</summary>
        private void OnGripKey(object sender, KeyEventArgs e)
        {
            if (e.Key is not (Key.Left or Key.Right)) return;
            e.Handled = true;
            BeginDrag();
            DragTo(Panel.Width + (e.Key == Key.Left ? KeyboardStep : -KeyboardStep));
            EndDrag();
        }

        private void ShowLimit(WidthLimit limit)
        {
            if (limit == WidthLimit.Narrowest) Panel.ShowHint(() => Texts.Get("WeChat.Narrowest"));
            else if (limit == WidthLimit.Widest) Panel.ShowHint(() => Texts.Get("WeChat.Widest"));
        }

        /// <summary>Null when nothing usable is saved.</summary>
        private double? SavedWidth =>
            double.TryParse(_services.Db.GetSetting(WidthKey), NumberStyles.Float, CultureInfo.InvariantCulture, out var saved)
            && double.IsFinite(saved) && saved >= DockWidth.Narrowest ? saved : null;

        private void SaveWidth() => _services.Db.SetSetting(WidthKey, Panel.Width.ToString("0.#", CultureInfo.InvariantCulture));

        // ---- Showing ----

        private void ShowState()
        {
            if (!_isOpen) return;
            var reason = _docked?.State switch
            {
                DockedState.Hidden => Reason.Hidden,
                DockedState.Minimized => Reason.Minimized,
                DockedState.Hung => Reason.Hung,
                _ => _reason,
            };
            // After these the user decides when to go on. Otherwise WeChat is docked as soon as it appears.
            var isWaiting = _window.IsVisible && (_docked is null ? reason is not (Reason.Recovered or Reason.NotAllowed or Reason.NoRoom) : reason == Reason.Hidden);
            if (isWaiting) _search.Start();
            else _search.Stop();

            if (_docked is { State: DockedState.Shown })
            {
                Panel.ShowMessage(() => Texts.Get("WeChat.IsHere"), () => Texts.Get("WeChat.IsHere.Text"), canDock: true);
                return;
            }
            if (reason != Reason.Several)
                Panel.ShowMessage(() => Texts.Get($"WeChat.{reason}"), () => Texts.Get($"WeChat.{reason}.Text"), canDock: reason != Reason.Hung);
        }

        private void ShowChoices(IReadOnlyList<WeChatWindow> windows)
        {
            if (_reason == Reason.Several && Panel.Choices.ItemsSource is IReadOnlyList<WeChatChoice> shown && shown.Select(c => c.Window).SequenceEqual(windows)) return;
            _reason = Reason.Several;
            var count = windows.Count;
            if (count == 1) Panel.ShowMessage(() => Texts.Get("WeChat.One"), () => Texts.Get("WeChat.One.Text"), canDock: false);
            else Panel.ShowMessage(() => Texts.Format("WeChat.Several", count), () => Texts.Get("WeChat.Several.Text"), canDock: false);
            Panel.ShowChoices([.. windows.Select((w, i) =>
            {
                var size = OtherWindow.IsMinimized(w.Handle) ? OtherWindow.PlaceOf(w.Handle, 0, 0).Normal : OtherWindow.Bounds(w.Handle);
                return new WeChatChoice(w, Texts.Format("WeChat.Choice", i + 1, size.Width, size.Height, $"{w.Started:HH:mm}"));
            })]);
        }

        private void MarkButton()
        {
            if (_isOpen)
            {
                _button.SetResourceReference(Control.BackgroundProperty, "SubtleFillColorSecondaryBrush");
                _button.SetResourceReference(Control.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            }
            else
            {
                _button.Background = Brushes.Transparent;
                _button.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
            }
            var key = _isOpen ? "WeChat.Collapse" : "WeChat.Open";
            _button.SetResourceReference(FrameworkElement.ToolTipProperty, key);
            _button.SetResourceReference(AutomationProperties.NameProperty, key);
        }

        private Button TitleButton()
        {
            var icon = new ContentPresenter { Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(ContentPresenter.ContentProperty, "Icon.WeChatDock");
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(TextBlock.TextProperty, "WeChat.Short");
            var button = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 0), Children = { icon, text } } };
            button.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
            button.Width = double.NaN;
            button.Loaded += (_, _) => MarkButton();
            return button;
        }
    }
}

namespace OmniDeck.App.Shell
{
    public partial class MainWindow
    {
        internal WeChatDock WeChat { get; private set; } = null!;

        /// <summary>
        /// Where the columns end, in pixels from the left edge of the window. A web page is a system window of its own, which WPF does
        /// not cut off, so the page itself must not go farther. Without an open place for WeChat the edge of the window cuts it off.
        /// </summary>
        internal double PagesEnd => WeChat is { IsOpen: true }
            ? DeckHost.TransformToAncestor(this).Transform(new Point(DeckHost.ActualWidth, 0)).X * VisualTreeHelper.GetDpi(this).DpiScaleX
            : double.PositiveInfinity;
    }
}
