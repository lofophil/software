using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using SubtitleDisplay;
using SubtitleDisplay.Obs;

/// <summary>
/// Starts a built program (exe or portable zip) with isolated data, feeds it numbered sentences and watches the real
/// subtitle page in a WebView2 that identifies itself as OBS. Usage: app &lt;exe|zip&gt; &lt;seconds&gt; [desktop]
/// </summary>
internal static class AppCheck
{
    static bool ok = true;
    static void Check(bool value, string name) { Console.WriteLine((value ? "PASS " : "FAIL ") + name); ok &= value; }
    public static int Run(string[] args) => Pump.Run(() => Check(Path.GetFullPath(args[1]), int.Parse(args[2]), args.Contains("desktop")));

    /// <summary>Asks an instance that was started with this data folder to end, the same way the installer does.</summary>
    public static int Exit(string program, string data)
    {
        var info = new ProcessStartInfo(Path.GetFullPath(program), "--exit") { UseShellExecute = false };
        info.Environment["SUBTITLE_DISPLAY_DATA"] = Path.GetFullPath(data);
        using var request = Process.Start(info)!;
        if (request.WaitForExit(10000)) return request.ExitCode;
        Stop(request);
        return 1;
    }

    static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            Check(process.WaitForExit(3000), $"cleanup pid={process.Id}");
        }
        catch (InvalidOperationException) when (process.HasExited) { }
    }

    internal static async Task<T> Stage<T>(string name, Func<Task<T>> start, int limitMs = 15000, TextWriter? diagnostics = null)
    {
        diagnostics ??= Console.Out;
        var elapsed = Stopwatch.StartNew();
        diagnostics.WriteLine($"checkpoint stage={name} start limit_ms={limitMs}");
        // WaitAsync needs a functioning STA. If a native call blocks the
        // dispatcher, terminate only this worker. The supervisor owns its job.
        using var watchdog = new Timer(_ =>
        {
            diagnostics.WriteLine($"FAIL stage={name} dispatcher timeout elapsed_ms={elapsed.ElapsedMilliseconds}");
            Environment.Exit(124);
        }, null, limitMs + 5000, Timeout.Infinite);
        try
        {
            // "stall <stage>" checks this method end to end: no answer at all, or ("!") a blocked dispatcher.
            string? stall = Environment.GetEnvironmentVariable("SUBTITLE_PROBE_STALL");
            if (stall == name + "!") Thread.Sleep(Timeout.Infinite);
            var work = stall == name ? new TaskCompletionSource<T>().Task : start();
            var remaining = limitMs - elapsed.ElapsedMilliseconds;
            if (remaining <= 0) throw new TimeoutException();
            var result = await work.WaitAsync(TimeSpan.FromMilliseconds(remaining));
            diagnostics.WriteLine($"checkpoint stage={name} done elapsed_ms={elapsed.ElapsedMilliseconds}");
            return result;
        }
        catch (Exception e)
        {
            diagnostics.WriteLine($"FAIL stage={name} error={e.GetType().Name} hr=0x{e.HResult:X8} elapsed_ms={elapsed.ElapsedMilliseconds}");
            throw;
        }
    }

    sealed class OverlayPage : IDisposable
    {
        // Shown, but outside every screen and never activated: a hidden window gets no frames, so CapturePreview would wait forever.
        readonly HwndSource window = new(new HwndSourceParameters("OverlayPage")
        {
            WindowStyle = unchecked((int)0x90000000), ExtendedWindowStyle = 0x08000080, PositionX = -20000, PositionY = -20000, Width = 1920, Height = 1080
        });
        CoreWebView2Controller controller = null!;
        public readonly Track English = new(), Chinese = new();
        public string Title = "", TitleOn = "?";
        public int Navigations;
        public bool Connected => Title == TitleOn;
        const string Watch = """
            addEventListener('DOMContentLoaded',()=>{
              const post=()=>chrome.webview.postMessage({title:document.title,on:document.documentElement.dataset.on||'?',
                rows:[...document.querySelectorAll('.block')].map(b=>[b.dataset.role,b.textContent])});
              new MutationObserver(post).observe(document.documentElement,{childList:true,characterData:true,subtree:true});post();
            });
            """;
        public Task FirstLoad { get; private set; } = Task.CompletedTask;
        public async Task Open(string url, string profile)
        {
            var env = await Stage("environment", () => CoreWebView2Environment.CreateAsync(null, profile, new CoreWebView2EnvironmentOptions(
                "--disable-backgrounding-occluded-windows --disable-features=CalculateNativeWinOcclusion")));
            controller = await Stage("controller", () =>
            {
                var options = env.CreateCoreWebView2ControllerOptions(); options.IsInPrivateModeEnabled = true;
                return env.CreateCoreWebView2ControllerAsync(window.Handle, options);
            });
            controller.Bounds = new(0, 0, 1920, 1080);
            controller.DefaultBackgroundColor = System.Drawing.Color.Transparent;
            var web = controller.CoreWebView2;
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            web.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess) return;
                Console.WriteLine($"FAIL stage=first-load status={e.WebErrorStatus}");
                loaded.TrySetException(new InvalidOperationException());
            };
            web.Settings.UserAgent += " OBS/31.0.0";
            web.NavigationStarting += (_, _) => Navigations++;
            web.WebMessageReceived += (_, e) =>
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                var root = doc.RootElement;
                Title = root.GetProperty("title").GetString()!; TitleOn = root.GetProperty("on").GetString()!;
                var rows = root.GetProperty("rows").EnumerateArray().ToDictionary(r => r[0].GetString()!, r => r[1].GetString()!);
                English.Show(Track.Numbers(rows.GetValueOrDefault("en", "")));
                Chinese.Show(Track.Numbers(rows.GetValueOrDefault("tr", "")));
                if (TitleOn != "?") loaded.TrySetResult(true);
            };
            await Stage("watch", () => web.AddScriptToExecuteOnDocumentCreatedAsync(Watch));
            FirstLoad = Stage("first-load", () => { web.Navigate(url); return loaded.Task; });
        }
        /// <summary>Pixels that are not fully transparent: in the whole picture, and in the upper half.</summary>
        public async Task<(int All, int Upper)> Opaque()
        {
            using var png = new MemoryStream();
            await Stage("capture", async () =>
            {
                await controller.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png);
                return true;
            }, 10000);
            png.Position = 0;
            var picture = new FormatConvertedBitmap(BitmapFrame.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad), System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var data = new byte[picture.PixelWidth * picture.PixelHeight * 4];
            picture.CopyPixels(data, picture.PixelWidth * 4, 0);
            int all = 0, upper = 0;
            for (int i = 3; i < data.Length; i += 4) if (data[i] != 0) { all++; if (i < data.Length / 2) upper++; }
            LastPng = png.ToArray(); LastSize = $"{picture.PixelWidth}x{picture.PixelHeight}";
            return (all, upper);
        }
        public byte[] LastPng = Array.Empty<byte>();
        string LastSize = "";
        /// <summary>The page shows nothing at all. A failing picture (synthetic text only) is kept for inspection.</summary>
        public async Task Blank(string name, string folder)
        {
            var (all, upper) = await Opaque();
            Check(all == 0, $"{name}: opaque pixels={all}, upper half={upper}, picture={LastSize}, visible sentences={English.Visible + Chinese.Visible}");
            if (all != 0) File.WriteAllBytes(Path.Combine(folder, $"not-blank-{Environment.ProcessId}-{Clock.Now:0}.png"), LastPng);
        }
        public void Dispose()
        {
            using var watchdog = new Timer(_ =>
            {
                Console.WriteLine("FAIL stage=controller-close timeout");
                Environment.Exit(124);
            }, null, 5000, Timeout.Infinite);
            try { controller?.Close(); } finally { window.Dispose(); }
        }
    }

    /// <summary>
    /// Opens the empty subtitle page again and again, each time in a new browser, and takes pictures from the first moment on.
    /// Shows whether an opaque picture comes from the page or from the browser before its first frame. Usage: blank &lt;rounds&gt;
    /// </summary>
    public static int Blank(int rounds) => Pump.Run(async () =>
    {
        string root = AppSettings.DataDirectory;
        Scene empty = new(new(), new(), Style.Read(new(), new()), 0, 2, 2);
        using var hub = new FrameHub(empty);
        int port = Port();
        await using var host = new ObsHost(new(System.Net.IPAddress.Loopback, port), hub);
        await host.Start();
        for (int round = 0; round < rounds; round++)
        {
            Console.WriteLine($"checkpoint blank round={round + 1}/{rounds}");
            using var view = new OverlayPage();
            var sw = Stopwatch.StartNew();
            await view.Open(host.Endpoint.Url(), Path.Combine(root, "profile-" + round));
            var log = new List<string>();
            foreach (int at in new[] { 0, 100, 300, 700, 1500, 3000 })
            {
                await Task.Delay(Math.Max(0, at - (int)sw.ElapsedMilliseconds));
                if (view.FirstLoad.IsFaulted) await view.FirstLoad;
                long taken = sw.ElapsedMilliseconds;
                var (all, _) = await view.Opaque();
                log.Add($"{taken}ms{(view.Connected ? "+" : "-")}:{all}");
                if (all != 0 && view.Connected) File.WriteAllBytes(Path.Combine(root, $"opaque-{round}-{taken}.png"), view.LastPng);
                ok &= all == 0 || !view.Connected;
            }
            // Retain the original captures before DOM readiness as well.
            await view.FirstLoad;
            Check(await Pump.Until(() => view.Connected, 5000) >= 0, "blank page connected");
            await view.Blank("connected blank page", root);
            Console.WriteLine(string.Join(" ", log));
        }
        return ok;
    });

    /// <summary>
    /// Delay samples from the arrival of the words to the drawn page, in the real page and the real layout. Narrow output
    /// (30 %), so that single words and one or two added rows alternate. Prints timing.csv for tests/Compare/compare.py.
    /// Usage: latency &lt;rows&gt; local|coded [samples]. "coded" is the handler for LAN with an access code, on loopback.
    /// </summary>
    public static int Latency(int rows, bool coded, int samples) => Pump.Run(async () =>
    {
        string root = AppSettings.DataDirectory;
        TimingTrace.Enabled = true;
        Scene scene = new(new(), new(), Style.Read(new(), new() { WidthPct = 30 }), 0, rows, 2);
        using var hub = new FrameHub(scene);
        await using var host = new ObsHost(new(System.Net.IPAddress.Loopback, Port(), 32, coded ? SecretBox.Generate() : null), hub);
        await host.Start();
        using (var view = new OverlayPage())
        {
            await view.Open(host.Endpoint.Url(true), Path.Combine(root, "profile"));
            await view.FirstLoad;
            if (await Pump.Until(() => view.Connected, 5000) < 0) return false;
            await Task.Delay(500);
            var random = new Random(7);
            long number = 0;
            string[] text = { "", "" };
            int[] segment = { 1, 1 };
            for (int i = 0; i < samples; i++)
            {
                // English in words, Chinese in characters; steps from one word to a grown row and two more.
                int side = i % 2, add = random.Next(4) switch { 0 => 1, 1 => 3, 2 => side == 0 ? 6 : 13, _ => side == 0 ? 9 : 25 };
                if (text[side].Length > 400) { text[side] = ""; segment[side]++; add = 1; }
                for (int k = 0; k < add; k++) text[side] += side == 0 ? (text[side] == "" ? "" : " ") + "reading"[..random.Next(2, 7)] : ((char)('一' + random.Next(400))).ToString();
                double now = Clock.Now;
                TimingTrace.Received(++number, now);
                var cue = new SubtitleDisplay.Captions.Cue(text[side], segment[side], 0, now + 5000, number, side == 0 ? "en-US" : "zh-Hans");
                hub.Post(scene = side == 0 ? scene with { En = cue } : scene with { Tr = cue });
                await Task.Delay(random.Next(120, 260));
            }
            await Task.Delay(500);
        }
        await host.DisposeAsync(); await Task.Delay(200);
        await TimingTrace.FlushAsync();
        Console.WriteLine(Path.Combine(AppSettings.LocalDataDirectory, "timing.csv"));
        return true;
    });

    static readonly List<Mutex> held = new();
    /// <summary>A free port that no other check running at the same time can pick.</summary>
    static int Port()
    {
        for (int port = 28200; port < 28300; port++)
        {
            var mine = new Mutex(true, "SubtitleDisplay.Tests.Port" + port, out bool created);
            if (created && PortPicker.Available(port)) { held.Add(mine); return port; }
            mine.Dispose();
        }
        throw new InvalidOperationException("no free test port");
    }

    static string Machine(string exe)
    {
        using var r = new BinaryReader(File.OpenRead(exe));
        r.BaseStream.Position = 0x3C; r.BaseStream.Position = r.ReadInt32() + 4;
        return "0x" + r.ReadUInt16().ToString("x");
    }

    static async Task<bool> Check(string program, int seconds, bool desktop)
    {
        string root = AppSettings.DataDirectory, data = Path.Combine(root, "data");
        Directory.CreateDirectory(data);
        if (program.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            string folder = Path.Combine(root, "测试 解压");
            ZipFile.ExtractToDirectory(program, folder);
            program = Path.Combine(folder, "SubtitleDisplay.exe");
        }
        Console.WriteLine($"program {FileVersionInfo.GetVersionInfo(program).FileVersion} machine={Machine(program)} desktop={desktop} hold={seconds}s");
        await using var mock = await MockService.Start();
        int port = Port();
        File.WriteAllText(Path.Combine(data, "settings.json"), JsonSerializer.Serialize(new { Enabled = desktop, RoomCode = "TEST01", RoomSource = "Manual", TrayTipShown = true, UiLanguage = "zh" }));
        File.WriteAllText(Path.Combine(data, "obs.json"), JsonSerializer.Serialize(new { ObsEnabled = true, Port = port }));
        string url = $"http://127.0.0.1:{port}/overlay";

        Process Launch(string arguments)
        {
            var info = new ProcessStartInfo(program, arguments) { UseShellExecute = false, WorkingDirectory = data };
            info.Environment["SUBTITLE_DISPLAY_DATA"] = data;
            info.Environment["SUBTITLE_DISPLAY_FEED_BASE"] = mock.Url;
            info.Environment["SUBTITLE_DISPLAY_URL_MATCH"] = "127.0.0.1:1";      // never read a real browser page
            return Process.Start(info)!;
        }
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
        async Task<long> Listening()
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 20000)
            {
                try { if ((await http.GetAsync(url)).IsSuccessStatusCode) return sw.ElapsedMilliseconds; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
                await Task.Delay(50);
            }
            return -1;
        }
        async Task<bool> Exit(Process running)
        {
            using var request = Launch("--exit");
            long took = await Pump.Until(() => running.HasExited, 10000);
            if (!request.WaitForExit(1000)) Stop(request);
            Check(took >= 0 && running.ExitCode == 0, $"--exit: ended after {took} ms, exit code {(running.HasExited ? running.ExitCode : -1)}");
            return took >= 0;
        }

        var said = new Dictionary<int, double>();
        int number = 10000 * (1 + port % 9);       // each run has its own numbers, so captions from another run would be noticed
        async Task Speak(double forSeconds, Action? every = null)
        {
            var sw = Stopwatch.StartNew();
            for (int i = 1; sw.Elapsed.TotalSeconds < forSeconds; i++)
            {
                said[++number] = Clock.Now;
                mock.Say(false, $"Zqmarker {number} we are reading together.");
                mock.Say(true, $"合成标记{number}我们今天一起阅读。");
                await Task.Delay(1300);
                if (i % 10 == 0) { await Task.Delay(2200); if (page.English.Visible + page.Chinese.Visible != 0) lingering++; }
                every?.Invoke();
            }
        }
        page = new OverlayPage(); lingering = 0;
        using var ownedPage = page;
        var app = Launch("--tray --timing");
        try
        {
            Console.WriteLine($"checkpoint app pid={app.Id}");
            long started = await Listening();
            Check(started >= 0, $"service answers {started} ms after start");
            if (started < 0) return false;
            var bound = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == port).ToArray();
            Check(bound.Length == 1 && System.Net.IPAddress.IsLoopback(bound[0].Address), "listens on 127.0.0.1 only");
            string launcher = Path.Combine(data, "obs-start.html");      // written by this instance once its own service runs
            Check(File.Exists(launcher) && File.ReadAllText(launcher).Contains($"127.0.0.1:{port}/"), "the answering service belongs to this instance");
            await page.Open(url, Path.Combine(root, "obs-profile"));
            await page.FirstLoad;
            long connected = await Pump.Until(() => page.Connected && mock.Loads(true) > 0, 15000);
            Check(connected >= 0, $"subtitle page connected stage=connection ms={connected} loads={mock.Loads(false)}/{mock.Loads(true)}");
            if (connected < 0) return false;
            await Task.Delay(3000);
            await page.Blank("empty page is fully transparent", root);

            await Speak(4);
            var picture = await page.Opaque();
            Check(picture.All > 0 && picture.Upper == 0, $"captions drawn ({picture.All} px), upper half fully transparent");
            var memory = new List<long>(); double next = 0; var hold = Stopwatch.StartNew(); bool alive = true;
            await Speak(seconds, () =>
            {
                alive &= !app.HasExited;
                if (app.HasExited || hold.Elapsed.TotalSeconds < next) return;
                next = hold.Elapsed.TotalSeconds + 30; app.Refresh(); memory.Add(app.WorkingSet64 / 1048576);
            });
            Check(alive && !app.HasExited, $"kept running {hold.Elapsed.TotalSeconds:0} s, working set MB: {string.Join(" ", memory)}");
            Check(mock.Loads(false) == 1 && mock.Loads(true) == 1, "caption pages never reloaded");

            // normal exit, then a forced end: the page must come back on its own both times
            for (int round = 0; round < 2; round++)
            {
                if (round == 0) { if (!await Exit(app)) return false; }
                else Stop(app);
                long cleared = await Pump.Until(() => page.English.Visible + page.Chinese.Visible == 0, 3500);
                Check(cleared >= 0, "old captions gone after the service ended");
                await page.Blank("disconnected page is fully transparent", root);
                var previous = app;
                app = Launch("--tray --timing"); previous.Dispose();
                Check(await Listening() >= 0, round == 0 ? "restarted after exit" : "restarted after forced end");
                long back = await Pump.Until(() => page.Connected, 6000);
                Check(back is >= 0 and <= 5000, $"page reconnected {back} ms after the service returned");
                int loads = mock.Loads(true);
                await Pump.Until(() => mock.Loads(true) > loads, 8000);
                await Task.Delay(1500);
                await Speak(5);
            }
            Check(page.Navigations == 1, "page was never reloaded");
            await Task.Delay(300);
            await Exit(app);

            foreach (var (name, track) in new[] { ("English", page.English), ("Chinese", page.Chinese) })
            {
                int missing = said.Keys.Count(n => !track.Seen.ContainsKey(n));
                var delay = said.Where(p => track.Seen.ContainsKey(p.Key)).Select(p => track.Seen[p.Key] - p.Value).Order().ToArray();
                int foreign = track.Seen.Keys.Count(n => !said.ContainsKey(n));
                Check(missing + foreign + track.Repeats + track.Disorder == 0, $"{name}: said={said.Count} missing={missing} foreign={foreign} repeats={track.Repeats} disorder={track.Disorder}");
                Check(delay.Length > 0 && delay[0] >= 0 && delay[^1] <= 300,$"{name}: mock page to subtitle page, max={delay[^1]:0.0} ms median={delay[delay.Length / 2]:0.0} ms n={delay.Length}");
            }
            Check(lingering == 0, "captions hidden after the hold time");
            string timing = File.ReadLines(Path.Combine(data, "timing.csv")).Last();
            Check(double.Parse(timing.Split(',')[3], System.Globalization.CultureInfo.InvariantCulture) is > 0 and <= 300, "--timing after a reconnect (2,n,0,max,median): " + timing);

            // nothing spoken may reach the disk, and the log holds event codes only
            var tokens = new[] { "Zqmarker", "合成标记" }.SelectMany(t => new[] { Encoding.UTF8.GetBytes(t), Encoding.Unicode.GetBytes(t) }).ToArray();
            int files = 0, hits = 0, locked = 0;
            await Task.Delay(1500);
            foreach (string file in Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories))
            {
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var bytes = new byte[stream.Length]; stream.ReadExactly(bytes); files++;
                    if (tokens.Any(t => bytes.AsSpan().IndexOf(t) >= 0)) hits++;
                }
                catch (IOException) { locked++; }
            }
            Check(hits == 0 && files > 0, $"caption text on disk: {hits} of {files} files (unreadable {locked})");
            string log = Path.Combine(data, "log.txt");
            Check(!File.Exists(log) || !File.ReadAllText(log).Contains("TEST01"), "no room code in the log");
            if (File.Exists(log)) Console.WriteLine("log codes: " + string.Join(" ", File.ReadLines(log).Select(l => l.Split(' ')[2]).GroupBy(c => c).Select(g => g.Key + "=" + g.Count())));
        }
        finally
        {
            try { if (!app.HasExited) Stop(app); }
            finally { app.Dispose(); }
        }
        return ok;
    }
    static OverlayPage page = null!;
    static int lingering;
}
