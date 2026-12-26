using System.Windows.Threading;
using SubtitleDisplay.Reader;

/// <summary>
/// The production CaptionFeed on the real Sunflower caption page. Read-only, and prints structure only: no captions and no
/// room code. Not part of the suite, because it needs the internet. Usage: live &lt;room&gt; [seconds]
/// </summary>
internal static class LiveProbe
{
    public static int Run(string room, int seconds) => Pump.Run(async () =>
    {
        Environment.SetEnvironmentVariable("SUBTITLE_DISPLAY_FEED_BASE", null);
        using var feed = new CaptionFeed(Dispatcher.CurrentDispatcher);
        if (!feed.RuntimeAvailable) { Console.WriteLine("WebView2 runtime is not installed"); return false; }
        _ = feed.StartAsync(room, "zh-Hans");
        var channels = new[] { feed.English, feed.Translation };
        for (int i = 1; i <= seconds; i++)
        {
            await Task.Delay(1000);
            if (i % 5 != 0) continue;
            foreach (var c in channels)
                Console.WriteLine($"{i}s {c.Language} state={c.Policy.State} attempts={c.Policy.Attempts} chars={c.RawText.Length} languages={feed.SourceLanguages.Count}/{feed.TargetLanguages.Count}");
        }
        Console.WriteLine($"site answers the connection check: {feed.SiteAnswers}");
        foreach (var c in channels) Console.WriteLine(c.Language + " " + await c.Describe());
        return true;
    });
}
