namespace OmniDeck.Core.Workspaces;

/// <summary>A rectangle in physical screen pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public PixelRect Intersect(PixelRect other)
    {
        var (x, y) = (Math.Max(X, other.X), Math.Max(Y, other.Y));
        return new PixelRect(x, y, Math.Max(0, Math.Min(Right, other.Right) - x), Math.Max(0, Math.Min(Bottom, other.Bottom) - y));
    }

    public long Area => (long)Width * Height;
}

/// <summary>The part of a screen that windows may use, without the taskbar.</summary>
public sealed record ScreenArea(PixelRect Work, bool Primary);

/// <summary>Decides where windows go, so that none is lost when a screen is removed.</summary>
public static class ScreenRule
{
    public const int TitleHeight = 44;
    public const int MinVisibleWidth = 100;
    public const int MinVisibleHeight = 30;
    private const int Cascade = 32;

    /// <summary>True when enough of the title bar is on one screen to grab it with the mouse.</summary>
    public static bool IsReachable(PixelRect window, IEnumerable<ScreenArea> screens)
    {
        var title = window with { Height = Math.Min(TitleHeight, window.Height) };
        return screens.Any(s => title.Intersect(s.Work) is { Width: >= MinVisibleWidth, Height: >= MinVisibleHeight });
    }

    /// <summary>Returns the window unchanged when it is reachable, otherwise centred on the primary screen.</summary>
    public static PixelRect Fit(PixelRect window, IReadOnlyList<ScreenArea> screens) =>
        screens.Count == 0 || IsReachable(window, screens) ? window : Centre(window, Primary(screens));

    /// <summary>
    /// A place for an additional window: a screen without any OmniDeck window if there is one,
    /// otherwise slightly below and right of the window it was opened from.
    /// </summary>
    public static PixelRect PlaceNew(PixelRect source, IEnumerable<PixelRect> open, IReadOnlyList<ScreenArea> screens)
    {
        if (screens.Count == 0) return source;
        var taken = open.Append(source).Select(w => screens.MaxBy(s => s.Work.Intersect(w).Area)).ToHashSet();
        if (screens.FirstOrDefault(s => !taken.Contains(s)) is { } free) return Centre(source, free.Work);

        var home = screens.MaxBy(s => s.Work.Intersect(source).Area)!.Work;
        var next = source with { X = source.X + Cascade, Y = source.Y + Cascade };
        return next.Right <= home.Right && next.Bottom <= home.Bottom ? next : Centre(source, home);
    }

    private static PixelRect Primary(IReadOnlyList<ScreenArea> screens) => (screens.FirstOrDefault(s => s.Primary) ?? screens[0]).Work;

    private static PixelRect Centre(PixelRect window, PixelRect work)
    {
        var (width, height) = (Math.Min(window.Width, work.Width), Math.Min(window.Height, work.Height));
        return new PixelRect(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height);
    }
}
