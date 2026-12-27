using System.Windows;
using System.Windows.Media;

namespace OmniDeck.App.Trends;

/// <summary>
/// Colours and sizes of the network. It has a dark background in both themes, because only there the colours of time can shine from dim
/// to bright. So all colours in it are fixed too. The brighter a colour, the later the time; this also works without telling hues apart.
/// </summary>
internal static class NetworkLook
{
    private const double SmallestDot = 11, LargestDot = 30, ThinnestLine = 1.3, WidestLine = 7.5;

    private static readonly Color[] Scale = [.. new[] { "#8468FF", "#4A90FF", "#22CFE6", "#66F0A2", "#FFE75E" }.Select(ColourOf)];

    /// <summary>For what has no known time.</summary>
    public static readonly Color NoTime = ColourOf("#8FA3C0");

    public static readonly Color Dark = ColourOf("#0A1424");

    /// <summary>From early to late, for the legend.</summary>
    public static readonly Brush TimeScale = Frozen(new LinearGradientBrush(new GradientStopCollection(Scale.Select((c, i) => new GradientStop(c, i / (Scale.Length - 1.0)))), 0));

    /// <param name="steps">Number of steps of time. A single one counts as late.</param>
    public static Color OfStep(int? step, int steps)
    {
        if (step is not { } place) return NoTime;
        var at = (steps < 2 ? 1.0 : (double)place / (steps - 1)) * (Scale.Length - 1);
        var from = Math.Min((int)at, Scale.Length - 2);
        return Mix(Scale[from], Scale[from + 1], at - from);
    }

    /// <summary>The area grows with the weight, not the radius: the eye compares areas.</summary>
    public static double Radius(double weight) => Math.Sqrt(SmallestDot * SmallestDot + weight * (LargestDot * LargestDot - SmallestDot * SmallestDot));

    public static double LineWidth(int strength) => Math.Min(WidestLine, ThinnestLine + 1.4 * (strength - 1));

    public static Color Mix(Color a, Color b, double part)
    {
        byte Between(byte x, byte y) => (byte)Math.Round(x + (y - x) * part);
        return Color.FromArgb(Between(a.A, b.A), Between(a.R, b.R), Between(a.G, b.G), Between(a.B, b.B));
    }

    public static Color Faint(Color colour, byte alpha) => Color.FromArgb(alpha, colour.R, colour.G, colour.B);

    public static Brush Solid(Color colour) => Frozen(new SolidColorBrush(colour));

    /// <summary>Light around a dot. A real blur would be drawn by the processor and make scrolling slow.</summary>
    public static Brush Halo(Color colour) => Frozen(new RadialGradientBrush([new(Faint(colour, 0xB0), 0.3), new(Faint(colour, 0x38), 0.62), new(Faint(colour, 0), 1)]));

    /// <summary>A dot that seems to shine from inside.</summary>
    public static Brush Disc(Color colour) =>
        Frozen(new RadialGradientBrush([new(Mix(colour, Colors.White, 0.55), 0), new(colour, 0.65), new(Mix(colour, Dark, 0.25), 1)]) { GradientOrigin = new Point(0.38, 0.32) });

    private static Color ColourOf(string text) => (Color)ColorConverter.ConvertFromString(text);

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}

/// <summary>What the style NetworkNode draws for one node. An event is a filled dot, everything else a ring.</summary>
/// <param name="Time">Empty when there is none.</param>
internal sealed record NodeLook(string Name, string Time, double Radius, Color Colour, bool IsEvent, Geometry Glyph)
{
    public double Diameter => 2 * Radius;
    public double GlyphSize => Radius * 0.95;
    public Thickness HaloMargin => new(-Radius * 0.9);
    public bool HasTime => Time.Length > 0;
    public Brush Halo => NetworkLook.Halo(Colour);
    public Brush Disc => IsEvent ? NetworkLook.Disc(Colour) : NetworkLook.Solid(NetworkLook.Mix(NetworkLook.Dark, Colour, 0.16));
    public Brush Ring => NetworkLook.Solid(IsEvent ? NetworkLook.Mix(Colour, Colors.White, 0.5) : Colour);
    public Brush Mark => NetworkLook.Solid(IsEvent ? NetworkLook.Dark : Colour);
}
