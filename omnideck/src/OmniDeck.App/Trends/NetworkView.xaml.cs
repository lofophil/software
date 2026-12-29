using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OmniDeck.App.Shell;
using OmniDeck.Core.Assistant;

namespace OmniDeck.App.Trends;

/// <summary>
/// Events and what they have to do with, as dots and lines, drawn like a map of scientific literature: colour is time, the size of a
/// dot its influence, the width of a line the strength of the tie. Choosing a node marks its neighbours, lets the rest step back, and
/// says below the diagram what it is, how it is linked and which platforms say so. Nodes are radio buttons, so the keyboard and a
/// screen reader can use them too.
/// </summary>
public partial class NetworkView : UserControl
{
    private const double Smallest = 0.2, Largest = 2.5;

    /// <summary>For a very large network in a very narrow panel. The buttons do not go below <see cref="Smallest"/>.</summary>
    private const double SmallestFit = 0.05;

    /// <summary>A small network does not fill a large window with giant dots.</summary>
    private const double LargestFit = 1.7;

    /// <summary>Below this height the diagram needs the room more than the legend.</summary>
    private const double RoomForLegend = 340;

    /// <summary>Below this width the buttons for the size stand below those for the shape.</summary>
    private const double RoomForOneRow = 500;

    private EventNetwork _network = new([], [], [], []);
    private IReadOnlyList<NetworkLine> _lines = [];
    private IReadOnlyList<RadioButton> _buttons = [];
    private IReadOnlyList<Border> _names = [];
    private IReadOnlyList<double> _radii = [];
    private IReadOnlyList<string> _siteOf = [];
    private NetworkShape _shape = NetworkShape.Flow;
    private bool _fits;
    private (Point Mouse, double X, double Y)? _grabbed;
    private bool _dragged;

    public NetworkView()
    {
        InitializeComponent();
        TimeBar.Background = NetworkLook.TimeScale;
        NoTimeDot.Fill = NetworkLook.Solid(NetworkLook.NoTime);
        Mark(_shape);
        IsVisibleChanged += (_, _) => FitSoon();
        Scroll.SizeChanged += (_, _) => FitSoon();
        SizeChanged += (_, _) =>
        {
            DetailScroll.MaxHeight = Math.Clamp(ActualHeight * 0.32, 56, 220); // the diagram keeps the larger part
            DockPanel.SetDock(ZoomBar, ActualWidth < RoomForOneRow ? Dock.Bottom : Dock.Right);
            Legend.Visibility = ActualHeight < RoomForLegend ? Visibility.Collapsed : Visibility.Visible;
            FitTimeLegend();
        };
    }

    /// <summary>Raised when the user has chosen another shape.</summary>
    public event Action<NetworkShape>? ShapeChosen;

    internal IReadOnlyList<RadioButton> Nodes => _buttons;
    internal IReadOnlyList<NetworkLine> Lines => _lines;
    internal double Zoom => Scale.ScaleX;

    public NetworkShape Shape
    {
        get => _shape;
        set
        {
            if (value == _shape) return;
            _shape = value;
            Mark(value);
            Lay();
        }
    }

    /// <param name="siteOf">The site of each source.</param>
    public void Show(EventMap map, IReadOnlyList<string> siteOf)
    {
        (_siteOf, _network) = (siteOf, EventNetwork.Of(map));
        var steps = _network.Steps.Count;
        _radii = [.. _network.Nodes.Select(n => NetworkLook.Radius(n.Weight))];
        _buttons = [.. _network.Nodes.Select((n, i) => ButtonOf(n, _radii[i]))];
        _names = [.. _network.Nodes.Select(n => PlateOf(n.Name))];
        _lines = [.. _network.Ties.Select(t => new NetworkLine(t, ColourOf(t.First), ColourOf(t.Second), LabelOf(t)))];

        TimeLegend.Visibility = steps == 0 ? Visibility.Collapsed : Visibility.Visible;
        NoTimeLegend.Visibility = _network.Nodes.Any(n => n.Step is null) ? Visibility.Visible : Visibility.Collapsed;
        (FirstTime.Text, LastTime.Text) = (_network.Earliest == _network.Latest ? "" : _network.Earliest, _network.Latest);
        FitTimeLegend();
        ShowChosen();
        Lay();
    }

