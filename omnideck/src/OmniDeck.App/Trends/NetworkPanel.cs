using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OmniDeck.Core.Assistant;

namespace OmniDeck.App.Trends;

/// <summary>A line between two nodes. All links between the same two share it.</summary>
/// <param name="From">Colour of the first node, <paramref name="To"/> of the second. The line goes over from one to the other.</param>
internal sealed record NetworkLine(NetworkTie Tie, Color From, Color To, Border Label)
{
    public int First => Tie.First;
    public int Second => Tie.Second;
    public Path Curve { get; } = new() { IsHitTestVisible = false };

    /// <summary>The same curve, wide and faint: its light.</summary>
    public Path Glow { get; } = new() { IsHitTestVisible = false };
    public Path Heads { get; } = new() { IsHitTestVisible = false };

    /// <summary>Whether its words should be shown, if there is room.</summary>
    public bool WantsWords { get; set; }

    /// <summary>Clear or in the background.</summary>
    public void Fade(double opacity) => (Curve.Opacity, Heads.Opacity, Glow.Opacity) = (opacity, opacity, opacity * 0.22);
}

/// <summary>
/// Places nodes, the lines between them, the words on the lines and the headings. The places follow from the sizes the nodes really have.
/// </summary>
public sealed class NetworkPanel : Panel
{
    /// <summary>
    /// The drawing is so small that the words of the nodes cannot be read. Then only the names of some nodes are shown, in a size that
    /// can be read, as in maps of scientific literature: the most influential ones first, and only where they cover nothing.
    /// </summary>
    public static readonly DependencyProperty IsSmallProperty = DependencyProperty.RegisterAttached("IsSmall", typeof(bool), typeof(NetworkPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsSmall(DependencyObject of) => (bool)of.GetValue(IsSmallProperty);
    public static void SetIsSmall(DependencyObject of, bool value) => of.SetValue(IsSmallProperty, value);

    /// <summary>Below this size the words of the nodes, which are 12.5 high at 100 %, are hard to read.</summary>
    internal const double SmallestReadable = 0.8;

    /// <summary>Height of the letters on screen while the drawing is small.</summary>
    internal const double ReadableFont = 11;

    private const double HeadingFont = 12, LabelFont = 11, WidestName = 116, ShortName = 66, WidestLabel = 130;

    private const int Samples = 60;
    private const double Space = 3; // between a line and a dot
    private static readonly Color Guide = Color.FromRgb(0x5F, 0xA8, 0xFF);

    private IReadOnlyList<Control> _nodes = [];
    private IReadOnlyList<Border> _names = [];
    private List<Size> _headingSizes = []; // at 100 %
    private double _zoom = 1, _headingScale = 1;
    private IReadOnlyList<double> _radii = [];
    private IReadOnlyList<NetworkLine> _lines = [];
    private IReadOnlyList<(int? Index, TextBlock Words)> _headings = [];
    private readonly Dictionary<FrameworkElement, Box> _labels = [];
    private readonly Dictionary<NetworkLine, IReadOnlyList<(double X, double Y)>> _ways = [];
    private EventNetwork? _network;
    private NetworkShape _shape;
    private List<NodeSize> _sizes = [];
    private NetworkPlan _plan = new([], 0, 0);
    private double _aspect = 1.5;
    private bool _wordsArePlaced;

    /// <summary>Where the nodes stand, in their order.</summary>
    internal IReadOnlyList<Box> Boxes => _plan.Boxes;

    internal NetworkPlan Plan => _plan;

    /// <summary>The names shown while the drawing is small, in the order of the nodes. Hidden where there is no room.</summary>
    internal IReadOnlyList<Border> Names => _names;
    internal IReadOnlyList<(int? Index, TextBlock Words)> Headings => _headings;

    /// <param name="radii">Of the dots of the nodes.</param>
    /// <param name="headings">For the areas of this shape, see <see cref="PlanArea.Index"/>.</param>
    /// <param name="names">For the nodes, see <see cref="IsSmallProperty"/>.</param>
    internal void Fill(NetworkShape shape, EventNetwork network, IReadOnlyList<Control> nodes, IReadOnlyList<Border> names, IReadOnlyList<double> radii, IReadOnlyList<NetworkLine> lines,
        IReadOnlyList<(int? Index, TextBlock Words)> headings)
    {
        Children.Clear();
        (_shape, _network, _nodes, _names, _radii, _lines, _headings, _sizes, _headingSizes) = (shape, network, nodes, names, radii, lines, headings, [], []);
        // The nodes cover the ends of the lines.
        foreach (var line in lines) Children.Add(line.Glow);
        foreach (var line in lines) Children.Add(line.Curve);
        foreach (var line in lines) Children.Add(line.Heads);
        foreach (var line in lines) Children.Add(line.Label);
        foreach (var node in nodes) Children.Add(node);
        foreach (var (_, words) in headings) Children.Add(words);
        foreach (var name in names) Children.Add(name);
        _wordsArePlaced = false;
    }

    /// <summary>The scale at which the drawing is shown.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            if (value == _zoom) return;
            var wasSmall = _zoom < SmallestReadable;
            _zoom = value;
            var isSmall = value < SmallestReadable;
            if (isSmall != wasSmall) SetIsSmall(this, isSmall);
            if (isSmall || wasSmall) PlaceWordsAgain();
        }
    }

