namespace OmniDeck.Core.Assistant;

/// <summary>A place in a drawing.</summary>
public readonly record struct Box(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public (double X, double Y) Center => (X + Width / 2, Y + Height / 2);

    /// <summary>Whether less than <paramref name="gap"/> lies between the two.</summary>
    public bool IsNear(Box other, double gap = 0) =>
        X < other.Right + gap && other.X < Right + gap && Y < other.Bottom + gap && other.Y < Bottom + gap;
}

/// <summary>How a network is laid out.</summary>
public enum NetworkShape
{
    /// <summary>From left to right: a column for each step of time.</summary>
    Flow,

    /// <summary>From the middle outwards: the most influential node, around it what it is linked to, and so on.</summary>
    Rings,

    /// <summary>Nodes that belong together side by side in one area.</summary>
    Groups,
}

/// <summary>A part of the drawing with a heading of its own.</summary>
/// <param name="Index">Place in <see cref="EventNetwork.Steps"/> or <see cref="EventNetwork.Groups"/>. Null for the nodes that belong to none.</param>
public sealed record PlanArea(Box Box, int? Index);

/// <param name="Boxes">In the order of the sizes that were given.</param>
public sealed record NetworkPlan(IReadOnlyList<Box> Boxes, double Width, double Height)
{
    /// <summary>The columns of <see cref="NetworkShape.Flow"/> or the areas of <see cref="NetworkShape.Groups"/>.</summary>
    public IReadOnlyList<PlanArea> Areas { get; init; } = [];

    /// <summary>Around ellipses, the inner one first. Only in <see cref="NetworkShape.Rings"/>.</summary>
    public IReadOnlyList<Box> Rings { get; init; } = [];
}

/// <summary>A node to find a place for: a dot, and below it its words.</summary>
/// <param name="Radius">Of the dot, whose middle is this far below the upper edge.</param>
public readonly record struct NodeSize(double Width, double Height, double Radius);

/// <summary>
/// Finds places for the nodes of a network: linked ones near each other, no two over each other. The same input always gives the same
/// picture, because nothing is left to chance.
/// </summary>
public static class NetworkLayout
{
    /// <summary>At least this much lies between two nodes.</summary>
    public const double Gap = 22;

    /// <summary>The same for nodes above each other: an arrow at each end of the line has to fit in between.</summary>
    internal const double RowGap = 42;

    /// <summary>Room for the heading of a column or an area.</summary>
    internal const double Heading = 26;

    /// <summary>Room for the text of a time above a column of narrow nodes.</summary>
    private const double NarrowestColumn = 84;

    /// <summary>Nodes are wider than high, and so are windows.</summary>
    private const double Stretch = 1.6;

    /// <summary>Other proportions a group can have, so that all groups together fit the window.</summary>
    private static readonly double[] Stretches = [Stretch, 0.6, 1, 2.4];

    /// <summary>An area gets a readable heading also when it holds a single small node.</summary>
    private const double NarrowestArea = 150;

    /// <summary>With more groups than this, not every way to arrange them is tried.</summary>
    private const int MostToTry = 9;

    private const double Edge = 16, Distance = 100, LinkLength = 170, PullToMiddle = 1.2;
    private const int Rounds = 400;

    /// <param name="aspect">Width of the window divided by its height. <see cref="NetworkShape.Rings"/> cannot follow it.</param>
    /// <param name="heading">Room for the headings.</param>
    /// <param name="headingWidth">What the heading of a step needs in <see cref="NetworkShape.Flow"/>.</param>
    public static NetworkPlan Place(NetworkShape shape, EventNetwork network, IReadOnlyList<NodeSize> sizes, double aspect, double heading = Heading, Func<int?, double>? headingWidth = null) =>
        sizes.Count == 0 ? new NetworkPlan([], 0, 0) : shape switch
        {
            NetworkShape.Flow => PlaceInColumns(network, sizes, aspect, heading, headingWidth ?? (_ => 0)),
            NetworkShape.Rings => PlaceOnRings(network, sizes),
            _ => PlaceInGroups(network, sizes, aspect, heading),
        };