    private Color ColourOf(int node) => NetworkLook.OfStep(_network.Nodes[node].Step, _network.Steps.Count);

    private static string KindOf(NetworkNode node) => node.Thing?.Kind.ToString() ?? "Event";

    private RadioButton ButtonOf(NetworkNode node, double radius)
    {
        var kind = KindOf(node);
        var button = new RadioButton
        {
            DataContext = new NodeLook(node.Name, node.Time?.ToString() ?? "", radius, NetworkLook.OfStep(node.Step, _network.Steps.Count), node.Thing is null, (Geometry)FindResource($"Icon.Kind.{kind}")),
            ToolTip = node.Name,
        };
        button.SetResourceReference(StyleProperty, "NetworkNode");
        AutomationProperties.SetName(button, Texts.Format("Trends.NodeName", Texts.Get($"Trends.Kind.{kind}"), node.Name));
        button.Checked += (_, _) => ShowChosen();
        button.IsKeyboardFocusedChanged += (_, _) =>
        {
            if (Zoom < NetworkPanel.SmallestReadable) Drawing.PlaceWordsAgain(); // the name of this node comes first then
        };
        return button;
    }

    /// <summary>For the time in which the drawing is too small for the words of its nodes. The panel gives it its size.</summary>
    private Border PlateOf(string name) => new()
    {
        Padding = new Thickness(3, 0, 3, 0), CornerRadius = new CornerRadius(3), IsHitTestVisible = false, Visibility = Visibility.Hidden,
        Child = new TextBlock
        {
            Text = name, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = 15, MaxHeight = 30, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Foreground = (Brush)FindResource("Network.Words"),
        },
    };

    /// <summary>In a narrow panel the bar between the two times becomes shorter, not the times.</summary>
    private void FitTimeLegend()
    {
        var free = new Size(double.PositiveInfinity, double.PositiveInfinity);
        FirstTime.Measure(free);
        LastTime.Measure(free);
        var room = ActualWidth - Legend.Margin.Left - Legend.Margin.Right - FirstTime.DesiredSize.Width - LastTime.DesiredSize.Width - TimeBar.Margin.Left - TimeBar.Margin.Right;
        TimeBar.Width = Math.Clamp(room, 20, 96);
        TimeLegend.Margin = new Thickness(0, 3, Math.Clamp(room - TimeBar.Width, 0, 16), 3);
    }

