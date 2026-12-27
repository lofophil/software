namespace OmniDeck.Core.Data;

public enum SoundMode { Auto, Muted, On }

/// <summary>One separate login. <paramref name="Profile"/> names the WebView2 profile that holds its data.</summary>
public sealed record Account(long Id, string Site, string Name, string Profile)
{
    /// <summary>A screen reader reads this for the entry in a list. The profile is internal and must not show up.</summary>
    public override string ToString() => Name;
}

public sealed record Workspace(
    long Id, string Name, int Sort, string Layout, double MainRatio,
    long? ActiveColumnId, long? MaximizedColumnId, int ScrollIndex)
{
    /// <summary>Share of the upper page where two stand one above the other.</summary>
    public double RowRatio { get; init; } = 0.5;

    /// <summary>Share of the left half of the "grid" layout.</summary>
    public double GridRatio { get; init; } = 0.5;
}

public sealed record DeckColumn(
    long Id, long WorkspaceId, long AccountId, string HomeUrl, int Sort,
    double Width, double Zoom, SoundMode Sound, bool KeepAlive)
{
    public const double DefaultWidth = 400;
    public const double MinWidth = 320;
    public const double MinZoom = 0.5;
    public const double MaxZoom = 2.0;

    public static double ClampZoom(double zoom) =>
        double.IsFinite(zoom) ? Math.Clamp(Math.Round(zoom, 2), MinZoom, MaxZoom) : 1.0;

    /// <summary>Automatic columns are silent unless they are the current one.</summary>
    public static bool IsMuted(SoundMode sound, bool isCurrent) =>
        sound == SoundMode.Muted || (sound == SoundMode.Auto && !isCurrent);

    /// <summary>What the toolbar button does: it switches between automatic and always muted.</summary>
    public static SoundMode ToggleMute(SoundMode sound) =>
        sound == SoundMode.Muted ? SoundMode.Auto : SoundMode.Muted;
}
