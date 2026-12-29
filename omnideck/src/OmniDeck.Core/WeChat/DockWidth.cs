namespace OmniDeck.Core.WeChat;

public enum WidthLimit { None, Narrowest, Widest }

/// <summary>
/// How wide the place for WeChat is. The user decides, but WeChat has the last word: it refuses to get narrower than it needs,
/// and it makes itself wider, for example for its search. All widths are independent of the scale of the screen.
/// </summary>
public sealed class DockWidth(double target)
{
    /// <summary>As long as the user has not chosen a width.</summary>
    public const double AtFirst = 560;

    public const double Narrowest = 300;

    /// <summary>Room for one column. The user cannot take it away.</summary>
    public const double RoomForColumns = 336;

    /// <summary>What is left of the columns when WeChat itself needs the room. They can still be scrolled.</summary>
    public const double LeastForColumns = 160;

    private bool _follows; // the last change came from WeChat

    public double Target { get; private set; } = Math.Max(Narrowest, target);

    /// <summary>WeChat has refused to be narrower than this. 0 as long as it has not.</summary>
    public double Minimum { get; private set; }

    public double Least => Math.Max(Narrowest, Minimum);

    /// <param name="room">For the columns and WeChat together.</param>
    /// <param name="panel">Taken by an open side panel.</param>
    public double In(double room, double panel = 0) => Math.Clamp(Target, Least, Widest(room, panel));

    private double Widest(double room, double panel) =>
        Math.Max(Least, room - panel - (_follows ? LeastForColumns : RoomForColumns));

    /// <summary>The user pulls at the edge. Tells whether it cannot go farther.</summary>
    public WidthLimit Choose(double width, double room, double panel = 0)
    {
        _follows = false;
        var widest = Widest(room, panel);
        Target = Math.Clamp(width, Least, widest);
        return width < Least ? WidthLimit.Narrowest : width > widest ? WidthLimit.Widest : WidthLimit.None;
    }

    /// <summary>WeChat has changed its width by itself.</summary>
    public void Follow(double width)
    {
        _follows = true;
        Target = Math.Max(Narrowest, width);
        if (width < Minimum) Minimum = 0;
    }

    /// <summary>WeChat was asked to be narrower and stopped here.</summary>
    public void Refused(double width) => Minimum = width;

    /// <summary>What WeChat needs can have become less, which only shows when it is asked again.</summary>
    public void ForgetMinimum() => Minimum = 0;

    /// <summary>How much wider the window should become, so that the columns keep something. 0 when it is wide enough.</summary>
    public double Missing(double room, double panel = 0) =>
        Math.Max(0, (_follows ? Math.Max(Least, Target) : Least) + LeastForColumns + panel - room);
}
