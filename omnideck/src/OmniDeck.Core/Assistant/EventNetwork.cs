using System.Globalization;

namespace OmniDeck.Core.Assistant;

/// <summary>An event or a thing in the network.</summary>
/// <param name="Thing">Null for an event.</param>
/// <param name="Influence">The strength of all its ties and the number of platforms that tell it.</param>
/// <param name="Weight">The influence between 0 for the least and 1 for the most influential node. The area of a dot grows with it.</param>
/// <param name="Step">Place in <see cref="EventNetwork.Steps"/>, or null when no time is known. A thing stands among its events; an event without a time never gets one.</param>
/// <param name="Group">Place in <see cref="EventNetwork.Groups"/>, or null for a node without any tie.</param>
public sealed record NetworkNode(string Id, string Name, MapThing? Thing, EventTime? Time, string Detail, IReadOnlyList<int> Sources, int Influence, double Weight, int? Step, int? Group);

/// <summary>All links between the same two nodes.</summary>
/// <param name="ToFirst">One of the links leads to the first node, <paramref name="ToSecond"/> to the second.</param>
/// <param name="Strength">How many times a platform states one of the links.</param>
public sealed record NetworkTie(int First, int Second, bool ToFirst, bool ToSecond, int Strength, IReadOnlyList<MapLink> Links);

/// <summary>
/// The numbers behind the drawing of a network, as in maps of scientific literature: the size of a node is its total link strength, the
/// width of a line the strength of the tie, the colour the time, and nodes that belong together form a group. All of it is counted by
/// the program from the answer of the AI. The same answer always gives the same network.
/// </summary>
/// <param name="Nodes">The events in the order of time, then the things.</param>
/// <param name="Steps">The times of the events, the earliest first, as short texts. Several times share a step when there are many.</param>
/// <param name="Groups">Names of the groups, the most influential first. A group is called after its most influential thing.</param>
public sealed record EventNetwork(IReadOnlyList<NetworkNode> Nodes, IReadOnlyList<NetworkTie> Ties, IReadOnlyList<string> Steps, IReadOnlyList<string> Groups)
{
    /// <summary>The time of the first event as a short text, and of the last one. Empty when no time is known.</summary>
    public string Earliest { get; init; } = "";
    public string Latest { get; init; } = "";

    /// <summary>Stands between the two ends of a step that holds several times.</summary>
    public const string Until = " – ";

    /// <summary>More columns could not be read next to each other.</summary>
    internal const int MostSteps = 7;

    public static EventNetwork Of(EventMap map)
    {
        var events = EventTrend.InOrder(map.Events);
        List<(string Id, string Name, MapThing? Thing, EventTime? Time, string Detail, IReadOnlyList<int> Sources)> all =
        [
            .. events.Select(e => (e.Id, e.Title, (MapThing?)null, e.Time, e.Detail, e.Sources)),
            .. map.Things.Select(t => (t.Id, t.Name, (MapThing?)t, (EventTime?)null, t.Detail, t.Sources)),
        ];
        int PlaceOf(string id) => all.FindIndex(n => EventMap.Same(n.Id, id));

        List<NetworkTie> ties = [.. map.Links.Select(l => (Link: l, From: PlaceOf(l.From), To: PlaceOf(l.To)))
            .GroupBy(l => (First: Math.Min(l.From, l.To), Second: Math.Max(l.From, l.To)))
            .Select(g => new NetworkTie(g.Key.First, g.Key.Second, g.Any(l => l.To == g.Key.First), g.Any(l => l.To == g.Key.Second),
                g.Sum(l => l.Link.Sources.Count), [.. g.Select(l => l.Link)]))];

        var influence = all.Select((n, i) => n.Sources.Count + ties.Where(t => t.First == i || t.Second == i).Sum(t => t.Strength)).ToList();
        var (least, most) = influence.Count == 0 ? (0, 0) : (influence.Min(), influence.Max());
        var (steps, stepOf, earliest, latest) = StepsOf(events);
        var step = Spread(all.Count, events.Count, stepOf, ties);
        var group = GroupsOf(all.Count, ties, influence);
        List<string> names = [.. Enumerable.Range(0, group.Max(g => g + 1) ?? 0).Select(g =>
            all[Enumerable.Range(0, all.Count).Where(i => group[i] == g).OrderBy(i => all[i].Thing is null).ThenByDescending(i => influence[i]).First()].Name)];
        return new EventNetwork(
            [.. all.Select((n, i) => new NetworkNode(n.Id, n.Name, n.Thing, n.Time, n.Detail, n.Sources, influence[i], most == least ? 0.5 : (double)(influence[i] - least) / (most - least), step[i], group[i]))],
            ties, steps, names) { Earliest = earliest, Latest = latest };
    }

    // ---- Time ----

