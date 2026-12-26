using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using OmniDeck.Core.Data;
using OmniDeck.Core.Workspaces;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Workspaces;

/// <summary>One line of the measurement.</summary>
/// <param name="Megabytes">Private memory of the program and all its browser processes.</param>
/// <param name="Ticks">Counter of each page. It adds one per second.</param>
/// <param name="Parts">The same memory split by process, in the order of <see cref="LongRun.PartNames"/>.</param>
internal sealed record Sample(double Minute, double Megabytes, int Processes, int[] Ticks, double[] Parts);

/// <summary>
/// AC9: five columns of changing pages stay open for two hours. Passes when no page stops, all pictures were loaded and memory does not keep rising.
/// Writes memory.csv into the folder while it runs. The last line of output is the result; exit code 0 means passed.
/// </summary>
internal static class LongRun
{
    public const string Command = "long";
    private const int Samples = 120;
    private const double AllowedGrowth = 1.10;
    private const string Page = "https://a.omnideck.test/long.html";
    private const int Columns = 5;

    /// <summary>Newest first. True for each picture that was loaded. The newest one is left out, it may still be on its way.</summary>
    private const string LoadedPictures = "[...document.images].slice(1).map(p => p.complete && p.naturalWidth > 0)";

    /// <summary>The program itself, the processes the browser shares between all pages, and the process of each page.</summary>
    internal static readonly string[] PartNames =
        ["app", "browser", "gpu", "helpers", .. Enumerable.Range(1, Columns).Select(i => "web" + i)];

    public static int Run(string folder, double minutes)
    {
        try
        {
            var (problem, summary) = ((string?)null, "");
            Ui.Run(async () => (problem, summary) = await MeasureAsync(folder, minutes), TimeSpan.FromMinutes(minutes + 5)).GetAwaiter().GetResult();
            Console.WriteLine(problem is null ? $"PASS: {summary}" : $"FAIL: {problem} {summary}");
            return problem is null ? 0 : 1;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            Console.WriteLine($"FAIL: stopped early, {e.GetType().Name}");
            return 1;
        }
    }

    private static async Task<(string? Problem, string Summary)> MeasureAsync(string folder, double minutes)
    {
        TestApp.Seed(folder, [.. Enumerable.Range(1, Columns).Select(i => ("a.omnideck.test", "账号 " + i, Page))]);
        var app = await TestApp.StartAsync(folder);
        app.Window.Width = 1760; // room for five columns of the smallest width
        foreach (var view in app.Deck.Views.ToList()) app.Deck.SetWidth(view, DeckColumn.MinWidth);

        var samples = new List<Sample>();
        var clock = Stopwatch.StartNew();
        using (var file = new StreamWriter(Path.Combine(folder, "memory.csv")) { AutoFlush = true })
        {
            file.WriteLine("minute,private_mb,processes,page1,page2,page3,page4,page5," + string.Join(',', PartNames.Select(n => n + "_mb")));
            for (var i = 1; i <= Samples; i++)
            {
                var next = TimeSpan.FromMinutes(minutes * i / Samples) - clock.Elapsed;
                if (next > TimeSpan.Zero) await Task.Delay(next);
                if (app.Deck.Views.FirstOrDefault(v => v.HasFailed || v.Web is null) is { } failed)
                    return ($"column {failed.Column.Id} shows an error after {clock.Elapsed.TotalMinutes:F1} minutes.", "");
                var sample = await MeasureOnceAsync(app, clock.Elapsed.TotalMinutes);
                samples.Add(sample);
                file.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{sample.Minute:F2},{sample.Megabytes:F1},{sample.Processes},{string.Join(',', sample.Ticks)},") + string.Join(',', sample.Parts.Select(p => p.ToString("F1", CultureInfo.InvariantCulture))));
            }
        }

        // Pages without their pictures would need less memory and prove nothing.
        foreach (var view in app.Deck.Views)
        {
            var loaded = JsonSerializer.Deserialize<bool[]>(await app.Js(view, LoadedPictures))!;
            if (loaded.Length == 0 || loaded.Contains(false))
                return ($"column {view.Column.Id} loaded only {loaded.Count(l => l)} of {loaded.Length} pictures.", "");
        }

        // Still usable at the end.
        app.Deck.SetLayout(LayoutKind.Grid);
        app.Deck.ScrollTo(1);
        app.Deck.SetLayout(LayoutKind.Columns);
        foreach (var view in app.Deck.Views)
            if (await app.Js(view, "scrollTo(0, 200); 3 + 4") != "7") return ($"column {view.Column.Id} did not answer at the end.", "");
        await app.CloseAsync();
        return Judge(samples, minutes);
    }

    private static async Task<Sample> MeasureOnceAsync(TestApp app, double minute)
    {
        var parts = new double[PartNames.Length];
        var count = 0;
        foreach (var (id, part) in await ProcessesAsync(app))
        {
            try
            {
                using var process = Process.GetProcessById(id);
                parts[part] += process.PrivateMemorySize64 / 1024.0 / 1024.0;
                count++;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                // A helper process ended between the two calls. The pages are checked separately.
            }
        }
        var ticks = new List<int>();
        foreach (var view in app.Deck.Views) ticks.Add(int.Parse(await app.Js(view, "ticks"), CultureInfo.InvariantCulture));
        return new Sample(minute, parts.Sum(), count, [.. ticks], parts);
    }

