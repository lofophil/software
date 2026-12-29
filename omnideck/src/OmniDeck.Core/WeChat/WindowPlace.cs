using System.Text.Json;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.Core.WeChat;

/// <summary>
/// Where the window of WeChat was before OmniDeck moved it. Saved before the first move, so that it can be put back even after
/// OmniDeck was ended by force.
/// </summary>
/// <param name="Handle">Windows uses numbers again, so the process and its start time have to fit too.</param>
/// <param name="Show">1 normal, 2 minimised, 3 maximised.</param>
/// <param name="Normal">Place while it is neither minimised nor maximised, in the coordinates Windows uses for saved places.</param>
/// <param name="Bounds">Place on the screen at that time.</param>
public sealed record WindowPlace(long Handle, int ProcessId, long Started, int Show, int Flags, PixelRect Normal, PixelRect Bounds, bool Topmost)
{
    public string ToText() => JsonSerializer.Serialize(this);

    /// <summary>Null when nothing usable is saved.</summary>
    public static WindowPlace? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            return JsonSerializer.Deserialize<WindowPlace>(text) is { Handle: not 0, ProcessId: not 0, Bounds: { Width: > 0, Height: > 0 } } place ? place : null;
        }
        catch (JsonException)
        {
            return null; // damaged: there is nothing to put back
        }
    }

    /// <summary>The same place, or one that can be reached when its screen is gone.</summary>
    public WindowPlace On(IReadOnlyList<ScreenArea> screens)
    {
        if (Show == 2) // minimised windows stand far outside every screen
            return ScreenRule.Fit(Normal, screens) is var normal && normal == Normal ? this : this with { Normal = normal };
        var bounds = ScreenRule.Fit(Bounds, screens);
        return bounds == Bounds ? this : this with { Bounds = bounds, Normal = bounds };
    }
}