    /// <param name="events">In the order of time.</param>
    /// <returns>The texts of the steps, the step of each event with a known time, and the first and the last time.</returns>
    private static (IReadOnlyList<string> Steps, List<int> StepOf, string Earliest, string Latest) StepsOf(IReadOnlyList<MapEvent> events)
    {
        var times = events.Where(e => e.Time is not null).Select(e => e.Time!).ToList();
        if (times.Count == 0) return ([], [], "", "");
        var unit = EventTrend.Of(events).Unit;
        var hasYears = times[0].Start.Year != times[^1].Start.Year;
        var texts = times.Select(Text).ToList();
        var different = texts.Distinct().ToList(); // still in the order of time
        var count = Math.Min(MostSteps, different.Count);
        var steps = Enumerable.Range(0, count).Select(s =>
        {
            var inside = different.Where((_, i) => i * count / different.Count == s).ToList();
            return inside.Count == 1 ? inside[0] : inside[0] + Until + inside[^1];
        }).ToList();
        return (steps, texts.ConvertAll(t => different.IndexOf(t) * count / different.Count), different[0], different[^1]);

        // Never more exact than the time is known: a day stays a day in a diagram of hours.
        string Text(EventTime time) => time.Start.ToString(
            time.Precision switch
            {
                TimePrecision.Year => "yyyy",
                TimePrecision.Month => "yyyy-MM",
                TimePrecision.Minute when unit == TrendUnit.Hour => hasYears ? "yyyy-MM-dd HH:mm" : "MM-dd HH:mm",
                _ => unit switch { TrendUnit.Year => "yyyy", TrendUnit.Month => "yyyy-MM", _ => hasYears ? "yyyy-MM-dd" : "MM-dd" },
            }, CultureInfo.InvariantCulture);
    }

    /// <summary>Gives every thing the middle of the steps of its neighbours, the strong ones counting more. Neighbours of neighbours follow.
    /// Events without a time stay without a step and pass none on, because that would be a guess.</summary>
    /// <param name="events">Number of events. They are the first nodes, and the things follow.</param>
    /// <param name="known">Of the events with a time, which are the first of all.</param>
    private static List<int?> Spread(int count, int events, List<int> known, List<NetworkTie> ties)
    {
        List<int?> steps = [.. known.Select(s => (int?)s), .. Enumerable.Repeat((int?)null, count - known.Count)];
        for (var changed = true; changed;)
        {
            var before = steps.ToList();
            for (var i = events; i < count; i++)
            {
                if (before[i] is not null) continue;
                var near = ties.Where(t => t.First == i || t.Second == i).Select(t => (Step: before[t.First == i ? t.Second : t.First], t.Strength)).Where(n => n.Step is not null).ToList();
                if (near.Count > 0) steps[i] = (int)Math.Round((double)near.Sum(n => n.Step!.Value * n.Strength) / near.Sum(n => n.Strength), MidpointRounding.AwayFromZero);
            }
            changed = !steps.SequenceEqual(before);
        }
        return steps;
    }

    // ---- Groups ----

    /// <summary>
    /// Clusters by modularity, as programs for literature maps find them: every node begins alone, and the two groups whose union
    /// raises the modularity most are joined, until no union raises it.
    /// </summary>
    /// <returns>Numbers in the order of influence. Null for a node without ties.</returns>
    private static List<int?> GroupsOf(int count, List<NetworkTie> ties, List<int> influence)
    {
        var groups = Enumerable.Range(0, count).Where(i => ties.Any(t => t.First == i || t.Second == i)).Select(i => new List<int> { i }).ToList();
        double total = ties.Sum(t => t.Strength);
        double Degree(List<int> group) => ties.Sum(t => t.Strength * ((group.Contains(t.First) ? 1 : 0) + (group.Contains(t.Second) ? 1 : 0)));
        double Between(List<int> a, List<int> b) => ties.Where(t => (a.Contains(t.First) && b.Contains(t.Second)) || (b.Contains(t.First) && a.Contains(t.Second))).Sum(t => t.Strength);
        while (true)
        {
            var degrees = groups.ConvertAll(Degree);
            var best = (Gain: 1e-9, A: -1, B: -1);
            for (var a = 0; a < groups.Count; a++)
                for (var b = a + 1; b < groups.Count; b++)
                {
                    var gain = Between(groups[a], groups[b]) / total - degrees[a] * degrees[b] / (2 * total * total);
                    if (gain > best.Gain + 1e-12) best = (gain, a, b);
                }
            if (best.A < 0) break;
            groups[best.A].AddRange(groups[best.B]);
            groups.RemoveAt(best.B);
        }
        groups = [.. groups.OrderByDescending(g => g.Sum(i => influence[i])).ThenBy(g => g.Min())];
        return [.. Enumerable.Range(0, count).Select(i => groups.FindIndex(g => g.Contains(i)) is >= 0 and var found ? found : (int?)null)];
    }
}