    /// <summary>Every process with the index of its name in <see cref="PartNames"/>.</summary>
    private static async Task<Dictionary<int, int>> ProcessesAsync(TestApp app)
    {
        var pages = app.Deck.Views.Select(v => v.Web!.CoreWebView2.FrameId).ToList();
        var found = new Dictionary<int, int> { [Environment.ProcessId] = 0 };
        foreach (var info in await app.Deck.Views[0].Web!.CoreWebView2.Environment.GetProcessExtendedInfosAsync())
        {
            var page = info.AssociatedFrameInfos.Select(f => pages.IndexOf(f.FrameId)).DefaultIfEmpty(-1).Max();
            found.TryAdd(info.ProcessInfo.ProcessId, info.ProcessInfo.Kind switch
            {
                CoreWebView2ProcessKind.Browser => 1,
                CoreWebView2ProcessKind.Gpu => 2,
                CoreWebView2ProcessKind.Renderer when page >= 0 => 4 + page,
                _ => 3,
            });
        }
        return found;
    }

    /// <summary>
    /// The second quarter of the time against the last one: minutes 30 to 60 against 90 to 120 in a run of two hours.
    /// The first quarter does not count, because caches are still filling.
    /// </summary>
    internal static (string? Problem, string Summary) Judge(IReadOnlyList<Sample> samples, double minutes)
    {
        // Pages count once per second. In a short trial run several samples can fall into one second.
        var step = Math.Max(1, (int)Math.Ceiling(3 / (minutes * 60 / samples.Count)));
        for (var page = 0; page < samples[0].Ticks.Length; page++)
            for (var i = step; i < samples.Count; i++)
                if (samples[i].Ticks[page] <= samples[i - step].Ticks[page])
                    return ($"page {page + 1} stood still or was loaded again at minute {samples[i].Minute:F1}.", "");

        var quarter = samples.Count / 4;
        var early = samples.Skip(quarter).Take(quarter).Average(s => s.Megabytes);
        var late = samples.Skip(3 * quarter).Average(s => s.Megabytes);
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"5 columns, {minutes:0.#} minutes, average memory {early:F0} MB in the second quarter and {late:F0} MB in the last ({late / early:P0}, limit {AllowedGrowth:P0}).");
        return (late <= early * AllowedGrowth ? null : "memory kept rising.", summary);
    }
}

[TestClass]
public sealed class LongRunTests
{
    private static List<Sample> Series(Func<int, double> memory, Func<int, int> tick) =>
        [.. Enumerable.Range(1, 120).Select(i => new Sample(i, memory(i), 9, [i, tick(i)], []))];

    /// <summary>Half a minute says nothing about memory, but shows that the long test itself works.</summary>
    [TestMethod]
    public async Task Run_MeasuresFivePagesUntilTheEnd()
    {
        var folder = TestApp.NewFolder();
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "OmniDeck.Tests.exe"))
        {
            ArgumentList = { "--host", folder, LongRun.Command, "0.5" },
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(info)!;
        var output = await process.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(100));
        await process.WaitForExitAsync();

        // Both results are only possible after every column has shown that its pictures were loaded.
        var result = output.TrimEnd().Split('\n')[^1];
        Assert.IsTrue(result.StartsWith("PASS: 5 columns") || result.StartsWith("FAIL: memory kept rising. 5 columns"), output);
        Assert.AreEqual(result.StartsWith("PASS") ? 0 : 1, process.ExitCode);
        var lines = File.ReadAllLines(Path.Combine(folder, "memory.csv"));
        Assert.HasCount(121, lines);
        foreach (var line in lines.Skip(1))
        {
            var values = line.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            Assert.HasCount(8 + LongRun.PartNames.Length, values, line);
            Assert.IsGreaterThan(100, values[1], line);
            Assert.IsTrue(values[8..].Where((_, i) => LongRun.PartNames[i] != "helpers").All(v => v > 1), "a process is missing: " + line);
            Assert.AreEqual(values[1], values[8..].Sum(), 0.6, "the parts are the whole: " + line);
        }
        Console.WriteLine(result);
    }

    [TestMethod]
    public void Judge_AcceptsSteadyMemoryAndIgnoresTheStart() =>
        Assert.IsNull(LongRun.Judge(Series(i => i <= 30 ? 300 + 20 * i : 900 + i % 7, i => i), 120).Problem);

    [TestMethod]
    public void Judge_RefusesRisingMemory() =>
        Assert.AreEqual("memory kept rising.", LongRun.Judge(Series(i => 800 + 3 * i, i => i), 120).Problem);

    [TestMethod]
    public void Judge_RefusesAPageThatStops() =>
        StringAssert.StartsWith(LongRun.Judge(Series(_ => 800, i => Math.Min(i, 70)), 120).Problem, "page 2 stood still");
}
