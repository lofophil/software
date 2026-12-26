using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace OmniDeck.App.Shell;

/// <summary>
/// A button in the side rail and the panel it opens between the rail and the columns. The panel has a place of its own,
/// because a web page would cover anything drawn over it. One panel is open at a time.
/// </summary>
public abstract class SideDock
{
    private const double NarrowestPanel = 300;
    private const double RoomForColumns = 336;

    private readonly MainWindow _window;
    private readonly FrameworkElement _panel;
    private readonly double _width;
    private readonly Button _button;
    private readonly DockPanel _place;

    /// <param name="icon">Key of the icon.</param>
    /// <param name="title">Key of the text below it.</param>
    protected SideDock(MainWindow window, FrameworkElement panel, double width, string icon, string title)
    {
        (_window, _panel, _width) = (window, panel, width);
        _place = (DockPanel)window.DeckHost.Parent;
        panel.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(panel, Dock.Left);
        _place.Children.Insert(0, panel);
        _place.SizeChanged += (_, _) => FitPanel();

        _button = RailButton(icon, title);
        _button.Click += (_, _) => Toggle();
        window.RailBottom.Children.Insert(window.RailBottom.Children.IndexOf(window.SettingsButton), _button);
        window.Docks.Add(this);
    }

    public bool IsOpen => _panel.Visibility == Visibility.Visible;

    public void Toggle() => Show(!IsOpen);

    public void Show(bool open = true)
    {
        if (open == IsOpen) return;
        if (open)
            foreach (var other in _window.Docks) other.Show(false);
        _panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        FitPanel();
        if (open)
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

    /// <summary>A small window keeps room for one column.</summary>
    private void FitPanel() => _panel.Width = Math.Clamp(_place.ActualWidth - RoomForColumns, NarrowestPanel, _width);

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
}