    private Border LabelOf(NetworkTie tie)
    {
        var words = new TextBlock
        {
            FontSize = 11, MaxWidth = 130, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)FindResource("Network.Words"),
            Text = string.Join(" / ", tie.Links.Select(l => l.Label).Where(l => l.Length > 0).Distinct()),
        };
        return new Border { Padding = new Thickness(4, 0, 4, 1), CornerRadius = new CornerRadius(3), IsHitTestVisible = false, Background = NetworkLook.Solid(NetworkLook.Dark), Child = words };
    }

    private IEnumerable<string> SitesOf(IEnumerable<int> sources) => sources.Select(s => _siteOf[s]).Distinct();

    // ---- Shape ----

    private void Mark(NetworkShape shape) => (shape switch { NetworkShape.Flow => FlowButton, NetworkShape.Rings => RingsButton, _ => GroupsButton }).IsChecked = true;

    private void OnShape(object sender, RoutedEventArgs e)
    {
        var chosen = sender == FlowButton ? NetworkShape.Flow : sender == RingsButton ? NetworkShape.Rings : NetworkShape.Groups;
        if (chosen == _shape) return;
        Shape = chosen;
        ShapeChosen?.Invoke(chosen);
    }

    /// <summary>Gives the nodes their places in the current shape. A chosen one stays chosen.</summary>
    private void Lay()
    {
        var hasOthers = _network.Nodes.Any(n => (_shape == NetworkShape.Flow ? n.Step : n.Group) is null);
        var (names, others) = _shape switch
        {
            NetworkShape.Flow => (_network.Steps, "Trends.NoTime"),
            NetworkShape.Groups => (_network.Groups, "Trends.NoTies"),
            _ => ([], ""),
        };
        List<(int?, TextBlock)> headings = [.. names.Select((name, i) => ((int?)i, Heading(name)))];
        if (hasOthers && others.Length > 0) headings.Add((null, Heading(Texts.Get(others))));
        Drawing.Fill(_shape, _network, _buttons, _names, _radii, _lines, headings);
        _fits = true;
        FitSoon();

        // Two times that share a column stand on two lines, so that a narrow column shows both of them.
        TextBlock Heading(string text) => new()
        {
            Text = _shape == NetworkShape.Flow ? text.Replace(EventNetwork.Until, EventNetwork.Until.TrimEnd() + "\n") : text,
            FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, TextTrimming = _shape == NetworkShape.Flow ? TextTrimming.None : TextTrimming.CharacterEllipsis, Margin = new Thickness(5, 0, 5, 0),
            IsHitTestVisible = false, Foreground = (Brush)FindResource("Network.Heading"),
        };
    }

    // ---- The chosen node ----

    private void ShowChosen()
    {
        var chosen = _buttons.ToList().FindIndex(b => b.IsChecked == true);
        foreach (var line in _lines)
        {
            // Without a choice, what leads from one event to the next stands out.
            var isStory = _network.Nodes[line.First].Thing is null && _network.Nodes[line.Second].Thing is null;
            var isClear = chosen < 0 ? isStory : line.First == chosen || line.Second == chosen;
            line.Fade(isClear ? 1 : chosen < 0 ? 0.55 : 0.12);
            line.WantsWords = isClear;
        }
        for (var i = 0; i < _buttons.Count; i++) // the style shows it
            _buttons[i].Tag = chosen < 0 || i == chosen ? null : _lines.Any(l => (l.First == chosen && l.Second == i) || (l.Second == chosen && l.First == i)) ? "near" : "far";
        Drawing.PlaceWordsAgain();

        HintText.Visibility = chosen < 0 ? Visibility.Visible : Visibility.Collapsed;
        Details.Visibility = chosen < 0 ? Visibility.Collapsed : Visibility.Visible;
        DetailScroll.ScrollToTop();
        if (chosen < 0) return;
        _fits = false; // the text below takes some room, and the diagram must not jump away from the node
        Dispatcher.BeginInvoke(_buttons[chosen].BringIntoView, DispatcherPriority.Loaded);
        var node = _network.Nodes[chosen];
        NameText.Text = node.Name;
        KindText.Text = string.Join(" · ", new[]
        {
            Texts.Get($"Trends.Kind.{KindOf(node)}"), node.Time?.ToString() ?? (node.Thing is null ? Texts.Get("Trends.NoTime") : ""), Names(node.Sources),
            Texts.Format("Trends.InfluenceOf", node.Influence),
        }.Where(t => t.Length > 0));
        DetailText.Text = node.Detail;
        DetailText.Visibility = node.Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Relations.ItemsSource = _network.Ties.Where(t => t.First == chosen || t.Second == chosen).SelectMany(t => t.Links)
            .Select(l => Texts.Format("Trends.Relation", NameOf(l.From), l.Label.Length > 0 ? $" {l.Label} →" : "", NameOf(l.To), Names(l.Sources))).ToList();

        string NameOf(string id) => _network.Nodes.First(n => EventMap.Same(n.Id, id)).Name;
    }

    private string Names(IEnumerable<int> sources) => TrendsPanel.Join(SitesOf(sources).Select(Texts.SiteName));

    // ---- Size ----

    /// <summary>After the places are known. Not any more once the user has chosen a size or a node.</summary>
    private void FitSoon()
    {
        if (_fits && IsVisible) Dispatcher.BeginInvoke(Fit, DispatcherPriority.Loaded);
    }

    /// <summary>Always shows the whole network, however small it gets.</summary>
    private void Fit()
    {
        if (!_fits || !IsVisible || Scroll.ActualWidth <= 0 || Scroll.ActualHeight <= 0) return;
        Drawing.Follow(Scroll.ActualWidth / Scroll.ActualHeight);
        UpdateLayout();
        if (Drawing.Plan.Width <= 0) return;
        if (Drawing.MakeRoomForHeadings(Fitting())) UpdateLayout();
        SetZoom(Fitting(), SmallestFit);

        double Fitting() => Math.Min(Math.Min(Scroll.ActualWidth / Drawing.Plan.Width, Scroll.ActualHeight / Drawing.Plan.Height), LargestFit);
    }

    private void SetZoom(double zoom, double smallest)
    {
        zoom = Math.Round(Math.Clamp(zoom, smallest, Largest), 2, MidpointRounding.ToZero);
        if (zoom != Zoom) (Scale.ScaleX, Scale.ScaleY) = (zoom, zoom);
        Drawing.Zoom = zoom;
        ZoomText.Text = zoom.ToString("P0", CultureInfo.InvariantCulture).Replace(" ", "");
        SmallerButton.IsEnabled = zoom > Smallest;
        LargerButton.IsEnabled = zoom < Largest;
    }

    private void ChangeZoom(double by)
    {
        _fits = false;
        SetZoom(Zoom + by, Math.Min(Smallest, Zoom)); // a very large network can be smaller than that already
    }

    private void OnSmaller(object sender, RoutedEventArgs e) => ChangeZoom(-0.1);

    private void OnLarger(object sender, RoutedEventArgs e) => ChangeZoom(0.1);

    private void OnFit(object sender, RoutedEventArgs e)
    {
        _fits = true;
        Fit();
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        ChangeZoom(e.Delta > 0 ? 0.1 : -0.1);
        e.Handled = true;
    }

    // ---- Moving it with the mouse. Nodes and scroll bars keep their own clicks. ----

    private void OnGrab(object sender, MouseButtonEventArgs e)
    {
        (_grabbed, _dragged) = ((e.GetPosition(Sheet), Scroll.HorizontalOffset, Scroll.VerticalOffset), false);
        Sheet.CaptureMouse();
        e.Handled = true;
    }

    private void OnDrag(object sender, MouseEventArgs e)
    {
        if (_grabbed is not { } from) return;
        var by = e.GetPosition(Sheet) - from.Mouse;
        if (!_dragged && by.Length < SystemParameters.MinimumHorizontalDragDistance) return;
        _dragged = true;
        Sheet.Cursor = Cursors.SizeAll;
        Scroll.ScrollToHorizontalOffset(from.X - by.X);
        Scroll.ScrollToVerticalOffset(from.Y - by.Y);
    }

    /// <summary>A click beside the nodes shows all of them clearly again.</summary>
    private void OnLetGo(object sender, MouseButtonEventArgs e)
    {
        if (_grabbed is null) return;
        var isClick = !_dragged;
        Sheet.ReleaseMouseCapture();
        if (isClick) ChooseNothing();
    }

    private void OnLost(object sender, MouseEventArgs e) => (_grabbed, Sheet.Cursor) = (null, null);

    internal void ChooseNothing()
    {
        if (_buttons.FirstOrDefault(b => b.IsChecked == true) is not { } chosen) return;
        chosen.IsChecked = false;
        ShowChosen();
    }
}
