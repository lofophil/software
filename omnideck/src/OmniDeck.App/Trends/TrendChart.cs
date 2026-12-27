using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OmniDeck.App.Shell;
using OmniDeck.Core.Assistant;

namespace OmniDeck.App.Trends;

/// <summary>
/// Bars over time. Their height is counted by the program and not by the AI: one for each platform that tells an event. A bar is a
/// button that leads to its first event, and names its numbers for a screen reader.
/// </summary>
public sealed class TrendChart : StackPanel
{
    private const double Lowest = 120, Highest = 420, WidestBar = 44, WidestColumn = 90, LabelWidth = 42;

    /// <summary>
    /// The platforms' own colours are often black or nearly the same, so the bars have colours of their own, in the order of the legend.
    /// They stand out on light and dark. The last one stands for all further platforms.
    /// </summary>
    private static readonly Brush[] Colours = [.. new[]
    {
        "#3B82C4", "#D9822B", "#3A9D63", "#C94F7C", "#8566C7", "#B08D1E", "#259C9C", "#B5543B", "#6C8E2F", "#8A8A8A",
    }.Select(Brush)];

    private readonly List<TextBlock> _labels = [];
    private Grid _bars = new();
    private double _tallest = Lowest; // the highest bar
    private (IReadOnlyList<MapEvent> Events, IReadOnlyList<string> SiteOf) _shown = ([], []);

    public TrendChart() => SizeChanged += (_, _) => FitLabels();

    /// <summary>Raised with the first event of a bar.</summary>
    public event Action<MapEvent>? Chosen;

    /// <summary>The bars that can be chosen. For tests.</summary>
    internal IEnumerable<Button> Buttons => _bars.Children.OfType<Button>();

