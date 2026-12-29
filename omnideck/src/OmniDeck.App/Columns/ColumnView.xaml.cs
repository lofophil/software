using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using OmniDeck.App.Shell;
using OmniDeck.App.WeChat;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.App.Columns;

/// <summary>One column: a control bar above one web page.</summary>
public partial class ColumnView : UserControl
{
    private const double ZoomStep = 0.1;
    private readonly AppServices _services;
    private readonly DeckView _deck;
    private Task _opening = Task.CompletedTask;
    private Task _closing = Task.CompletedTask;
    private WebView2? _closingWeb;
    private bool _closed;
    private bool _isCurrent;
    private bool _isMaximized;
    private bool _writingZoom;

    public ColumnView(AppServices services, DeckView deck, DeckColumn column, Account account)
    {
        InitializeComponent();
        _services = services;
        _deck = deck;
        Column = column;
        Account = account;
        ShowAccount();
        ShowSound();
        ShowMaximized();
        AddFavoriteButton();
        AddWeChatNote();
        Header.MouseLeftButtonDown += (_, e) => _deck.BeginDrag(this, e);
        // The sound button decides for itself, because its meaning depends on whether the column is current.
        PreviewMouseDown += (_, e) =>
        {
            if (!SoundButton.IsMouseOver) _deck.SetCurrent(this);
        };
    }

    public DeckColumn Column { get; private set; }
    public Account Account { get; private set; }

    /// <summary>The page, or null while it is not open.</summary>
    public WebView2? Web { get; private set; }

    public string DisplayTitle => ColumnNames.Of(Account, Column.HomeUrl);

    /// <summary>The address on screen, or the start address while no page is open.</summary>
    public string CurrentUrl => Web?.CoreWebView2 is { } core && core.Source.StartsWith("http", StringComparison.Ordinal) ? core.Source : Column.HomeUrl;

    public bool IsCurrent
    {
        get => _isCurrent;
        internal set
        {
            _isCurrent = value;
            TitleText.FontWeight = value ? FontWeights.Bold : FontWeights.Normal;
            if (value)
            {
                Accent.SetResourceReference(Shape.FillProperty, "AccentFillColorDefaultBrush");
                Frame.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
            }
            else
            {
                Accent.Fill = Brushes.Transparent;
                Frame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            }
            ShowSound();
        }
    }

    public bool IsMaximized
    {
        get => _isMaximized;
        internal set
        {
            _isMaximized = value;
            ShowMaximized();
        }
    }

    // ---- Page lifetime ----