    /// <summary>Makes room for headings that can be read at this scale. Only a clear change moves the nodes.</summary>
    /// <returns>True when they have been moved.</returns>
    public bool MakeRoomForHeadings(double zoom)
    {
        var scale = zoom >= SmallestReadable ? 1 : Math.Min(4, Math.Pow(2, Math.Ceiling(Math.Log2(ReadableFont / HeadingFont / zoom) * 2) / 2));
        if (_headings.Count == 0 || scale == _headingScale) return false;
        _headingScale = scale;
        _sizes = [];
        InvalidateMeasure();
        return true;
    }

    /// <summary>Width of the window divided by its height. Only a clear change moves the nodes, not every step of a drag.</summary>
    public void Follow(double aspect)
    {
        aspect = Math.Pow(2, Math.Round(Math.Log2(Math.Clamp(aspect, 0.5, 4)) * 2) / 2);
        if (aspect == _aspect) return;
        _aspect = aspect;
        _sizes = [];
        InvalidateMeasure();
    }

    /// <summary>After <see cref="NetworkLine.WantsWords"/> has changed.</summary>
    public void PlaceWordsAgain()
    {
        _wordsArePlaced = false;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size available)
    {
        var free = new Size(double.PositiveInfinity, double.PositiveInfinity);
        foreach (var node in _nodes) node.Measure(free);
        foreach (var line in _lines) foreach (var part in new[] { line.Glow, line.Curve, line.Heads }) part.Measure(free);
        if (_headingSizes.Count != _headings.Count) _headingSizes = [.. _headings.Select(h => SizeOf(h.Words, HeadingFont, double.PositiveInfinity))];
        var sizes = _nodes.Select((n, i) => new NodeSize(n.DesiredSize.Width, n.DesiredSize.Height, _radii[i])).ToList();
        if (_network is not null && !sizes.SequenceEqual(_sizes))
        {
            (_sizes, _plan) = (sizes, NetworkLayout.Place(_shape, _network, sizes, _aspect, HeadingRoom, WidthOf));
            foreach (var line in _lines) Draw(line);
            foreach (var line in _lines) foreach (var part in new[] { line.Glow, line.Curve, line.Heads }) part.Measure(free);
            _wordsArePlaced = false;
            InvalidateVisual();
        }
        if (!_wordsArePlaced) PlaceWords();
        return new Size(_plan.Width, _plan.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var all = new Rect(0, 0, _plan.Width, _plan.Height);
        foreach (var line in _lines)
        {
            foreach (var part in new[] { line.Glow, line.Curve, line.Heads }) part.Arrange(all);
            var box = _labels.GetValueOrDefault(line.Label);
            line.Label.Arrange(new Rect(new Point(box.X, box.Y), line.Label.DesiredSize));
        }
        for (var i = 0; i < _nodes.Count; i++)
        {
            var box = _plan.Boxes[i];
            _nodes[i].Arrange(new Rect(box.X, box.Y, box.Width, box.Height));
        }
        foreach (var (index, words) in _headings)
        {
            var box = _plan.Areas.FirstOrDefault(a => a.Index == index)?.Box ?? default;
            words.Arrange(new Rect(box.X, box.Y + 5, box.Width, words.DesiredSize.Height));
        }
        foreach (var name in _names)
        {
            var box = _labels.GetValueOrDefault(name);
            name.Arrange(new Rect(new Point(box.X, box.Y), name.DesiredSize));
        }
        return final;
    }

    // ---- Headings ----

    private double HeadingRoom => _headingSizes.Select(s => s.Height).DefaultIfEmpty(0).Max() * _headingScale + 10;

    private double WidthOf(int? index) => _headings.ToList().FindIndex(h => h.Index == index) is >= 0 and var place ? _headingSizes[place].Width : 0;

    /// <summary>The letters get as large as the room allows, but not larger than they have to be.</summary>
    private void SizeHeadings()
    {
        for (var i = 0; i < _headings.Count; i++)
        {
            var (size, box) = (_headingSizes[i], _plan.Areas.FirstOrDefault(a => a.Index == _headings[i].Index)?.Box ?? default);
            var wanted = Math.Max(1, ReadableFont / HeadingFont / _zoom);
            var scale = Math.Min(wanted, _headingScale);
            // A time must never be cut off. A long name of a group may be, because its node is in the group.
            if (_shape == NetworkShape.Flow && size.Width > 0) scale = Math.Min(scale, box.Width / size.Width);
            SizeOf(_headings[i].Words, HeadingFont * scale, box.Width);
        }
    }

    private static Size SizeOf(TextBlock words, double font, double width)
    {
        words.FontSize = font;
        words.Measure(new Size(width, double.PositiveInfinity));
        return words.DesiredSize;
    }

    // ---- Behind the nodes ----

    /// <summary>What gives the drawing its order: columns of time, rings around the middle, or areas of groups.</summary>
    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // so that the mouse can drag it everywhere
        var line = new Pen(NetworkLook.Solid(NetworkLook.Faint(Guide, 0x48)), 1) { DashStyle = new DashStyle([3, 5], 0) };
        line.Freeze();
        var (band, area) = (NetworkLook.Solid(NetworkLook.Faint(Guide, 0x0C)), NetworkLook.Solid(NetworkLook.Faint(Guide, 0x12)));
        for (var i = 0; i < _plan.Areas.Count; i++)
        {
            var box = _plan.Areas[i].Box;
            if (_shape == NetworkShape.Groups) drawing.DrawRoundedRectangle(area, line, new Rect(box.X, box.Y, box.Width, box.Height), 18, 18);
            else
            {
                if (i % 2 == 0) drawing.DrawRectangle(band, null, new Rect(box.X, box.Y, box.Width, box.Height));
                if (i > 0) drawing.DrawLine(line, new Point(box.X, box.Y), new Point(box.X, box.Bottom));
            }
        }
        foreach (var ring in _plan.Rings) drawing.DrawEllipse(null, line, new Point(ring.Center.X, ring.Center.Y), ring.Width / 2, ring.Height / 2);
    }