    // ---- From left to right ----

    private static NetworkPlan PlaceInColumns(EventNetwork network, IReadOnlyList<NodeSize> sizes, double aspect, double heading, Func<int?, double> headingWidth)
    {
        var (nodes, count) = (network.Nodes, sizes.Count);
        var columns = Enumerable.Range(0, count).GroupBy(i => nodes[i].Step).OrderBy(g => g.Key ?? int.MaxValue)
            .Select(g => (Step: g.Key, Nodes: g.OrderBy(i => nodes[i].Group ?? int.MaxValue).ThenByDescending(i => nodes[i].Influence).ToList())).ToList();

        // Many nodes of one time stand in several stacks side by side, as many as suit the window.
        var (wide, high, most) = (sizes.Max(s => s.Width) + Gap, sizes.Max(s => s.Height) + RowGap, columns.Max(c => c.Nodes.Count));
        var rows = Enumerable.Range(1, most).MinBy(r => Math.Abs(Math.Log(columns.Sum(c => StacksFor(c.Nodes, r)) * wide / (r * high + heading) / aspect)));

        // Neighbours at the same height, and groups together, so that few lines cross.
        var level = new double[count];
        foreach (var column in columns) Number(column.Nodes);
        for (var round = 0; round < 12; round++)
            foreach (var (_, inside) in columns)
            {
                var wish = inside.ToDictionary(i => i, i => 0.7 * Near(i, level) + 0.3 * OfGroup(i));
                var ordered = inside.OrderBy(i => wish[i]).ToList(); // equal ones keep their order
                inside.Clear();
                inside.AddRange(ordered);
                Number(inside);
            }

        var stacks = columns.SelectMany(c =>
        {
            var parts = StacksFor(c.Nodes, rows);
            return Enumerable.Range(0, parts).Select(part => (c.Step, Nodes: c.Nodes.Where((_, i) => i % parts == part).ToList()));
        }).ToList();
        var height = stacks.Max(s => s.Nodes.Sum(i => sizes[i].Height) + RowGap * (s.Nodes.Count - 1));
        var y = level.Select(l => l * height).ToArray();
        for (var round = 0; round < 6; round++)
        {
            var before = y.ToArray();
            for (var i = 0; i < count; i++) y[i] = 0.5 * level[i] * height + 0.5 * Near(i, before);
            foreach (var stack in stacks) Settle(stack.Nodes, y, sizes, height);
        }

        var boxes = new Box[count];
        var areas = new List<PlanArea>();
        var x = Edge;
        foreach (var column in stacks.GroupBy(s => s.Step))
        {
            var left = x;
            var needed = headingWidth(column.Key) / column.Count() - Gap; // the heading reaches over all stacks and the gaps beside them
            foreach (var (_, inside) in column)
            {
                var width = Math.Max(Math.Max(NarrowestColumn, needed), inside.Max(i => sizes[i].Width));
                foreach (var i in inside) boxes[i] = new Box(x + (width - sizes[i].Width) / 2, Edge + heading + y[i] - sizes[i].Height / 2, sizes[i].Width, sizes[i].Height);
                x += width + Gap;
            }
            areas.Add(new PlanArea(new Box(left - Gap / 2, 0, x - left, height + heading + 2 * Edge), column.Key));
        }
        return new NetworkPlan(boxes, x - Gap + Edge, height + heading + 2 * Edge) { Areas = areas };

        static int StacksFor(List<int> inside, int rows) => (inside.Count + rows - 1) / rows;

        void Number(List<int> inside)
        {
            for (var i = 0; i < inside.Count; i++) level[inside[i]] = (i + 0.5) / inside.Count;
        }

        // The middle of the neighbours, or the own place without any.
        double Near(int node, double[] of)
        {
            var (sum, weight) = (0.0, 0.0);
            foreach (var tie in network.Ties)
                if (tie.First == node || tie.Second == node)
                    (sum, weight) = (sum + of[tie.First == node ? tie.Second : tie.First] * tie.Strength, weight + tie.Strength);
            return weight == 0 ? of[node] : sum / weight;
        }

        double OfGroup(int node) => nodes[node].Group is { } group ? Enumerable.Range(0, count).Where(i => nodes[i].Group == group).Average(i => level[i]) : level[node];
    }

