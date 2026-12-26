using OmniDeck.Core.Data;

namespace OmniDeck.Core.Workspaces;

public enum LayoutKind { Columns, Main, Grid }

/// <summary>Position of one column. A page is a separate system window, so hidden ones must really be hidden.</summary>
public readonly record struct DeckSlot(double X, double Y, double Width, double Height, bool Visible)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

/// <summary>Where a dragged column would go, and the line that shows it.</summary>
public readonly record struct DropTarget(int Index, DeckSlot Marker);

/// <summary>
/// Pure arithmetic of the three layouts. Scrolling always moves by whole units, so nothing ever slides
/// over the side bar: one column in "columns", one stack of two in "main", one grid column in "grid".
/// </summary>
/// <param name="Widths">Saved width of every column, in order. Only "columns" uses the values.</param>
/// <param name="Ratio">Share of the first column in "main".</param>
public sealed record DeckLayout(LayoutKind Kind, IReadOnlyList<double> Widths, double Ratio, double ViewWidth, double ViewHeight)
{
    public const double Gap = 8;
    public const double MarkerSize = 4;
    private const double MinStackWidth = 340;

    private int Count => Widths.Count;

    public static double ClampWidth(double width, double viewWidth) =>
        Math.Clamp(width, DeckColumn.MinWidth, Math.Max(DeckColumn.MinWidth, viewWidth - 2 * Gap));

    /// <summary>How many units there are to scroll through.</summary>
    public int Units => Kind switch
    {
        LayoutKind.Columns => Count,
        LayoutKind.Main => Count / 2, // the first column does not scroll
        _ => (Count + 1) / 2,
    };

    private int UnitOf(int index) => Kind switch
    {
        LayoutKind.Columns => index,
        LayoutKind.Main => Math.Max(0, (index - 1) / 2),
        _ => index / 2,
    };

    private double MainWidth
    {
        get
        {
            var all = Math.Max(0, ViewWidth - 2 * Gap);
            if (Count == 1) return all;
            var most = Math.Max(Math.Min(DeckColumn.MinWidth, all / 2), all - Gap - MinStackWidth);
            return Math.Floor(Math.Clamp(all * Ratio, Math.Min(DeckColumn.MinWidth, most), most));
        }
    }

    private int StacksOnScreen => Math.Clamp((int)((ViewWidth - 2 * Gap - MainWidth) / (MinStackWidth + Gap)), 1, Math.Max(1, Units));

    /// <summary>The first scroll position from which everything after it fits.</summary>
    public int MaxScroll()
    {
        switch (Kind)
        {
            case LayoutKind.Main: return Math.Max(0, Units - StacksOnScreen);
            case LayoutKind.Grid: return Math.Max(0, Units - 2);
        }
        var used = Gap;
        for (var i = Count - 1; i >= 0; i--)
        {
            used += ClampWidth(Widths[i], ViewWidth) + Gap;
            if (used > ViewWidth) return Math.Min(i + 1, Count - 1);
        }
        return 0;
    }

    public DeckSlot[] Compute(int scrollIndex, int? maximized = null)
    {
        var slots = new DeckSlot[Count];
        if (maximized is { } only)
        {
            slots[only] = new DeckSlot(Gap, 0, Math.Max(0, ViewWidth - 2 * Gap), ViewHeight, true);
            return slots;
        }
        if (Count == 0) return slots;
        switch (Kind)
        {
            case LayoutKind.Columns:
                var x = Gap;
                for (var i = 0; i < Count; i++)
                {
                    var width = ClampWidth(Widths[i], ViewWidth);
                    if (i < scrollIndex) continue;
                    slots[i] = new DeckSlot(x, 0, width, ViewHeight, x < ViewWidth);
                    x += width + Gap;
                }
                break;
            case LayoutKind.Main:
                slots[0] = new DeckSlot(Gap, 0, MainWidth, ViewHeight, true);
                Stacks(slots, first: 1, left: slots[0].Right + Gap, StacksOnScreen, scrollIndex);
                break;
            case LayoutKind.Grid:
                Stacks(slots, first: 0, left: Gap, Math.Min(2, Units), scrollIndex);
                break;
        }
        return slots;
    }

