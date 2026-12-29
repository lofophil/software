using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using OmniDeck.Core.Data;

namespace OmniDeck.App.Shell;

/// <summary>
/// A button in the side rail and the panel it opens between the rail and the columns. The panel has a place of its own,
/// because a web page would cover anything drawn over it. One panel is open there at a time. Its right edge can be dragged,
/// and it can be taken out into a window of its own.
/// </summary>
public abstract class SideDock
{
    private const double NarrowestPanel = 300;
    private const double RoomForColumns = 336;
    private const double KeyboardStep = 20;

    /// <summary>Taken from the columns by an open panel, with its grip.</summary>
    internal const double LeastRoom = NarrowestPanel + 8;

    private readonly MainWindow _window;
    private readonly string _title;
    private readonly Button _button;
    private readonly DockPanel _place;
    private readonly Grid _frame = new() { Visibility = Visibility.Collapsed }; // the panel and the button that takes it out
    private readonly Button _outButton = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
    private readonly Thumb _grip = new() { Visibility = Visibility.Collapsed };
    private double _width; // what the user wants; a small window gives less
    private double _widthBefore;
    private PanelWindow? _own;
    private Size? _ownSize;
    private bool _prefersOwn; // until the program ends

    /// <param name="width">As long as the user has not chosen another one.</param>
    /// <param name="icon">Key of the icon.</param>
    /// <param name="title">Key of the text below it.</param>
    protected SideDock(MainWindow window, FrameworkElement panel, double width, string icon, string title)
    {
        (_window, _title) = (window, title);
        _width = SavedWidth ?? width;
        _place = (DockPanel)window.DeckHost.Parent;

        // Left of the close button that every panel has at its top right.
        _outButton.Margin = new Thickness(0, 18, 48, 0);
        _outButton.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
        _outButton.Click += (_, _) => Move(!IsDetached);
        Panel.SetZIndex(_outButton, 1);
        _frame.Children.Add(_outButton);
        _frame.Children.Add(panel);
        NameOutButton();

        _grip.SetResourceReference(FrameworkElement.StyleProperty, "PanelGrip");
        _grip.SetResourceReference(AutomationProperties.NameProperty, "Panel.Resize");
        _grip.SetResourceReference(FrameworkElement.ToolTipProperty, "Panel.Resize");
        _grip.DragStarted += (_, _) => _widthBefore = _width;
        _grip.DragDelta += (_, e) => Resize(_frame.Width + e.HorizontalChange);
        _grip.DragCompleted += (_, e) =>
        {
            if (e.Canceled) Resize(_widthBefore);
            else SaveWidth();
        };
        _grip.KeyDown += OnGripKey;

        DockPanel.SetDock(_frame, Dock.Left);
        DockPanel.SetDock(_grip, Dock.Left);
        _place.Children.Insert(0, _frame);
        _place.Children.Insert(1, _grip);
        _place.SizeChanged += (_, _) => FitPanel();

        _button = RailButton(icon, title);
        _button.Click += (_, _) =>
        {
            if (IsDetached) Show(); // it may be behind another window
            else Toggle();
        };
        window.RailBottom.Children.Insert(window.RailBottom.Children.IndexOf(window.SettingsButton), _button);
        window.Docks.Add(this);
    }

    /// <summary>In the main window or in its own.</summary>
    public bool IsOpen => IsDetached || _frame.Visibility == Visibility.Visible;

    /// <summary>Open in a window of its own.</summary>
    public bool IsDetached => _own is not null;

    internal PanelWindow? OwnWindow => _own;
    internal Thumb Grip => _grip;
    internal Button OutButton => _outButton;

    public void Toggle() => Show(!IsOpen);

    /// <summary>Opens the panel where it was open last, or closes it. One that is already open in its own window comes forward.</summary>
    public void Show(bool open = true)
    {
        if (open && (IsDetached || _prefersOwn)) ShowOwn();
        else if (open) ShowDocked();
        else if (_own is { } own) own.Close();
        else if (IsOpen) HideDocked();
    }

    /// <summary>Takes the open panel out into a window of its own, or puts it back. Its content stays as it is.</summary>
    public void Move(bool toOwnWindow)
    {
        if (toOwnWindow == IsDetached) return;
        _prefersOwn = toOwnWindow;
        if (toOwnWindow)
        {
            ShowOwn();
            return;
        }
        _own!.Close();
        ShowDocked();
        _window.BringForward();
    }