    /// <summary>Moves the nodes of one stack apart, in their order and inside the height.</summary>
    private static void Settle(List<int> stack, double[] y, IReadOnlyList<NodeSize> sizes, double height)
    {
        var top = 0.0;
        foreach (var i in stack)
        {
            y[i] = Math.Max(y[i], top + sizes[i].Height / 2);
            top = y[i] + sizes[i].Height / 2 + RowGap;
        }
        var bottom = height;
        foreach (var i in Enumerable.Reverse(stack))
        {
            y[i] = Math.Min(y[i], bottom - sizes[i].Height / 2);
            bottom = y[i] - sizes[i].Height / 2 - RowGap;
        }
    }

    // ---- From the middle outwards ----

    private static NetworkPlan PlaceOnRings(EventNetwork network, IReadOnlyList<NodeSize> sizes)
    {
        var (nodes, count) = (network.Nodes, sizes.Count);
        var middle = Enumerable.Range(0, count).MaxBy(i => nodes[i].Influence);
        var (ring, last) = RingsAround(middle, network, count);
        // Nodes of two rings seldom stand side by side; where they do, they are moved apart at the end.
        var (wide, high) = ((sizes.Max(s => s.Width) + Gap) * 0.85, (sizes.Max(s => s.Height) + RowGap) * 0.8);
        var (angle, x, y) = (new double[count], new double[count], new double[count]);
        var (a, b) = (0.0, 0.0);
        var rings = new List<(double A, double B)>();
        Put(middle, 0, 0);
        for (var r = 1; r <= last; r++)
        {
            var inside = Enumerable.Range(0, count).Where(i => ring[i] == r).OrderBy(i => nodes[i].Group ?? int.MaxValue).ThenByDescending(i => nodes[i].Influence).ToList();
            (a, b) = (a + wide, b + high);
            var needed = inside.Sum(i => (sizes[i].Width + sizes[i].Height) / 2 + Gap);
            var around = Math.PI * (3 * (a + b) - Math.Sqrt((3 * a + b) * (a + 3 * b)));
            if (needed > around) (a, b) = (a * needed / around, b * needed / around);
            rings.Add((a, b));

            // From the second ring on, every node stands outside of what it is linked to.
            var wish = inside.ToDictionary(i => i, i => Toward(i, r));
            if (r > 1) inside = [.. inside.OrderBy(i => wish[i] ?? double.MaxValue)];
            var step = 2 * Math.PI / inside.Count;
            var turns = inside.Select((i, place) => (Wish: wish[i], Even: place * step)).Where(p => p.Wish is not null).Select(p => (p.Wish!.Value - p.Even, 1.0)).ToList();
            var turn = r == 1 || turns.Count == 0 ? -Math.PI / 2 : MeanAngle(turns);
            for (var place = 0; place < inside.Count; place++)
            {
                var i = inside[place];
                angle[i] = turn + place * step;
                Put(i, a * Math.Cos(angle[i]), b * Math.Sin(angle[i]));
            }
        }

        var plain = sizes.Select(s => (s.Width, s.Height)).ToList();
        if (!Separate(x, y, plain)) PutInRows(x, y, plain);
        var plan = Framed(x, y, plain, out var left, out var top);
        // The rings stay around the middle also when it had to make room for a neighbour.
        var (midX, midY) = (x[middle] - left, y[middle] - sizes[middle].Height / 2 + sizes[middle].Radius - top);
        return plan with { Rings = [.. rings.Select(r => new Box(midX - r.A, midY - r.B, 2 * r.A, 2 * r.B))] };

        // The dot stands on the ring, not the middle of dot and words.
        void Put(int i, double toX, double toY) => (x[i], y[i]) = (toX, toY + sizes[i].Height / 2 - sizes[i].Radius);

        // Where the neighbours on the inner rings stand. Null when there are none but the middle.
        double? Toward(int node, int r)
        {
            var near = network.Ties.Where(t => t.First == node || t.Second == node).Select(t => (Other: t.First == node ? t.Second : t.First, t.Strength))
                .Where(n => ring[n.Other] < r && n.Other != middle).Select(n => (angle[n.Other], (double)n.Strength)).ToList();
            return near.Count == 0 ? null : MeanAngle(near);
        }

        static double MeanAngle(List<(double Angle, double Weight)> all) =>
            Math.Atan2(all.Sum(n => Math.Sin(n.Angle) * n.Weight), all.Sum(n => Math.Cos(n.Angle) * n.Weight));
    }

