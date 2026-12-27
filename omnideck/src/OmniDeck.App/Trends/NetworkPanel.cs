using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OmniDeck.Core.Assistant;

namespace OmniDeck.App.Trends;

/// <summary>A line between two nodes. All links between the same two share it.</summary>
/// <param name="From">Colour of the first node, <paramref name="To"/> of the second. The line goes over from one to the other.</param>
internal sealed record NetworkLine(NetworkTie Tie, Color From, Color To, FrameworkElement Label)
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
internal sealed class NetworkPanel : Panel
{
    private const int Samples = 60;
    private const double Space = 3; // between a line and a dot
    private static readonly Color Guide = Color.FromRgb(0x5F, 0xA8, 0xFF);

    private IReadOnlyList<FrameworkElement> _nodes = [];
    private IReadOnlyList<double> _radii = [];
    private IReadOnlyList<NetworkLine> _lines = [];
    private IReadOnlyList<(int? Index, FrameworkElement Words)> _headings = [];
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

    /// <param name="radii">Of the dots of the nodes.</param>
    /// <param name="headings">For the areas of this shape, see <see cref="PlanArea.Index"/>.</param>
    public void Fill(NetworkShape shape, EventNetwork network, IReadOnlyList<FrameworkElement> nodes, IReadOnlyList<double> radii, IReadOnlyList<NetworkLine> lines,
        IReadOnlyList<(int? Index, FrameworkElement Words)> headings)
    {
        Children.Clear();
        (_shape, _network, _nodes, _radii, _lines, _headings, _sizes) = (shape, network, nodes, radii, lines, headings, []);
        // The nodes cover the ends of the lines.
        foreach (var line in lines) Children.Add(line.Glow);
        foreach (var line in lines) Children.Add(line.Curve);
        foreach (var line in lines) Children.Add(line.Heads);
        foreach (var line in lines) Children.Add(line.Label);
        foreach (var node in nodes) Children.Add(node);
        foreach (var (_, words) in headings) Children.Add(words);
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
        foreach (UIElement child in Children) child.Measure(free);
        var sizes = _nodes.Select((n, i) => new NodeSize(n.DesiredSize.Width, n.DesiredSize.Height, _radii[i])).ToList();
        if (_network is not null && !sizes.SequenceEqual(_sizes))
        {
            (_sizes, _plan) = (sizes, NetworkLayout.Place(_shape, _network, sizes, _aspect));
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
        return final;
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
        var taken = _plan.Boxes.ToList();
        foreach (var line in _lines.OrderByDescending(l => l.Tie.Strength))
        {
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
}
