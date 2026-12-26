using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SubtitleDisplay;
internal static class UiCheck
{
    // The test window is intentionally never shown. WPF can defer arranging its content
    // until it gets a presentation source, so measure the root panel directly.
    public static bool Footer(MainWindow w, Size size)
    {
        var panel = (FrameworkElement)w.Content;
        panel.Measure(size);
        panel.Arrange(new Rect(size));
        panel.UpdateLayout();
        var label = w.AppVersion;
        var p = label.TranslatePoint(new Point(), panel);
        return label.Text == "1.3.1" && label.Visibility == Visibility.Visible &&
               label.ActualWidth > 0 && label.ActualHeight > 0 && p.X >= 0 && p.Y >= 0 &&
               p.X + label.ActualWidth <= size.Width + 0.5 && p.Y + label.ActualHeight <= size.Height + 0.5;
    }
    public static bool Render(MainWindow w, string lang, int tab, string directory)
    {
        bool valid = true;
        var panel = (FrameworkElement)w.Content;
        foreach (var size in new[] { new Size(560, 500), new Size(760, 860) })
        {
            bool inBounds = Footer(w, size);
            var img = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            var backing = new DrawingVisual();
            using (var g = backing.RenderOpen()) g.DrawRectangle(w.Background, null, new Rect(size));
            img.Render(backing);
            img.Render(panel);
            var pixels = new int[img.PixelWidth * img.PixelHeight];
            img.CopyPixels(pixels, img.PixelWidth * 4, 0);
            bool drawn = pixels.Any(pixel => pixel != pixels[0] && (pixel >>> 24) != 0);
            Console.WriteLine($"UI {lang} {tab} {size.Width}x{size.Height} version={w.AppVersion.Text} inBounds={inBounds} drawn={drawn}");
            valid &= inBounds && drawn;
            if (!drawn) continue;
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(img));
            using var output = File.Create(Path.Combine(directory, $"{lang}-{tab}-{size.Width}.png")); encoder.Save(output);
        }
        Console.WriteLine($"UI {lang} {tab} {directory}");
        return valid;
    }
}