    /// <summary>How many ties lie between each node and the middle. Nodes that are not linked to it at all form the last ring.</summary>
    private static (int[] Ring, int Last) RingsAround(int middle, EventNetwork network, int count)
    {
        var ring = Enumerable.Repeat(-1, count).ToArray();
        ring[middle] = 0;
        var last = 0;
        for (var found = true; found;)
        {
            found = false;
            foreach (var tie in network.Ties)
                foreach (var (near, far) in new[] { (tie.First, tie.Second), (tie.Second, tie.First) })
                    if (ring[near] == last && ring[far] < 0) (ring[far], found) = (last + 1, true);
            if (found) last++;
        }
        if (ring.Contains(-1)) last++;
        return ([.. ring.Select(r => r < 0 ? last : r)], last);
    }

    // ---- In groups ----

    /// <summary>
    /// The groups stand in rows or in columns, whatever makes the drawing largest in the window. The most influential one comes first.
    /// </summary>
    private static NetworkPlan PlaceInGroups(EventNetwork network, IReadOnlyList<NodeSize> sizes, double aspect, double heading)
    {
        var areas = Enumerable.Range(0, sizes.Count).GroupBy(i => network.Nodes[i].Group).OrderBy(g => g.Key ?? int.MaxValue).Select(g => (Group: g.Key, Nodes: g.ToList())).ToList();
        var (plans, whole) = Stretches.Select(stretch =>
        {
            var plans = areas.ConvertAll(area => Place([.. area.Nodes.Select(i => (sizes[i].Width, sizes[i].Height))],
                [.. network.Ties.Where(t => area.Nodes.Contains(t.First) && area.Nodes.Contains(t.Second)).Select(t => (area.Nodes.IndexOf(t.First), area.Nodes.IndexOf(t.Second)))], stretch));
            return (Plans: plans, Whole: Pack([.. plans.Select(p => (Math.Max(p.Width, NarrowestArea), p.Height + heading))], aspect));
        }).MinBy(p => Needs(p.Whole.Width, p.Whole.Height, aspect));

        var boxes = new Box[sizes.Count];
        for (var g = 0; g < areas.Count; g++)
        {
            var (area, plan) = (whole.Boxes[g], plans[g]);
            for (var i = 0; i < plan.Boxes.Count; i++)
                boxes[areas[g].Nodes[i]] = plan.Boxes[i] with { X = plan.Boxes[i].X + area.X + (area.Width - plan.Width) / 2, Y = plan.Boxes[i].Y + area.Y + heading + (area.Height - heading - plan.Height) / 2 };
        }
        return new NetworkPlan(boxes, whole.Width, whole.Height) { Areas = [.. areas.Select((area, g) => new PlanArea(whole.Boxes[g], area.Group))] };
    }

    /// <summary>The height of a window of this shape that shows all of it. The smaller, the larger everything appears.</summary>
    private static double Needs(double width, double height, double aspect) => Math.Max(width / aspect, height);

    /// <summary>Puts boxes into rows, or into columns, in their order. They become larger where a row would end early.</summary>
    internal static NetworkPlan Pack(IReadOnlyList<(double Width, double Height)> sizes, double aspect)
    {
        var turned = sizes.Select(s => (s.Height, s.Width)).ToList();
        var (rows, columns) = (InLines(sizes, aspect), InLines(turned, 1 / aspect));
        return Needs(rows.Width, rows.Height, aspect) <= Needs(columns.Height, columns.Width, aspect)
            ? rows
            : new NetworkPlan([.. columns.Boxes.Select(b => new Box(b.Y, b.X, b.Height, b.Width))], columns.Height, columns.Width);
    }