    // ---- Lines ----

    private Point MiddleOf(int node) => new(_plan.Boxes[node].Center.X, _plan.Boxes[node].Y + _radii[node]);

    /// <summary>In the dot or in the words below it.</summary>
    private bool IsInside(Point point, int node)
    {
        var (box, radius) = (_plan.Boxes[node], _radii[node]);
        return (point - MiddleOf(node)).Length < radius + Space
               || (point.Y > box.Y + 2 * radius && point.Y < box.Bottom + Space && point.X > box.X - Space && point.X < box.Right + Space);
    }

    private void Draw(NetworkLine line)
    {
        var (start, end) = (MiddleOf(line.First), MiddleOf(line.Second));
        var bend = BendOf(start, end);
        Point At(double t)
        {
            var u = 1 - t;
            return (Point)(u * u * u * (Vector)start + 3 * u * u * t * (Vector)bend.A + 3 * u * t * t * (Vector)bend.B + t * t * t * (Vector)end);
        }
        var points = Enumerable.Range(0, Samples + 1).Select(i => At((double)i / Samples)).ToList();
        // From the edge of one node to the edge of the other. The words of a node would hide an arrow behind them.
        var from = points.FindLastIndex(p => IsInside(p, line.First)) + 1;
        var to = points.FindIndex(from, p => IsInside(p, line.Second));
        points = points[from..(to < 0 ? points.Count : to)];
        _ways[line] = [.. points.Select(p => (p.X, p.Y))];

        var width = NetworkLook.LineWidth(line.Tie.Strength);
        var (curve, heads) = (new StreamGeometry(), new StreamGeometry());
        if (points.Count > 1)
        {
            var room = (points[^1] - points[0]).Length * (line.Tie is { ToFirst: true, ToSecond: true } ? 0.42 : 0.7);
            using (var draw = heads.Open())
            {
                if (line.Tie.ToSecond) Head(draw, points, width, room);
                if (line.Tie.ToFirst)
                {
                    points.Reverse();
                    Head(draw, points, width, room);
                    points.Reverse();
                }
            }
            if (points.Count > 1)
                using (var draw = curve.Open())
                {
                    draw.BeginFigure(points[0], isFilled: false, isClosed: false);
                    draw.PolyLineTo(points.GetRange(1, points.Count - 1), isStroked: true, isSmoothJoin: true);
                }
        }
        curve.Freeze();
        heads.Freeze();
        var brush = new LinearGradientBrush(line.From, line.To, start, end) { MappingMode = BrushMappingMode.Absolute };
        brush.Freeze();
        (line.Curve.Data, line.Curve.Stroke, line.Curve.StrokeThickness) = (curve, brush, width);
        (line.Glow.Data, line.Glow.Stroke, line.Glow.StrokeThickness) = (curve, brush, width * 3 + 3);
        (line.Heads.Data, line.Heads.Fill) = (heads, brush);
    }

