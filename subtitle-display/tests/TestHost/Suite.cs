using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using SubtitleDisplay;
using SubtitleDisplay.Network;

/// <summary>Independent parts of the test run, each in its own process with its own data folder, started together.</summary>
internal static class Suite
{
    public static int All()
    {
        string exe = Path.ChangeExtension(typeof(Suite).Assembly.Location, ".exe");
        var parts = new[] { "unit", "overlay-shutdown", "stall watch", "stall watch!" }.Concat(FeedProbe.Names.Select(n => "feed " + n)).ToArray();
        var watch = Stopwatch.StartNew();
        var runs = parts.Select(async part =>
        {
            var info = new ProcessStartInfo(exe, part) { UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEndAsync();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(110));
            try { await process.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) { process.Kill(true); return (part, code: -1, text: await output); }
            return (part, code: process.ExitCode, text: await output);
        }).ToArray();
        Task.WaitAll(runs);
        foreach (var run in runs.Select(r => r.Result)) Console.WriteLine($"== {run.part}: exit {run.code}\n{run.text.TrimEnd()}");
        int failed = runs.Count(r => r.Result.code != 0);
        Console.WriteLine($"SUITE parts={parts.Length} failed={failed} seconds={watch.Elapsed.TotalSeconds:0}");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Compares a folder with a "HASH  relative\path" list: nothing changed, added or removed. Usage: hashes &lt;folder&gt; &lt;list&gt;</summary>
    public static int Hashes(string folder, string list)
    {
        folder = Path.GetFullPath(folder);
        var expected = File.ReadLines(list).Where(l => l.Length > 66 && l[0] != '#').ToDictionary(l => l[66..], l => l[..64], StringComparer.OrdinalIgnoreCase);
        var actual = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).AsParallel().ToDictionary(f => Path.GetRelativePath(folder, f), f =>
        {
            using var stream = File.OpenRead(f);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        }, StringComparer.OrdinalIgnoreCase);
        int changed = expected.Count(e => actual.TryGetValue(e.Key, out var hash) && hash != e.Value), missing = expected.Keys.Except(actual.Keys, StringComparer.OrdinalIgnoreCase).Count(),
            added = actual.Keys.Except(expected.Keys, StringComparer.OrdinalIgnoreCase).Count();
        Console.WriteLine($"listed={expected.Count} found={actual.Count} changed={changed} missing={missing} added={added}");
        return expected.Count > 0 && changed + missing + added == 0 ? 0 : 1;
    }

    /// <summary>The desktop window must survive foreground events that arrive while the program is ending.</summary>
    public static int OverlayShutdown()
    {
        var window = new OverlayWindow(new AppSettings());
        window.Show();
        Dispatcher.CurrentDispatcher.InvokeShutdown();
        var callback = typeof(OverlayWindow).GetMethod("OnForegroundChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            callback.Invoke(window, new object[] { IntPtr.Zero, 3u, IntPtr.Zero, 0, 0, 0u, 0u });
            Console.WriteLine("PASS foreground event after shutdown");
            return 0;
        }
        catch (TargetInvocationException e) { Console.WriteLine("FAIL foreground event after shutdown: " + e.InnerException!.GetType().Name); return 1; }
    }

    /// <summary>Read-only look at this PC's adapters and firewall through the production code. Prints counts only.</summary>
    public static int Network()
    {
        // Rules are matched by program path. Under "dotnet Tests.dll" that would be dotnet.exe and its own rules.
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
        {
            using var self = Process.Start(new ProcessStartInfo(Path.ChangeExtension(typeof(Suite).Assembly.Location, ".exe"), "network") { UseShellExecute = false })!;
            self.WaitForExit(); return self.ExitCode;
        }
        var net = new WindowsNetwork();
        for (int i = 0; i < 3; i++)
        {
            var sw = Stopwatch.StartNew(); var list = net.List(); long listed = sw.ElapsedMilliseconds;
            sw.Restart(); var rule = net.Inspect(28150);
            Console.WriteLine($"adapters={list.Length} private={list.Count(a => a.IsPrivate)} list_ms={listed} rule={rule} inspect_ms={sw.ElapsedMilliseconds}");
        }
        // Rules that name another program do not matter here and are not listed.
        int general = 0;
        dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!)!;
        foreach (dynamic r in policy.Rules)
            if ((int)r.Direction == 1 && ((int)r.Profiles & 2) != 0 && r.Enabled && (int)r.Action == 0 && string.IsNullOrEmpty((string?)r.ApplicationName)) general++;
        Console.WriteLine($"inbound block rules for every program on private networks={general}");
        return 0;
    }
}