    private static NetworkPlan InLines(IReadOnlyList<(double Width, double Height)> sizes, double aspect)
    {
        var best = Ways(sizes.Count).Select(ends =>
        {
            var lines = new List<List<int>>();
            for (var (i, start) = (0, 0); i < sizes.Count; i++)
                if (i == sizes.Count - 1 || ends(i)) (lines, start) = ([.. lines, [.. Enumerable.Range(start, i + 1 - start)]], i + 1);
            var width = lines.Max(l => l.Sum(i => sizes[i].Width) + Gap * (l.Count - 1));
            var height = lines.Sum(l => l.Max(i => sizes[i].Height)) + Gap * (lines.Count - 1);
            return (Lines: lines, Width: width, Height: height);
        }).MinBy(w => Needs(w.Width + 2 * Edge, w.Height + 2 * Edge, aspect));

        var boxes = new Box[sizes.Count];
        var y = Edge;
        foreach (var line in best.Lines)
        {
            var (x, height) = (Edge, line.Max(i => sizes[i].Height));
            var more = (best.Width - Gap * (line.Count - 1)) / line.Sum(i => sizes[i].Width);
            foreach (var i in line)
            {
                boxes[i] = new Box(x, y, sizes[i].Width * more, height);
                x += sizes[i].Width * more + Gap;
            }
            y += height + Gap;
        }
        return new NetworkPlan(boxes, best.Width + 2 * Edge, best.Height + 2 * Edge);

        // Each way says after which box a line ends.
        static IEnumerable<Func<int, bool>> Ways(int count) => count <= MostToTry
            ? Enumerable.Range(0, 1 << (count - 1)).Select(way => (Func<int, bool>)(i => (way >> i & 1) == 1))
            : Enumerable.Range(1, count).Select(perLine => (Func<int, bool>)(i => (i + 1) % perLine == 0));
    }

    // ---- By forces ----

    /// <param name="stretch">How much wider than high the drawing becomes, as far as the nodes allow it.</param>
    public static NetworkPlan Place(IReadOnlyList<(double Width, double Height)> sizes, IReadOnlyList<(int From, int To)> links, double stretch = Stretch)
    {
        var count = sizes.Count;
        if (count == 0) return new NetworkPlan([], 0, 0);
        var (x, y) = (new double[count], new double[count]);

        // The node with the most links begins in the middle, the others follow around it in a spiral.
        var order = Enumerable.Range(0, count).OrderByDescending(i => links.Count(l => l.From == i || l.To == i)).ThenBy(i => i).ToList();
        for (var place = 0; place < count; place++)
        {
            var (radius, angle) = (Distance * 0.6 * Math.Sqrt(place), place * 2.399963);
            (x[order[place]], y[order[place]]) = (radius * Math.Cos(angle), radius * Math.Sin(angle));
        }

        Balance(x, y, links);
        for (var i = 0; i < count; i++) x[i] *= stretch;
        if (!Separate(x, y, sizes)) PutInRows(x, y, sizes);
        return Framed(x, y, sizes, out _, out _);
    }

    /// <summary>Moves everything so that the drawing begins at its edge.</summary>
    /// <param name="left">What was taken from every place, like <paramref name="top"/>.</param>
    private static NetworkPlan Framed(double[] x, double[] y, IReadOnlyList<(double Width, double Height)> sizes, out double left, out double top)
    {
        var (byX, byY) = (sizes.Select((s, i) => x[i] - s.Width / 2).Min() - Edge, sizes.Select((s, i) => y[i] - s.Height / 2).Min() - Edge);
        (left, top) = (byX, byY);
        var boxes = sizes.Select((s, i) => new Box(x[i] - s.Width / 2 - byX, y[i] - s.Height / 2 - byY, s.Width, s.Height)).ToList();
        return new NetworkPlan(boxes, boxes.Max(b => b.Right) + Edge, boxes.Max(b => b.Bottom) + Edge);
    }