    /// <summary>In columns a line leaves to the side, so that the eye follows it through time. Everywhere else it is a slight arc.</summary>
    private (Point A, Point B) BendOf(Point start, Point end)
    {
        var way = end - start;
        if (_shape == NetworkShape.Flow && Math.Abs(way.X) > NetworkLayout.Gap * 2) return (start + new Vector(way.X / 2, 0), end - new Vector(way.X / 2, 0));
        var aside = new Vector(-way.Y, way.X) * (_shape == NetworkShape.Flow ? 0.3 : 0.12);
        return (start + way / 3 + aside, end - way / 3 + aside);
    }

    /// <summary>An arrow at the end of the points. The line itself ends inside the arrow, otherwise a wide one would hide its tip.</summary>
    /// <param name="room">The longest it may be.</param>
    private static void Head(StreamGeometryContext draw, List<Point> points, double width, double room)
    {
        var (tip, wanted) = (points[^1], 7 + width * 1.7);
        var length = Math.Min(wanted, room);
        var half = (3.2 + width * 0.95) * length / wanted;
        while (points.Count > 2 && (points[^1] - tip).Length < length * 0.8) points.RemoveAt(points.Count - 1);
        var way = tip - points[^1];
        if (way.Length < 1) return;
        way.Normalize();
        var (back, side) = (tip - way * length, new Vector(-way.Y, way.X) * half);
        draw.BeginFigure(tip, isFilled: true, isClosed: true);
        draw.PolyLineTo([back + side, tip - way * length * 0.75, back - side], isStroked: false, isSmoothJoin: false);
    }

    // ---- Words ----

    /// <summary>Words must not hide the whole line with its arrow.</summary>
    private static bool LeavesSomeOf(IReadOnlyList<(double X, double Y)> way, Size words)
    {
        if (way.Count < 2) return false;
        var (dx, dy) = (Math.Abs(way[^1].X - way[0].X), Math.Abs(way[^1].Y - way[0].Y));
        return dx > words.Width + 24 || dy > words.Height + 24;
    }

    private void PlaceWords()
    {
        _wordsArePlaced = true;
        _labels.Clear();
        if (_plan.Boxes.Count != _nodes.Count) return; // before the first places are known
        SizeHeadings();
        var isSmall = _zoom < SmallestReadable;
        var taken = isSmall ? PlaceNames() : _plan.Boxes.ToList();
        if (!isSmall) foreach (var name in _names) name.Visibility = Visibility.Hidden;
        var scale = isSmall ? ReadableFont / LabelFont / _zoom : 1;
        foreach (var line in _lines.OrderByDescending(l => l.Tie.Strength))
        {
            if (line.WantsWords) Enlarge(line.Label, LabelFont * scale, WidestLabel * scale);
            var size = line.Label.DesiredSize;
            var place = line.WantsWords && size.Width > 0 && _ways.TryGetValue(line, out var way) && LeavesSomeOf(way, size) ? NetworkLayout.Label(way, size.Width, size.Height, taken) : null;
            if (place is { } box)
            {
                taken.Add(box);
                _labels[line.Label] = box;
            }
            // Words without room are still shown below the diagram when one of the nodes is chosen. Hidden keeps the size.
            line.Label.Visibility = place is null ? Visibility.Hidden : Visibility.Visible;
        }
        InvalidateArrange();
    }