    private static Brush Brush(string colour)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour));
        brush.Freeze();
        return brush;
    }

    /// <summary>In a larger window the bars grow. Only in steps, so that not every moment of a drag draws them again.</summary>
    /// <param name="room">Height of the place the chart scrolls in.</param>
    public void Follow(double room)
    {
        var tallest = Math.Clamp(Math.Floor((room * 0.5 - 60) / 30) * 30, Lowest, Highest);
        if (tallest == _tallest) return;
        _tallest = tallest;
        if (_shown.Events.Count > 0) Show(_shown.Events, _shown.SiteOf);
    }

    /// <summary>Bars get wider together with their height.</summary>
    private double Size => _tallest / Lowest;

    /// <param name="siteOf">The site of each source of the events.</param>
    public void Show(IReadOnlyList<MapEvent> events, IReadOnlyList<string> siteOf)
    {
        _shown = (events, siteOf);
        Children.Clear();
        _labels.Clear();
        _bars = new Grid();
        var trend = EventTrend.Of(events);
        if (trend.Bars.Count == 0)
        {
            Children.Add(Note(Texts.Get("Trends.NoTimes")));
            return;
        }

        List<string> sites = [.. siteOf.Distinct()];
        var counts = trend.Bars.Select(b => EventTrend.Mentions(b.Events, siteOf)).ToList();
        var most = Math.Max(1, counts.Max(c => c.Values.Sum()));
        Children.Add(Note(Caption(trend)));
        Children.Add(Legend([.. sites.Where(s => counts.Any(c => c.ContainsKey(s)))], sites));

        _bars.Margin = new Thickness(0, 10, 0, 0);
        _bars.RowDefinitions.Add(new RowDefinition());
        _bars.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom };
        line.SetResourceReference(Border.BackgroundProperty, "ControlStrongStrokeColorDefaultBrush");
        Grid.SetColumnSpan(line, trend.Bars.Count);
        _bars.Children.Add(line);
        for (var i = 0; i < trend.Bars.Count; i++)
        {
            _bars.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = WidestColumn * Size });
            var (bar, count) = (trend.Bars[i], counts[i]);
            if (bar.Events.Count > 0) Add(BarButton(bar, trend.Unit, count, sites, _tallest / most), i, 0);
            var label = new TextBlock
            {
                Text = Label(bar, trend.Unit), FontSize = 11, TextAlignment = TextAlignment.Center, Margin = new Thickness(-LabelWidth, 4, -LabelWidth, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            _labels.Add(label);
            Add(label, i, 1);
        }
        Children.Add(_bars);

        if (trend.Vague.Count > 0) Children.Add(Note(Texts.Format("Trends.Vague", trend.Vague.Count)));
        var unknown = events.Count(e => e.Time is null);
        if (unknown > 0) Children.Add(Note(Texts.Format("Trends.Unknown", unknown)));
        FitLabels();

        void Add(UIElement element, int column, int row)
        {
            Grid.SetColumn(element, column);
            Grid.SetRow(element, row);
            _bars.Children.Add(element);
        }
    }

    private static string Caption(EventTrend trend)
    {
        var within = trend.Bars.Where(b => b.Place == TrendPlace.Within).ToList();
        var form = trend.Unit switch { TrendUnit.Year => "yyyy", TrendUnit.Month => "yyyy-MM", TrendUnit.Hour => "yyyy-MM-dd HH:mm", _ => "yyyy-MM-dd" };
        string Day(DateTime time) => time.ToString(form, CultureInfo.InvariantCulture);
        return Texts.Format("Trends.Caption", Day(within[0].Start), Day(within[^1].Start), Texts.Get($"Trends.Unit.{trend.Unit}"));
    }

    private static string Label(TrendBar bar, TrendUnit unit) => bar.Place switch
    {
        TrendPlace.Before => Texts.Get("Trends.Before"),
        TrendPlace.After => Texts.Get("Trends.After"),
        _ => bar.Start.ToString(unit switch { TrendUnit.Year => "yyyy", TrendUnit.Month => "MM\nyyyy", TrendUnit.Hour => "HH:mm\nMM-dd", _ => "MM-dd" }, CultureInfo.InvariantCulture),
    };

    private Button BarButton(TrendBar bar, TrendUnit unit, IReadOnlyDictionary<string, int> count, List<string> sites, double unitHeight)
    {
        var total = count.Values.Sum();
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        stack.Children.Add(new TextBlock { Text = total.ToString(CultureInfo.CurrentCulture), FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) });
        // The first platform of the legend stands at the bottom.
        foreach (var site in sites.Where(count.ContainsKey).Reverse())
            stack.Children.Add(new Border { Height = Math.Max(2, count[site] * unitHeight - 1), Margin = new Thickness(0, 1, 0, 0), Background = ColourOf(sites.IndexOf(site)) });

        var parts = TrendsPanel.Join(sites.Where(count.ContainsKey).Select(s => $"{Texts.SiteName(s)} {count[s]}"));
        var name = Texts.Format("Trends.Bar", Label(bar, unit).Replace('\n', ' '), total, parts);
        var button = new Button
        {
            Content = stack, Width = double.NaN, Height = double.NaN, MaxWidth = WidestBar * Size, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Stretch, ToolTip = name + Environment.NewLine + string.Join(Environment.NewLine, bar.Events.Select(e => e.Title)),
        };
        button.SetResourceReference(StyleProperty, "TrendBar");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => Chosen?.Invoke(bar.Events[0]);
        return button;
    }

    private static Brush ColourOf(int place) => Colours[Math.Min(place, Colours.Length - 1)];

    private static WrapPanel Legend(List<string> shown, List<string> sites)
    {
        var legend = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var site in shown)
            legend.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 16, 0),
                Children =
                {
                    new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(2), Background = ColourOf(sites.IndexOf(site)), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = Texts.SiteName(site), FontSize = 12, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
                },
            });
        return legend;
    }

    private static TextBlock Note(string text)
    {
        var note = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return note;
    }

    /// <summary>Leaves labels out when they would run into each other. The last one always stays.</summary>
    private void FitLabels()
    {
        if (_labels.Count == 0 || ActualWidth <= 0) return;
        var step = Math.Max(1, (int)Math.Ceiling(LabelWidth / (Math.Min(WidestColumn * Size * _labels.Count, ActualWidth) / _labels.Count)));
        for (var i = 0; i < _labels.Count; i++) _labels[i].Visibility = (_labels.Count - 1 - i) % step == 0 ? Visibility.Visible : Visibility.Hidden;
    }
}
