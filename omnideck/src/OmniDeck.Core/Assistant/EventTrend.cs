namespace OmniDeck.Core.Assistant;

public enum TrendUnit { Hour, Day, Week, Month, Year }

public enum TrendPlace { Before, Within, After }

/// <summary>One bar of the diagram.</summary>
/// <param name="Place">The bars at the ends can stand for everything before or after.</param>
/// <param name="Start">First moment of the hour, day, week, month or year.</param>
public sealed record TrendBar(TrendPlace Place, DateTime Start, IReadOnlyList<MapEvent> Events);

/// <summary>
/// Events counted over time. The unit follows from the times themselves: the smallest one in which most events fit into the diagram.
/// A few much older or later events are gathered in one bar at the end, so that they do not press the others together.
/// </summary>
/// <param name="Bars">Without gaps between the first and the last; a bar without events is empty.</param>
/// <param name="Vague">Known less exactly than one bar, for example only the month in a diagram of days.</param>
public sealed record EventTrend(TrendUnit Unit, IReadOnlyList<TrendBar> Bars, IReadOnlyList<MapEvent> Vague)
{
    internal const int MostBars = 24;
    private const double Most = 0.6;

    public static EventTrend Of(IEnumerable<MapEvent> events)
    {
        var dated = InOrder(events).Where(e => e.Time is not null).ToList();
        if (dated.Count == 0) return new EventTrend(TrendUnit.Day, [], []);
        var choices = Enum.GetValues<TrendUnit>().Select(unit => (Unit: unit, Window: WindowOf(unit, dated))).ToList();
        var best = choices.Find(c => c.Window.Count >= Most * dated.Count);
        if (best.Window.Count == 0) best = choices.MaxBy(c => c.Window.Count);

        var (unit, (_, first, last)) = best;
        var exact = dated.Where(e => IsExact(e, unit)).ToLookup(e => Number(unit, e.Time!.Start));
        var bars = new List<TrendBar>();
        AddEnd(TrendPlace.Before, first, n => n < first);
        for (var i = first; i <= last; i++) bars.Add(new TrendBar(TrendPlace.Within, StartOf(unit, i), [.. exact[i]]));
        AddEnd(TrendPlace.After, last, n => n > last);
        return new EventTrend(unit, bars, [.. dated.Where(e => !IsExact(e, unit))]);

        void AddEnd(TrendPlace place, long number, Func<long, bool> isThere)
        {
            var there = exact.Where(g => isThere(g.Key)).SelectMany(g => g).ToList();
            if (there.Count > 0) bars.Add(new TrendBar(place, StartOf(unit, number), there));
        }
    }

    /// <summary>The earliest first. Those without a time come last, in the order of the answer.</summary>
    public static IReadOnlyList<MapEvent> InOrder(IEnumerable<MapEvent> events) =>
        [.. events.OrderBy(e => e.Time is null).ThenBy(e => e.Time?.Start).ThenBy(e => e.Time?.Precision)];

    /// <summary>How often each site tells one of the events. Two accounts of one site count once.</summary>
    /// <param name="siteOf">The site of each place in <see cref="Findings.Sources"/>.</param>
    public static IReadOnlyDictionary<string, int> Mentions(IEnumerable<MapEvent> events, IReadOnlyList<string> siteOf) =>
        events.SelectMany(e => e.Sources.Select(s => siteOf[s]).Distinct()).CountBy(site => site).ToDictionary();

    private static bool IsExact(MapEvent e, TrendUnit unit) => e.Time!.Precision >= unit switch
    {
        TrendUnit.Hour => TimePrecision.Minute,
        TrendUnit.Day or TrendUnit.Week => TimePrecision.Day,
        TrendUnit.Month => TimePrecision.Month,
        _ => TimePrecision.Year,
    };

    /// <summary>The stretch of at most <see cref="MostBars"/> bars that holds most events; of several, the latest one.</summary>
    private static (int Count, long First, long Last) WindowOf(TrendUnit unit, List<MapEvent> dated)
    {
        var numbers = dated.Where(e => IsExact(e, unit)).Select(e => Number(unit, e.Time!.Start)).Order().ToList();
        var best = (Count: 0, First: 0L, Last: 0L);
        foreach (var first in numbers.Distinct())
        {
            var inside = numbers.Where(n => n >= first && n < first + MostBars).ToList();
            if (inside.Count >= best.Count) best = (inside.Count, first, inside[^1]);
        }
        return best;
    }

    /// <summary>Numbers the hours, days, weeks, months or years. The first day of the calendar is a Monday.</summary>
    private static long Number(TrendUnit unit, DateTime time) => unit switch
    {
        TrendUnit.Hour => time.Ticks / TimeSpan.TicksPerHour,
        TrendUnit.Day => time.Ticks / TimeSpan.TicksPerDay,
        TrendUnit.Week => time.Ticks / TimeSpan.TicksPerDay / 7,
        TrendUnit.Month => time.Year * 12L + time.Month - 1,
        _ => time.Year,
    };

    private static DateTime StartOf(TrendUnit unit, long number) => unit switch
    {
        TrendUnit.Hour => new DateTime(number * TimeSpan.TicksPerHour),
        TrendUnit.Day => new DateTime(number * TimeSpan.TicksPerDay),
        TrendUnit.Week => new DateTime(number * 7 * TimeSpan.TicksPerDay),
        TrendUnit.Month => new DateTime((int)(number / 12), (int)(number % 12) + 1, 1),
        _ => new DateTime((int)number, 1, 1),
    };
}