    /// <summary>Not completed while the browser creates the page. The window has to stay that long, see <see cref="ClosingGuard"/>.</summary>
    internal Task Creating { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Opens the start address. Never throws: a failure is shown inside this column only.
    /// While the account is being cleared nothing happens, because clearing opens all its columns at the end.
    /// </summary>
    /// <param name="first">Shown this once instead of the start address.</param>
    public Task OpenAsync(string? first = null) =>
        _services.IsClearing(Account.Id) ? Task.CompletedTask : _opening = OpenCoreAsync(first);

    private async Task OpenCoreAsync(string? first)
    {
        try
        {
            // The caller's copy can be older than the last clearing, and its profile must not come back.
            Account = _services.Accounts.Find(Account.Id) ?? Account;
            ShowMessage(null);
            var creating = _services.Web.CreateAsync(Account.Profile, view => PageHost.Children.Add(view));
            Creating = creating;
            var web = await creating;
            if (_closed)
            {
                _closingWeb = web;
                await _services.Web.CloseAsync(web);
                return;
            }
            Web = web;
            Connect(web);
            web.ZoomFactor = Column.Zoom;
            ShowSound();
            _arrived = null;
            web.CoreWebView2.Navigate(first ?? Column.HomeUrl);
        }
        catch (Exception e)
        {
            _services.Log.Write("column-open-failed", Column.Id, e);
            PageHost.Children.Clear();
            if (!_closed) ShowMessage(FailurePanel());
        }
    }

    /// <summary>
    /// Closes the page. Waits for a page that is still being created, so that it cannot
    /// recreate a deleted profile afterwards.
    /// </summary>
    /// <param name="forGood">The column goes away; it can never be opened again.</param>
    public async Task ReleaseAsync(bool forGood = false)
    {
        _closed |= forGood;
        await _opening;
        if (Web is { } web)
        {
            Web = null;
            _closingWeb = web;
            _closing = _services.Web.CloseAsync(web);
        }
        await _closing; // also when another caller has started it
        _closingWeb = null;
        ClearPage();
    }

    /// <summary>Closes the page without waiting, because the whole window is gone.</summary>
    internal void WindowClosed()
    {
        _closed = true;
        Web?.Dispose();
        Web = null;
        _closingWeb?.Dispose();
        ClearPage();
    }

    private void ClearPage()
    {
        PageHost.Children.Clear();
        ShowHistory();
    }

    private void Connect(WebView2 web)
    {
        var core = web.CoreWebView2;
        core.HistoryChanged += (_, _) => ShowHistory();
        core.NewWindowRequested += (_, e) => PopupWindow.Handle(_services, this, e);
        core.ContextMenuRequested += OnPageMenu;
        WatchFailures(web);
        WatchFavorites(web);
        web.ZoomFactorChanged += (_, _) => KeepZoom(web);
        web.GotFocus += (_, _) => _deck.SetCurrent(this);
    }

    /// <summary>Replaces the page area with a message, or shows the page again when null.</summary>
    public void ShowMessage(UIElement? message)
    {
        MessageHost.Content = message;
        PageHost.Visibility = message is null ? Visibility.Visible : Visibility.Hidden;
    }

    private UIElement FailurePanel()
    {
        var title = new TextBlock { FontSize = 16, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
        title.SetResourceReference(TextBlock.TextProperty, "Column.OpenFailed");
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(16, 8, 16, 16) };
        hint.SetResourceReference(TextBlock.TextProperty, "Column.OpenFailedHint");
        var reload = new Button { Padding = new Thickness(16, 6, 16, 6), HorizontalAlignment = HorizontalAlignment.Center };
        reload.SetResourceReference(StyleProperty, "AccentButtonStyle");
        reload.SetResourceReference(ContentProperty, "Column.Reload");
        reload.Click += async (_, _) => await OpenAsync();
        return new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, hint, reload } };
    }

    // ---- Control bar ----

    public void GoBack()
    {
        if (Web?.CanGoBack == true) Web.GoBack();
    }

    public void GoForward()
    {
        if (Web?.CanGoForward == true) Web.GoForward();
    }

    /// <summary>Reloads the page, or tries again when it could not be opened.</summary>
    public void Refresh()
    {
        if (_services.IsClearing(Account.Id)) return;
        // Before the first page has arrived there is only an empty one, and reloading that would cancel the first page.
        if (Web?.CoreWebView2 is { Source: "about:blank" } empty) empty.Navigate(Column.HomeUrl);
        else if (Web is { } web) web.Reload();
        else if (_opening.IsCompleted) _ = OpenAsync();
    }

    /// <summary>The platform's own sign-in page. Null for a custom address and where nobody has to sign in.</summary>
    public string? SignInUrl => Platform.BySite(Account.Site) is { HasSignIn: true } platform ? platform.SignInUrl : null;

    /// <summary>Shows the sign-in page in this column. The start address of the column stays the same.</summary>
    public void SignIn()
    {
        if (SignInUrl is { } url) Visit(url);
    }

    /// <summary>Shows another page in this column. "Back" returns, and the start address stays the same.</summary>
    internal void Visit(string url) => _ = VisitAsync(url);

    /// <summary>The same, for callers that need to know when the page exists.</summary>
    internal async Task VisitAsync(string url)
    {
        if (Web is null) await _opening; // a page that is just starting would lose the address
        if (_closed || _services.IsClearing(Account.Id)) return;
        if (Web is { } web)
        {
            _arrived = null;
            web.CoreWebView2.Navigate(url);
        }
        else await OpenAsync(url);
    }

    public void CopyLink() => _services.System.CopyText(CurrentUrl);

    public void OpenExternal() => _services.System.OpenExternal(CurrentUrl);

    /// <param name="steps">+1 or -1 for one step of 10 percent.</param>
    public void ZoomBy(int steps) => SetZoom(Column.Zoom + steps * ZoomStep);

    public void SetZoom(double zoom)
    {
        Save(Column with { Zoom = DeckColumn.ClampZoom(zoom) });
        if (Web is { } web) web.ZoomFactor = Column.Zoom;
    }

    /// <summary>
    /// Ctrl + wheel changes the zoom only until the next page, when the browser goes back to the last value
    /// set by the app. So the new value has to be set by the app too. The control ignores a value it
    /// already shows, hence the detour over a slightly different one.
    /// </summary>
    private void KeepZoom(WebView2 web)
    {
        if (_writingZoom || Math.Abs(web.ZoomFactor - Column.Zoom) < 0.001) return;
        Save(Column with { Zoom = DeckColumn.ClampZoom(web.ZoomFactor) });
        _writingZoom = true;
        try
        {
            web.ZoomFactor = Column.Zoom + 0.01;
            web.ZoomFactor = Column.Zoom;
        }
        finally
        {
            _writingZoom = false;
        }
    }

    public void SetSound(SoundMode sound)
    {
        Save(Column with { Sound = sound });
        ShowSound();
    }

    /// <summary>
    /// The button changes what is heard right now. A silent automatic column becomes the current one,
    /// which turns its sound on; otherwise the column switches between automatic and always muted.
    /// </summary>
    public void ToggleSound()
    {
        var onlySilentBecauseNotCurrent = !(IsCurrent && _deck.PlaysSound) && Column.Sound == SoundMode.Auto;
        if (!onlySilentBecauseNotCurrent) SetSound(DeckColumn.ToggleMute(Column.Sound));
        _deck.SetCurrent(this);
    }

    internal void SetWidth(double width, bool save)
    {
        if (save) Save(Column with { Width = width });
        else Column = Column with { Width = width };
    }

    private void Save(DeckColumn column)
    {
        Column = column;
        _services.Columns.Update(column);
    }

    internal void ShowAccount()
    {
        Tile.Site = Account.Site;
        TitleText.Text = DisplayTitle;
        TitleText.ToolTip = DisplayTitle;
        AutomationProperties.SetName(this, DisplayTitle);
        WriteSteps();
    }

    private void ShowHistory()
    {
        BackButton.IsEnabled = Web?.CanGoBack == true;
        ForwardButton.IsEnabled = Web?.CanGoForward == true;
    }

    private void ShowSound()
    {
        var muted = DeckColumn.IsMuted(Column.Sound, IsCurrent && _deck.PlaysSound);
        if (Web?.CoreWebView2 is { } core) core.IsMuted = muted;
        SetButton(SoundButton, muted ? "Icon.Muted" : "Icon.Sound", muted ? "Column.Unmute" : "Column.Mute");
    }

    private void ShowMaximized() =>
        SetButton(MaximizeButton, IsMaximized ? "Icon.Collapse" : "Icon.Expand", IsMaximized ? "Column.Restore" : "Column.Maximize");

    private static void SetButton(Button button, string icon, string text)
    {
        button.SetResourceReference(ContentProperty, icon);
        button.SetResourceReference(ToolTipProperty, text);
        button.SetResourceReference(AutomationProperties.NameProperty, text);
    }

    private void OnBack(object sender, RoutedEventArgs e) => GoBack();
    private void OnForward(object sender, RoutedEventArgs e) => GoForward();
    private void OnRefresh(object sender, RoutedEventArgs e) => Refresh();
    private void OnSound(object sender, RoutedEventArgs e) => ToggleSound();
    private void OnMaximize(object sender, RoutedEventArgs e) => _deck.ToggleMaximize(this);

    private void OnMore(object sender, RoutedEventArgs e)
    {
        var menu = BuildMenu();
        menu.PlacementTarget = MoreButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    internal ContextMenu BuildMenu()
    {
        var soundOn = Column.Sound == SoundMode.On;
        var sound = MenuEntry("Column.SoundOn", soundOn ? "Icon.Check" : "Icon.Sound", () => SetSound(soundOn ? SoundMode.Auto : SoundMode.On));
        sound.IsChecked = soundOn;
        var menu = new ContextMenu
        {
            Items =
            {
                ZoomEntry(),
                new Separator(),
                MenuEntry("Column.CopyLink", "Icon.Copy", CopyLink),
                MenuEntry("Column.OpenExternal", "Icon.External", OpenExternal),
                new Separator(),
                sound,
                new Separator(),
                MenuEntry("Column.Close", "Icon.Close", () => _deck.Remove(this)),
            },
        };
        if (SignInUrl is not null)
        {
            menu.Items.Insert(0, MenuEntry("Column.SignIn", "Icon.SignIn", SignIn));
            menu.Items.Insert(1, new Separator());
        }
        _deck.RaiseColumnMenuOpening(this, menu);
        return menu;
    }

    private MenuItem ZoomEntry()
    {
        var value = new Button { MinWidth = 52, Padding = new Thickness(4, 3, 4, 3), Content = $"{Column.Zoom:P0}" };
        var smaller = ZoomButton("−", "Column.ZoomOut", () => ZoomBy(-1));
        var larger = ZoomButton("+", "Column.ZoomIn", () => ZoomBy(+1));
        SetNames(value, "Column.ZoomReset");
        value.Click += (_, _) => Change(() => SetZoom(1));

        var label = new TextBlock { Width = 110, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.TextProperty, "Column.Zoom");
        var entry = new MenuItem
        {
            Icon = Icon("Icon.Zoom"),
            StaysOpenOnClick = true,
            Header = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, smaller, value, larger } },
        };
        entry.SetResourceReference(AutomationProperties.NameProperty, "Column.Zoom");
        return entry;

        Button ZoomButton(string text, string name, Action action)
        {
            var button = new Button { MinWidth = 30, Padding = new Thickness(4, 3, 4, 3), Content = text };
            SetNames(button, name);
            button.Click += (_, _) => Change(action);
            return button;
        }

        void Change(Action action)
        {
            action();
            value.Content = $"{Column.Zoom:P0}";
        }

        static void SetNames(Button button, string key)
        {
            button.SetResourceReference(ToolTipProperty, key);
            button.SetResourceReference(AutomationProperties.NameProperty, key);
        }
    }

    internal static MenuItem MenuEntry(string textKey, string iconKey, Action action)
    {
        var item = new MenuItem { Icon = Icon(iconKey) };
        item.SetResourceReference(HeaderedItemsControl.HeaderProperty, textKey);
        item.Click += (_, _) => action();
        return item;
    }

    private static ContentPresenter Icon(string key)
    {
        var icon = new ContentPresenter();
        icon.SetResourceReference(ContentPresenter.ContentProperty, key);
        return icon;
    }

    internal void ShowInDeck() => _deck.Show(this);

    /// <summary>For a link the page wants to open in a window. The browser's event has to end before another page is opened.</summary>
    internal void OpenBeside(Uri link) => Dispatcher.InvokeAsync(() => _deck.OpenLinkAsync(this, link));

    // ---- Right-click menu of the page ----

    private void OnPageMenu(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var target = e.ContextMenuTarget;
        if (target.HasLinkUri && UrlRule.TryParse(target.LinkUri, out var link))
        {
            var environment = Web!.CoreWebView2.Environment;
            var open = environment.CreateContextMenuItem(Texts.Get("Page.OpenInNewColumn"), null, CoreWebView2ContextMenuItemKind.Command);
            // Leave the browser's event before opening another page.
            open.CustomItemSelected += (_, _) => Dispatcher.InvokeAsync(() => _deck.OpenLinkAsync(this, link));
            e.MenuItems.Insert(0, open);
            e.MenuItems.Insert(1, environment.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
        }
        _deck.RaisePageMenuOpening(this, e);
    }
}
