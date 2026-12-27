using OmniDeck.Core.Data;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.App.Columns;

/// <summary>A line that can be dragged: between upper and lower pages, or between the halves of "grid".</summary>
public enum SplitLine { None, Rows, Grid }

/// <summary>
/// Where the lines inside the "main" and "grid" layouts stand. <see cref="DeckLayout"/> makes equal parts; this moves the lines
/// between them. Pure arithmetic. The line beside the large page of "main" belongs to <see cref="DeckLayout"/>.
/// </summary>
/// <param name="rows">Share of the upper pages. All pairs have the same, so the line goes straight through.</param>
/// <param name="columns">Share of the left half of "grid".</param>
public sealed class DeckSplit(double rows, double columns)
{
    /// <summary>The title and buttons of a column, and some of its page.</summary>
    public const double MinHeight = 160;

    private const double Gap = DeckLayout.Gap;

    public static readonly DeckSplit Even = new(0.5, 0.5);

    public double Rows { get; } = Usable(rows);
    public double Columns { get; } = Usable(columns);

    /// <summary>A damaged value counts as the middle.</summary>
    private static double Usable(double ratio) => double.IsFinite(ratio) ? Math.Clamp(ratio, 0.1, 0.9) : 0.5;

    /// <summary>Changes the slots in place. In "columns" there is nothing to do.</summary>
    public void Apply(LayoutKind layout, DeckSlot[] slots, double viewHeight)
    {
        if (layout == LayoutKind.Columns) return;
        var top = Part(viewHeight - Gap, Rows, MinHeight);
        var halves = layout == LayoutKind.Grid ? Halves(slots) : null;
        for (var i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            if (!slot.Visible) continue;
            if (slot.Y > 0) slot = slot with { Y = top + Gap, Height = Math.Max(0, viewHeight - top - Gap) };
            else if (slot.Height < viewHeight) slot = slot with { Height = top }; // a page alone keeps the full height
            if (halves is var (left, right))
            {
                var width = Part(left.Width + right.Width, Columns, DeckColumn.MinWidth);
                slot = slot.X > left.X
                    ? slot with { X = left.X + width + Gap, Width = left.Width + right.Width - width }
                    : slot with { Width = width };
            }
            slots[i] = slot;
        }
    }

    public static SplitLine LineAt(LayoutKind layout, IReadOnlyList<DeckSlot> slots, double x, double y)
    {
        if (layout == LayoutKind.Columns) return SplitLine.None;
        if (layout == LayoutKind.Grid && Halves(slots) is var (left, right) && x >= left.Right && x < right.X) return SplitLine.Grid;
        return slots.Any(s => IsLower(s) && x >= s.X && x < s.Right && y >= s.Y - Gap && y < s.Y) ? SplitLine.Rows : SplitLine.None;
    }

    /// <summary>The split after a line was dragged by this much from where it stands in <paramref name="slots"/>.</summary>
    public DeckSplit Drag(SplitLine line, IReadOnlyList<DeckSlot> slots, double viewHeight, double dx, double dy)
    {
        if (line == SplitLine.Rows && slots.Any(IsLower))
            return new DeckSplit(Share(slots.First(IsLower).Y - Gap + dy, viewHeight - Gap, MinHeight), Columns);
        if (line == SplitLine.Grid && Halves(slots) is var (left, right))
            return new DeckSplit(Rows, Share(left.Width + dx, left.Width + right.Width, DeckColumn.MinWidth));
        return this;
    }

    private static bool IsLower(DeckSlot slot) => slot.Visible && slot.Y > 0;

    /// <summary>One page of the left and one of the right half, or null when there is only one half.</summary>
    private static (DeckSlot Left, DeckSlot Right)? Halves(IReadOnlyList<DeckSlot> slots)
    {
        var shown = slots.Where(s => s.Visible).ToList();
        if (shown.Count == 0) return null;
        var (left, right) = (shown.MinBy(s => s.X), shown.MaxBy(s => s.X));
        return right.X > left.X ? (left, right) : null;
    }

    private static double Part(double all, double ratio, double least)
    {
        all = Math.Max(0, all);
        return Math.Floor(Limit(all * ratio, all, least));
    }

    private static double Share(double part, double all, double least) => all <= 0 ? 0.5 : Limit(part, all, least) / all;

    /// <summary>Where the smallest size does not fit twice, both parts are equal.</summary>
    private static double Limit(double part, double all, double least)
    {
        least = Math.Min(least, all / 2);
        return Math.Clamp(part, least, all - least);
    }
}