    private void ShowDocked()
    {
        if (IsOpen) return;
        foreach (var other in _window.Docks)
            if (!other.IsDetached) other.Show(false);
        _frame.Visibility = _grip.Visibility = Visibility.Visible;
        FitPanel();
        MarkButton();
    }

    private void HideDocked()
    {
        _frame.Visibility = _grip.Visibility = Visibility.Collapsed;
        MarkButton();
    }

    private void ShowOwn()
    {
        if (_own is null)
        {
            _grip.Visibility = Visibility.Collapsed;
            _place.Children.Remove(_frame);
            _frame.Width = double.NaN;
            _frame.Visibility = Visibility.Visible;
            _own = new PanelWindow(_window, _frame, _title, _ownSize);
            _own.Closing += (_, _) => _ownSize = _own.RestoreBounds.Size; // a closed window does not know it any more
            _own.Closed += (_, _) => TakeBack();
            NameOutButton();
            MarkButton();
        }
        _own.Present();
    }

    /// <summary>The window is gone, also when the main window took it along. The panel waits in its old place, closed.</summary>
    private void TakeBack()
    {
        var own = _own!;
        _own = null;
        own.Content = null;
        _frame.Visibility = Visibility.Collapsed;
        _place.Children.Insert(_place.Children.IndexOf(_grip), _frame);
        FitPanel();
        NameOutButton();
        MarkButton();
    }

    private void NameOutButton()
    {
        var key = IsDetached ? "Panel.PutBack" : "Panel.TakeOut";
        _outButton.SetResourceReference(ContentControl.ContentProperty, IsDetached ? "Icon.Collapse" : "Icon.External");
        _outButton.SetResourceReference(FrameworkElement.ToolTipProperty, key);
        _outButton.SetResourceReference(AutomationProperties.NameProperty, key);
    }

    private void MarkButton()
    {
        if (IsOpen)
        {
            _button.SetResourceReference(Control.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            _button.SetResourceReference(Control.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        }
        else
        {
            _button.Background = Brushes.Transparent;
            _button.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        }
    }

    // ---- Width ----

    /// <summary>A small window keeps room for one column.</summary>
    private double Widest => Math.Max(NarrowestPanel, _place.ActualWidth - RoomForColumns);

    private void FitPanel()
    {
        if (!IsDetached) _frame.Width = Math.Clamp(_width, NarrowestPanel, Widest);
    }

    private void Resize(double width)
    {
        _width = Math.Clamp(width, NarrowestPanel, Widest);
        FitPanel();
        _place.UpdateLayout(); // the grip measures the next step of the mouse from its new place
    }

    private void OnGripKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right)) return;
        e.Handled = true;
        Resize(_frame.Width + (e.Key == Key.Left ? -KeyboardStep : KeyboardStep));
        SaveWidth();
    }

    private string WidthKey => $"panel_width.{_title}";

    /// <summary>Null when nothing usable is saved.</summary>
    private double? SavedWidth =>
        double.TryParse(_window.Db.GetSetting(WidthKey), NumberStyles.Float, CultureInfo.InvariantCulture, out var saved)
        && double.IsFinite(saved) && saved >= NarrowestPanel ? saved : null;

    private void SaveWidth() => _window.Db.SetSetting(WidthKey, _width.ToString("0.#", CultureInfo.InvariantCulture));

    private static Button RailButton(string iconKey, string titleKey)
    {
        var icon = new ContentPresenter { HorizontalAlignment = HorizontalAlignment.Center };
        icon.SetResourceReference(ContentPresenter.ContentProperty, iconKey);
        var text = new TextBlock { FontSize = 12, Margin = new Thickness(0, 5, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        text.SetResourceReference(TextBlock.TextProperty, titleKey);
        var button = new Button { Width = 60, Height = 54, Content = new StackPanel { Children = { icon, text } } };
        button.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
        button.SetResourceReference(AutomationProperties.NameProperty, titleKey);
        return button;
    }
}

/// <summary>A side panel that is also reached by its own type.</summary>
public abstract class SideDock<T>(MainWindow window, T panel, double width, string icon, string title)
    : SideDock(window, panel, width, icon, title) where T : FrameworkElement
{
    public T Panel { get; } = panel;
}

public partial class MainWindow
{
    internal List<SideDock> Docks { get; } = [];
    internal Database Db => _services.Db;
}