    /// <summary>Fills equal stacks of two, top to bottom and then left to right. A single leftover column gets the full height.</summary>
    private void Stacks(DeckSlot[] slots, int first, double left, int onScreen, int scrollIndex)
    {
        var width = Math.Max(0, Math.Floor((ViewWidth - Gap - left - (onScreen - 1) * Gap) / onScreen));
        var half = Math.Max(0, Math.Floor((ViewHeight - Gap) / 2));
        for (var i = first; i < slots.Length; i++)
        {
            var place = (i - first) / 2 - scrollIndex;
            if (place < 0 || place >= onScreen) continue;
            var x = left + place * (width + Gap);
            var lower = (i - first) % 2 == 1;
            var alone = !lower && i == slots.Length - 1;
            slots[i] = lower
                ? new DeckSlot(x, half + Gap, width, Math.Max(0, ViewHeight - half - Gap), true)
                : new DeckSlot(x, 0, width, alone ? ViewHeight : half, true);
        }
    }

    /// <summary>The smallest scroll change that shows column <paramref name="index"/> completely.</summary>
    public int ScrollToShow(int scrollIndex, int index)
    {
        if (index < 0 || (Kind == LayoutKind.Main && index == 0)) return scrollIndex;
        var unit = UnitOf(index);
        if (unit <= scrollIndex) return unit;
        while (scrollIndex < unit && !(Compute(scrollIndex)[index] is { Visible: true } slot && slot.Right <= ViewWidth)) scrollIndex++;
        return scrollIndex;
    }

    /// <summary>
    /// In "columns" the gap right of a column changes its width; in "main" the gap right of the first column
    /// changes the ratio. Returns that column, or -1.
    /// </summary>
    public int ResizeAt(IReadOnlyList<DeckSlot> slots, double x)
    {
        if (Kind == LayoutKind.Grid || (Kind == LayoutKind.Main && Count < 2)) return -1;
        var last = Kind == LayoutKind.Main ? 1 : slots.Count;
        for (var i = 0; i < last; i++)
            if (slots[i].Visible && x >= slots[i].Right && x < slots[i].Right + Gap) return i;
        return -1;
    }

    /// <summary>The ratio that makes the first column this wide.</summary>
    public double RatioFor(double mainWidth) => WorkspaceStore.ClampRatio(mainWidth / Math.Max(1, ViewWidth - 2 * Gap));

    /// <summary>Index = N inserts before column N; the column count means "at the end".</summary>
    public DropTarget DropAt(IReadOnlyList<DeckSlot> slots, double x, double y)
    {
        const double inset = (Gap - MarkerSize) / 2;
        if (Kind == LayoutKind.Columns)
        {
            var index = Count;
            for (var i = Count - 1; i >= 0; i--)
                if (slots[i].Visible && x < slots[i].X + slots[i].Width / 2) index = i;
            var line = index < Count ? slots[index].X - Gap : slots[^1].Right;
            return new DropTarget(index, new DeckSlot(Math.Min(line, ViewWidth - Gap) + inset, 0, MarkerSize, ViewHeight, true));
        }

        var over = Enumerable.Range(0, Count).Where(i => slots[i].Visible).MinBy(i => Distance(slots[i], x, y));
        var target = slots[over];
        // Dropping anywhere on the large column takes its place.
        var after = !(Kind == LayoutKind.Main && over == 0) && y >= target.Y + target.Height / 2;
        var lineY = Math.Clamp(after ? target.Bottom + inset : target.Y - Gap + inset, 0, Math.Max(0, ViewHeight - MarkerSize));
        return new DropTarget(after ? over + 1 : over, new DeckSlot(target.X, lineY, target.Width, MarkerSize, true));
    }

    private static double Distance(DeckSlot s, double x, double y)
    {
        var dx = Math.Max(0, Math.Max(s.X - x, x - s.Right));
        var dy = Math.Max(0, Math.Max(s.Y - y, y - s.Bottom));
        return dx * dx + dy * dy;
    }
}