    /// <summary>All nodes push each other away, links pull their ends together, and a weak pull to the middle keeps separate parts close.</summary>
    private static void Balance(double[] x, double[] y, IReadOnlyList<(int From, int To)> links)
    {
        var count = x.Length;
        for (var round = 0; round < Rounds; round++)
        {
            var (moveX, moveY) = (new double[count], new double[count]);
            for (var a = 0; a < count; a++)
                for (var b = a + 1; b < count; b++)
                    Push(a, b, d => Distance * Distance / d);
            foreach (var (from, to) in links) Push(from, to, d => -d * d / LinkLength);
            var longest = Distance * 0.6 * (1 - (double)round / Rounds) + 1; // smaller and smaller steps, so that it comes to rest
            for (var i = 0; i < count; i++)
            {
                moveX[i] -= x[i] * PullToMiddle;
                moveY[i] -= y[i] * PullToMiddle;
                var length = Math.Max(1, Math.Sqrt(moveX[i] * moveX[i] + moveY[i] * moveY[i]));
                x[i] += moveX[i] / length * Math.Min(length, longest);
                y[i] += moveY[i] / length * Math.Min(length, longest);
            }

            void Push(int a, int b, Func<double, double> force)
            {
                var (dx, dy) = (x[a] - x[b], y[a] - y[b]);
                var distance = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
                var strength = force(distance);
                (dx, dy) = (dx / distance * strength, dy / distance * strength);
                (moveX[a], moveY[a], moveX[b], moveY[b]) = (moveX[a] + dx, moveY[a] + dy, moveX[b] - dx, moveY[b] - dy);
            }
        }
    }

    /// <summary>Moves nodes that cover each other apart, each time by the shorter way.</summary>
    /// <returns>False when some still do in the end.</returns>
    private static bool Separate(double[] x, double[] y, IReadOnlyList<(double Width, double Height)> sizes)
    {
        for (var round = 0; round < 600; round++)
        {
            var moved = false;
            for (var a = 0; a < x.Length; a++)
                for (var b = a + 1; b < x.Length; b++)
                {
                    var overX = (sizes[a].Width + sizes[b].Width) / 2 + Gap - Math.Abs(x[a] - x[b]);
                    var overY = (sizes[a].Height + sizes[b].Height) / 2 + RowGap - Math.Abs(y[a] - y[b]);
                    if (overX <= 0.01 || overY <= 0.01) continue;
                    moved = true;
                    if (overX < overY) MoveApart(x, a, b, overX / 2 + 0.01);
                    else MoveApart(y, a, b, overY / 2 + 0.01);
                }
            if (!moved) return true;
        }
        return false;

        static void MoveApart(double[] along, int a, int b, double by)
        {
            if (along[a] <= along[b]) by = -by;
            (along[a], along[b]) = (along[a] + by, along[b] - by);
        }
    }

    private static void PutInRows(double[] x, double[] y, IReadOnlyList<(double Width, double Height)> sizes)
    {
        var (width, height) = (sizes.Max(s => s.Width) + Gap, sizes.Max(s => s.Height) + RowGap);
        var perRow = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(sizes.Count * Stretch * height / width)));
        for (var i = 0; i < x.Length; i++) (x[i], y[i]) = (i % perRow * width, i / perRow * height);
    }

    // ---- Words on lines ----

    /// <summary>A place on a line for its words that covers nothing else, as near to the middle as possible.</summary>
    /// <param name="line">Points along the line, evenly from one end to the other.</param>
    /// <returns>Null when there is no room.</returns>
    public static Box? Label(IReadOnlyList<(double X, double Y)> line, double width, double height, IEnumerable<Box> taken)
    {
        var others = taken.ToList();
        var middle = (line.Count - 1) / 2.0;
        foreach (var i in Enumerable.Range(0, line.Count).Where(i => Math.Abs(i - middle) <= line.Count * 0.3).OrderBy(i => Math.Abs(i - middle)))
        {
            var box = new Box(line[i].X - width / 2, line[i].Y - height / 2, width, height);
            if (box.X >= 0 && box.Y >= 0 && !others.Any(o => o.IsNear(box, 2))) return box;
        }
        return null;
    }
}