    private static void Enlarge(Border label, double font, double width)
    {
        var words = (TextBlock)label.Child;
        (words.FontSize, words.MaxWidth) = (font, width);
        if (words.MaxHeight < double.PositiveInfinity) (words.LineHeight, words.MaxHeight) = (font * 1.3, font * 2.7);
        label.InvalidateMeasure(); // the change of its words alone does not reach it at once, and it would keep its old size
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
    }

    /// <summary>
    /// The chosen node and the one with the keyboard first, then the neighbours of the chosen one, then by influence. The names of the
    /// others are still there when the mouse stands on the node. The very first name is always shown, even where it has to cover something.
    /// </summary>
    /// <returns>What is covered now.</returns>
    private List<Box> PlaceNames()
    {
        var dots = _nodes.Select((_, i) => new Box(MiddleOf(i).X - _radii[i], MiddleOf(i).Y - _radii[i], 2 * _radii[i], 2 * _radii[i])).ToList();
        List<Box> taken = [.. dots, .. _headings.Select(h => (Area: _plan.Areas.FirstOrDefault(a => a.Index == h.Index)?.Box ?? default, h.Words.DesiredSize))
            .Select(h => new Box(h.Area.Center.X - h.DesiredSize.Width / 2, h.Area.Y + 5, h.DesiredSize.Width, h.DesiredSize.Height))];
        var gap = 2 / _zoom;
        var order = Enumerable.Range(0, _nodes.Count).OrderBy(Rank).ThenByDescending(i => _network!.Nodes[i].Influence).ToList();
        foreach (var i in order)
        {
            var (name, dot) = (_names[i], dots[i]);
            var place = PlaceOf(name, dot, WidestName) ?? PlaceOf(name, dot, ShortName);
            if (place is null && (i == order[0] || Rank(i) < 2))
            {
                if (Rank(i) < 2) Enlarge(name, ReadableFont / _zoom, WidestName / _zoom);
                var (width, height) = (name.DesiredSize.Width, name.DesiredSize.Height);
                place = new Box(Math.Clamp(dot.Center.X - width / 2, 0, Math.Max(0, _plan.Width - width)), Math.Clamp(dot.Bottom + gap, 0, Math.Max(0, _plan.Height - height)), width, height);
            }
            name.Visibility = place is null ? Visibility.Hidden : Visibility.Visible;
            name.Opacity = _nodes[i].Tag is "far" ? 0.62 : 1;
            name.Background = _nodes[i].IsKeyboardFocused ? Focused : Plate;
            if (place is not { } box) continue;
            _labels[name] = box;
            taken.Add(box);
        }
        return taken;

        // Below the dot, or beside it, or above it.
        Box? PlaceOf(Border name, Box dot, double widest)
        {
            Enlarge(name, ReadableFont / _zoom, widest / _zoom);
            var (width, height) = (name.DesiredSize.Width, name.DesiredSize.Height);
            var (x, y) = (dot.Center.X - width / 2, dot.Center.Y - height / 2);
            return new Box[] { new(x, dot.Bottom + gap, width, height), new(dot.Right + gap, y, width, height), new(dot.X - gap - width, y, width, height), new(x, dot.Y - gap - height, width, height) }
                .Where(b => b.X >= 0 && b.Y >= 0 && b.Right <= _plan.Width && b.Bottom <= _plan.Height && !taken.Exists(t => t.IsNear(b)))
                .Select(b => (Box?)b).FirstOrDefault();
        }

        int Rank(int i) => _nodes[i] is RadioButton { IsChecked: true } ? 0 : _nodes[i].IsKeyboardFocused ? 1 : _nodes[i].Tag is "near" ? 2 : 3;
    }

    private static readonly Brush Plate = NetworkLook.Solid(NetworkLook.Faint(NetworkLook.Dark, 0xC8)), Focused = NetworkLook.Solid(Color.FromRgb(0x1F, 0x4B, 0x7D));
}
