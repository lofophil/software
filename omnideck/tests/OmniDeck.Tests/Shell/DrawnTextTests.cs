using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using OmniDeck.App.Columns;
using OmniDeck.App.Shell;
using OmniDeck.App.Themes;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Shell;

/// <summary>
/// Measures text as it is drawn in the real windows. WPF draws a translucent text colour much paler there than the
/// colour says, and also paler than into a RenderTargetBitmap, so neither of those shows what the user sees.
/// </summary>
[TestClass]
public sealed class DrawnTextTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public Task LightTheme_TextStandsOutAsItIsDrawn(string language) => Check(dark: false, language);

    [TestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public Task DarkTheme_TextStandsOutAsItIsDrawn(string language) => Check(dark: true, language);

    private Task Check(bool dark, string language) => Ui.Run(async () =>
    {
        var app = await TestApp.StartAsync(Surfaces.Seed());
        var results = new List<(double Contrast, string Text)>();
        var (shots, number) = ($"text-{(dark ? "dark" : "light")}-{language}", 0);
        try
        {
            Texts.Apply(language);
            ThemeSwitch.ShowWindows(dark);
            await Surfaces.ForEach(app, async (name, root) =>
            {
                var shot = $"{shots}-{++number:00}";
                var measured = Measure(root, shot).ToList();
                // Menus fade in and colours of buttons change slowly, so wait until the picture stays the same.
                for (var (attempt, before) = (0, new List<(double, string)>()); attempt < 20 && !measured.SequenceEqual(before); attempt++)
                {
                    await Task.Delay(200);
                    (before, measured) = (measured, Measure(root, shot).ToList());
                }
                results.AddRange(measured.Select(r => (r.Contrast, $"{r.Contrast:0.00} {name}: {r.Text}")));
            });
        }
        finally
        {
            await app.CloseAsync();
            Texts.Apply("zh-CN");
            ThemeSwitch.ShowWindows(dark: false);
        }
        foreach (var line in results.OrderBy(r => r.Contrast).Select(r => r.Text).Distinct()) TestContext.WriteLine(line);
        Assert.IsGreaterThan(100, results.Count);
        Assert.AreEqual("", string.Join(Environment.NewLine, results.Where(r => r.Contrast < (IsIcon(r.Text[^1]) ? 3 : 4.5)).Select(r => r.Text).Distinct()));
    });

    /// <summary>The contrast between the background of each text and the strongest pixels of its strokes.</summary>
    private static IEnumerable<(double Contrast, string Text)> Measure(FrameworkElement root, string shot)
    {
        root.UpdateLayout();
        var scale = VisualTreeHelper.GetDpi(root);
        var (picture, corner) = Shots.Capture(root);
        Shots.Write(picture, shot);

        foreach (var element in Ui.Find<FrameworkElement>(root).Where(e => e.IsVisible && e.IsEnabled))
        {
            var text = element switch
            {
                TextBlock block => new TextRange(block.ContentStart, block.ContentEnd).Text,
                TextBox { IsKeyboardFocused: false } box => box.Text,
                _ => "",
            };
            if (string.IsNullOrWhiteSpace(text) || IsLogo(element) || IsHiddenArrow(element)) continue;
            var area = element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
            for (var parent = VisualTreeHelper.GetParent(element); parent is not null && parent != root; parent = VisualTreeHelper.GetParent(parent))
                if (parent is ScrollContentPresenter clip) area.Intersect(clip.TransformToAncestor(root).TransformBounds(new Rect(clip.RenderSize)));
            if (element is TextBox && !area.IsEmpty) area.Inflate(-4, -4); // without the frame
            area.Intersect(new Rect(root.RenderSize));
            if (area.IsEmpty) continue;
            var pixels = new Int32Rect((int)(corner.X + area.X * scale.DpiScaleX), (int)(corner.Y + area.Y * scale.DpiScaleY),
                (int)(area.Width * scale.DpiScaleX), (int)(area.Height * scale.DpiScaleY));
            if (pixels.Width < 4 || pixels.Height < 8) continue; // scrolled out of sight
            var colours = new uint[pixels.Width * pixels.Height];
            picture.CopyPixels(pixels, colours, pixels.Width * 4, 0);

            var background = Luminance(colours.GroupBy(c => c & 0xFFFFFF).MaxBy(g => g.Count())!.Key);
            var strongest = colours.Select(c => Contrast(Luminance(c), background)).OrderDescending().Take(Math.Max(3, text.Length)).Last();
            yield return (strongest, text);
        }
    }

    /// <summary>The theme of Windows draws arrows and crosses with a font. For pictures, 3 : 1 is the usual minimum.</summary>
    private static bool IsIcon(char last) => char.GetUnicodeCategory(last) == System.Globalization.UnicodeCategory.PrivateUse;

    /// <summary>The coloured letter of a site stands for its logo.</summary>
    private static bool IsLogo(DependencyObject element) => VisualTreeHelper.GetParent(element) is SiteTile;

    /// <summary>The theme of Windows shows the arrows of a scroll bar only while the mouse is over the bar. All other text counts, even if it is transparent.</summary>
    private static bool IsHiddenArrow(DependencyObject element)
    {
        while (element is not null and not RepeatButton) element = VisualTreeHelper.GetParent(element);
        return element is RepeatButton { Opacity: 0, TemplatedParent: ScrollBar };
    }

    private static double Contrast(double a, double b) => (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);

    private static double Luminance(uint colour)
    {
        static double Part(uint value)
        {
            var v = (value & 0xFF) / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Part(colour >> 16) + 0.7152 * Part(colour >> 8) + 0.0722 * Part(colour);
    }
}
