using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Net.Sockets;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using SubtitleDisplay;
using SubtitleDisplay.Reader;
using SubtitleDisplay.Captions;
using SubtitleDisplay.Network;
using SubtitleDisplay.Obs;
using System.Windows.Threading;

internal partial class Program
{
    static int fails, passed;
    static readonly List<string> results = new();
    static void Check(bool value, string name)
    {
        results.Add((value ? "PASS " : "FAIL ") + name);
        if (value) passed++; else fails++;
    }
    static string only = "";
    static void Group(string name, Action check)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, only)) return;
        try { check(); } catch (Exception e) { Check(false, $"{name} {e.GetType().Name} HRESULT=0x{e.HResult:X8} " + e.StackTrace?.Split('\n').FirstOrDefault()); }
    }
    [STAThread]
    static int Main(string[] args)
    {
        // Each process has its own folder inside the one it was given. Names are short because WebView2 fails beyond
        // 260 characters, and a supervised worker uses the folder that its supervisor has just created.
        var root = Environment.GetEnvironmentVariable("SUBTITLE_DISPLAY_DATA") ?? AppContext.BaseDirectory;
        if (args.Length == 0 || args[0] != "probe-worker") root = Path.Combine(root, "checks-" + Guid.NewGuid().ToString("N")[..8]);
        Environment.SetEnvironmentVariable("SUBTITLE_DISPLAY_DATA", root);
        Directory.CreateDirectory(root);
        Console.OutputEncoding = Encoding.UTF8;
        // These run a dispatcher. An Application object would start the real program on it, so they come first.
        if (args.Length > 0 && args[0] == "all") return Suite.All();
        if (args.Length > 0 && args[0] == "feed") return FeedProbe.Run(args.Length > 1 ? args[1] : "init");
        if (args.Length > 1 && args[0] == "live") return LiveProbe.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 20);
        if (args.Length > 2 && args[0] == "latency") return AppCheck.Latency(int.Parse(args[1]), args[2] == "coded", args.Length > 3 ? int.Parse(args[3]) : 220);
        if (args.Length > 0 && args[0] is "app" or "blank") return ProbeSupervisor.Run(args);
        if (args.Length > 1 && args[0] == "stall") return ProbeSupervisor.Stall(args[1], args[2..]);
        if (args.Length > 1 && args[0] == "probe-worker")
        {
            if (Console.ReadLine() != "start") return 2;
            return args[1] == "app" ? AppCheck.Run(args[1..]) : AppCheck.Blank(int.Parse(args[2]));
        }
        if (args.Length > 0 && args[0] == "network") return Suite.Network();
        if (args.Length > 0 && args[0] == "overlay-grow") return OverlayGrow.Run();
        if (args.Length > 2 && args[0] == "exit") return AppCheck.Exit(args[1], args[2]);
        if (args.Length > 2 && args[0] == "hashes") return Suite.Hashes(args[1], args[2]);
        if (args.Length > 0 && args[0] == "probe") return Probe.Run(args);
        if (args.Contains("ui"))
        {
            // WPF stops drawing, bitmaps included, while the session has no display device (for example a disconnected
            // remote desktop). Must be set before WPF reads it. Test process only, the product keeps the default.
            AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }
        var app = new App(); app.InitializeComponent();
        Loc.Apply("zh");
        if (args.Length > 0 && args[0] == "overlay-shutdown") return Suite.OverlayShutdown();
        if (args.Length > 0 && args[0] == "serve") return TestFeed.Run().GetAwaiter().GetResult();
        bool components = args.Contains("components");
        if (args.Length > 1 && args[0] == "unit") only = args[1];     // part of the groups, by name
        Group("scroll", Scroll); Group("source", Source); Group("normalize", Normalize); Group("config", Config);
        Group("partial rows", PartialRows);
        Group("row pace", RowPace);
        Group("rejoin", Rejoin);
        Group("rejoin baselines", RejoinBaselines);
        Group("rejoin evidence", RejoinEvidence);
        Group("slow page", SlowState);
        Group("page address", PageAddress);
        Group("silent channel", SilentChannel);
        Group("stopped network", StoppedNetwork);
        Group("paint receipts", () => PaintReceipts().GetAwaiter().GetResult());
        Group("receipt ranges", () => ReceiptRanges().GetAwaiter().GetResult());
        Group("last row", () => LastRowArrival().GetAwaiter().GetResult());
        Group("failure order", () => FailureOrder().GetAwaiter().GetResult());
        Group("probe limits", ProbeLimits);
        if (components) Console.WriteLine("COMPONENTS ONLY. Run the default suite separately for CurrentUser DPAPI, shutdown and the WebView2 cases.");
        else Group("DPAPI", ProtectedSettings);
        Group("recovery", RecoveryChecks);
        Group("UI contrast", ContrastChecks);
        Group("guards", Guard);
        Group("web", () => Web().GetAwaiter().GetResult());
        Group("coded", () => Coded().GetAwaiter().GetResult());
        Group("controller", () => Controller().GetAwaiter().GetResult());
        Environment.SetEnvironmentVariable("SUBTITLE_DISPLAY_DATA", Path.Combine(root, "buttons"));
        Group("failure buttons", FailureButtons);
        Group("withdraw warning", WithdrawWarning);
        Environment.SetEnvironmentVariable("SUBTITLE_DISPLAY_DATA", Path.Combine(root, "room"));
        Group("room typing", RoomTyping);
        Environment.SetEnvironmentVariable("SUBTITLE_DISPLAY_DATA", Path.Combine(root, "assistive"));
        Group("assistive technology", Assistive);
        Group("tray text", TrayText);
        Group("more rows", MoreRows);
        Environment.SetEnvironmentVariable("SUBTITLE_DISPLAY_DATA", Path.Combine(root, "lan-choice"));
        Group("LAN choice", LanChoice);
        if (!components)
        {
            Environment.SetEnvironmentVariable("SUBTITLE_DISPLAY_DATA", Path.Combine(root, "lan-saved"));
            Group("LAN saved", LanSaved);
            Environment.SetEnvironmentVariable("SUBTITLE_DISPLAY_DATA", Path.Combine(root, "withdraw"));
            Group("withdraw", () => Withdraw().GetAwaiter().GetResult());
        }
        Environment.SetEnvironmentVariable("SUBTITLE_DISPLAY_DATA", Path.Combine(root, "fresh"));
        Group("window", () =>
        {
            var window = new MainWindow();
            var data = (AppSettings)window.DataContext;
            window.RoomBox.Text = "ABC123";
            typeof(MainWindow).GetMethod("CommitRoom", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(window, null);
            typeof(MainWindow).GetMethod("DetectRoom", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(window, new object[] { "https://app.sunflowerai.io/speaker/XYZ789" });
            Check(data.RoomCode == "ABC123" && data.RoomSource == RoomSource.Manual, "AC6.3 UI");
            data.RoomCode = ""; window.RoomBox.Text = ""; data.RoomSource = RoomSource.Auto;

            foreach (var lang in new[] { "en", "zh" })
            {
                ((AppSettings)window.DataContext).UiLanguage = lang;
                for (int i = 0; i < 4; i++)
                {
                    window.Tabs.SelectedIndex = i; window.Measure(new Size(560, 500)); window.Arrange(new Rect(0, 0, 560, 500)); window.UpdateLayout();
                    if (args.Contains("ui")) Check(UiCheck.Render(window, lang, i, root), $"UI pixels {lang} {i}");
                    Check(window.Tabs.SelectedIndex == i, $"WPF {lang} {i}");
                    foreach (var size in new[] { new Size(560, 500), new Size(760, 860) })
                        Check(UiCheck.Footer(window, size), $"AT7-03 version footer {lang} {i} {size.Width}x{size.Height}");
                }
            }
            Check(!window.ObsSwitch.IsChecked!.Value, "fresh output off");
            Check(data.ScreenDeviceName != "" && data.TranslationLang == "zh-Hans", "WPF retained fields");
        });
        string report = JsonSerializer.Serialize(new { scope = only != "" ? "unit " + only : components ? "components" : "unit", passed, failed = fails, results });
        Console.WriteLine(report);
        if (only == "") File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "checks.json"), report);
        return fails == 0 && passed > 0 ? 0 : 1;
    }
    static void Scroll()
    {
        foreach (int max in new[] { 1, 2, 3, 4 }) foreach (int n in new[] { 1, 2, 3, 5, 10, 11, 50 })
            {
                var s = new CaptionStream { MaxLines = max, Wrap = t => t.Select((_, i) => (i, 1)).ToList() };
                var cue = new Cue(new string('x', n - 1) + "z", 1, 0, 2000);
                s.Tick(cue, 0);
                bool instant = n > Math.Max(max, 2) || s.VisibleLines.Last() == "z";
                var seen = new HashSet<long>();
                for (int i = 0; i <= 500; i += 10) { s.Tick(cue, i); foreach (var r in s.Rows()) seen.Add(r.Id); }
                bool latest = s.VisibleLines.Last() == "z" && s.VisibleLines.Count <= max && (n > 10 || max == 1 && n == 2 || seen.Count == n);
                s.Invalidate(); s.Tick(cue, 1999); bool live = s.VisibleLines.Any();
                s.Tick(cue, 2000);
                Check(instant && latest && live && !s.VisibleLines.Any(), $"AC6.1 max={max} batch={n}");
            }
        var roll = new CaptionStream { Wrap = t => t.Select((_, i) => (i, 1)).ToList() };
        bool good = true;
        for (int i = 1; i <= 1000; i++)
        {
            roll.Tick(new Cue(new string('a', i), 1, 0, 300 * i + 2000), i * 300);
            good &= roll.Rows().Last().Id == i - 1;
        }
        Check(good, "5 min simulated at 300ms");
        var unicode = TextUtil.Wrap("👍🏽a", 1, x => x.Length);
        Check(unicode.Count == 2 && unicode[0].Length == 4, "grapheme");
    }
    static void Source()
    {
        var policy = new JoinPolicy(); policy.Navigate(0); policy.Joined(8000); policy.Lost(9000);
        Check(!policy.Due(13999) && policy.Due(14000), "AC6.2 reconnect");
        foreach (var mode in Enum.GetValues<DisplayMode>()) for (int i = 0; i < 4; i++)
            {
                var choice = SourceChoice.Decide(mode, (i & 1) > 0, (i & 2) > 0, true);
                Check(choice.Healthy == (mode == DisplayMode.Both ? i == 3 : mode == DisplayMode.English ? (i & 1) > 0 : (i & 2) > 0) && choice.Browser == !(choice.English || choice.Translation), $"AC6.2 {mode} {i}");
            }
        var s = new AppSettings { RoomSource = RoomSource.Manual, RoomCode = "ABC123" };
        var detected = RoomUrl.Parse("https://app.sunflowerai.io/speaker/xyz789");
        Check(detected == "XYZ789" && RoomUrl.Resolve(s, detected, false) == "ABC123", "AC6.3 manual");
        Check(RoomUrl.Parse("https://app.sunflowerai.io.invalid/speaker/ABC") == null && RoomUrl.Parse("http://app.sunflowerai.io/speaker/ABC") == null &&
            !RoomUrl.Valid("AA") && RoomUrl.Valid("abc") && RoomUrl.Valid(new string('Z', 16)) && !RoomUrl.Valid(new string('Z', 17)), "room boundary");
        policy = new(); policy.Navigate(0); policy.Progress(9000);
        Check(!policy.Due(10000) && policy.State == ChannelState.Joining, "progress");
        policy.Joined(15000); policy.Navigate(16000); policy.Due(36000);
        Check(policy.State == ChannelState.Joining, "learn J");
        policy = new(); policy.Navigate(0); policy.Text(0, true); policy.Text(501, true);
        Check(policy.Live && !policy.Due(65000), "T8 assumed");
        policy = new(); policy.Navigate(0); policy.Due(10000); Check(policy.Due(11000), "T7 retry"); policy.Navigate(11000);
        Check(!policy.Due(26000) && policy.State == ChannelState.Joining, "T7 15s");
        policy.Failed(26000); Check(policy.Due(27000), "failure retry policy");
    }
    static void Normalize()
    {
        foreach (bool cn in new[] { false, true }) foreach (int repeat in new[] { 1, 30 })
            {
                string head = string.Concat(Enumerable.Repeat(cn ? "旧句已经说完。" : "Old sentence. ", repeat));
                var anchor = cn ? "这是保留下来的锚点。" : "Keep this anchor. ";
                var raw = cn ? "今天我们在这理" : "for god so love the word";
                var fix = cn ? "今天我们在这里" : "For God so loved the world";
                var tail = cn ? "继续分享" : "that he gave";
                var n = new FeedNormalizer(); n.Push(head + anchor + raw);
                n.Push(anchor + fix + ", " + tail);
                Check(n.Fresh == tail && n.Rebases == 0, $"AC6.4 hidden {cn} {repeat}");
                n.Reset(); n.Push(head + anchor); n.Push(head + anchor + raw); n.Push(anchor + fix + ", " + tail);
                Check(n.Fresh.StartsWith(fix) && n.Fresh.EndsWith(tail) && n.Rebases == 0, $"AC6.4 visible {cn} {repeat}");
                n.Consume(); n.Push(anchor + fix.ToUpperInvariant() + ", " + tail + "!");
                Check(n.Fresh == "", $"T1-4 punctuation {cn} {repeat}");
            }
        var x = new FeedNormalizer(); x.Push(""); x.Push("History one. History two. now");
        Check(x.Fresh == "now", "baseline history"); x.Consume(); x.Push("Entirely unrelated speech");
        Check(x.Fresh == "Entirely unrelated speech", "new segment");
        x.Reattach(); x.Push("Entirely unrelated speech. Old.");
        Check(x.Fresh == "", "rejoin");
        x.Reset(); x.Push(""); x.Push("Amen"); x.Push(""); x.Push("Amen"); Check(x.Fresh == "Amen", "natural repeat");
        x.Push(new string('中', 6000)); Check(x.Fresh.Length <= 5600, "window");
        foreach (bool cn in new[] { false, true })
        {
            int errors = 0;
            for (int seed = 0; seed < 20; seed++)
            {
                var random = new Random(seed); var parts = new Queue<string>(); var n = new FeedNormalizer(); n.Push("");
                for (int i = 0; i < 300; i++)
                {
                    var marker = (cn ? "标记" : "Marker ") + (i + 1000) + (cn ? "开始分享" : " begin speaking");
                    parts.Enqueue(marker + (cn ? "。" : ". "));
                    if (parts.Count > random.Next(4, 12)) parts.Dequeue();
                    n.Push(string.Concat(parts)); if (!n.Fresh.StartsWith(marker)) errors++; n.Consume();
                }
            }
            Check(errors == 0, $"random trim {cn} errors={errors}");
        }
    }
    static void Config()
    {
        File.WriteAllText(SettingsStore.AppFile, "{\"RoomCode\":\"abc\",\"WidthPercent\":20,\"MaxLines\":7,\"Mode\":\"bad\",\"Bold\":true}");
        var s = AppSettings.Load(); Check(s.RoomCode == "ABC" && s.RoomSource == RoomSource.Auto && s.WidthPercent == 20 && s.MaxLines == 4 && s.Mode == 2 && s.Bold, "migration");
        s.RoomSource = RoomSource.Manual; var a = s.Save(); s.RoomCode = "XYZ"; s.Save().Wait(); s = AppSettings.Load();
        Check(s.RoomCode == "XYZ" && s.RoomSource == RoomSource.Manual && a.Result, "atomic save");
        File.WriteAllText(SettingsStore.ObsFile, "{\"Mode\":\"Unrecognized\",\"Layout\":{\"WidthPct\":5,\"FontPct\":9},\"Port\":65535}");
        var o = SettingsStore.LoadObs(); Check(!o.ObsEnabled && o.Mode == ObsMode.Local && o.Layout.FontPct == 9 && o.Layout.WidthPct == 30 && o.Port == null, "isolated OBS defaults");
        File.WriteAllText(SettingsStore.AppFile, "{");
        Check(AppSettings.Load().RoomCode == "" && !s.Save().Result && File.ReadAllText(SettingsStore.AppFile) == "{", "preserve damaged");
        File.WriteAllText(SettingsStore.AppFile, "{}"); AppSettings.Load(); new AppSettings().Save().Wait();
    }
    static void ProtectedSettings()
    {
        string code = SecretBox.Generate();
        SettingsStore.Save(new ObsSettings { Port = 28150, ProtectedAccessCode = SecretBox.Protect(code), AccessGeneration = 1 }).Wait();
        Check(SecretBox.Open(SettingsStore.LoadObs().ProtectedAccessCode) == code && !File.ReadAllText(SettingsStore.ObsFile).Contains(code), "access code kept, encrypted on disk");
    }
    static void RecoveryChecks()
    {
        // Simulate the exact times upstream status events arrive. No browser is involved here.
        foreach (var lost in new[] { "en", "tr", "both" })
        {
            var channels = new[] { new JoinPolicy(), new JoinPolicy() };
            var timelines = new[] { new CaptionTimeline(), new CaptionTimeline() };
            for (int i = 0; i < 2; i++)
            {
                var policy = channels[i];
                var timeline = timelines[i];
                string lang = i == 0 ? "en" : "tr";
                policy.Navigate(0); policy.Joined(100);
                timeline.Update("feed1", "", lang, 100, 2000, 100);
                timeline.Update("feed1", "Marker 10001.", lang, 200, 2000, 200);
                Check(timeline.Current.Text == "Marker 10001.", $"first cue {lost}/{lang}");
                if (lost == lang || lost == "both")
                {
                    policy.Lost(300);
                    timeline.Update(null, "", lang, 300, 2000, 300);
                    timeline.Update(null, "", lang, 2200, 2000, 2200);
                    Check(!policy.Live && !policy.Due(5299) && policy.Due(5300) && timeline.Current.Text == "",
                        $"outage deadline {lost}/{lang}");
                }
            }
            var choice = SourceChoice.Decide(DisplayMode.Both, channels[0].Live, channels[1].Live, false);
            Check(!choice.Healthy && choice.English == (lost == "tr") && choice.Translation == (lost == "en"),
                $"surviving channel {lost}");
            for (int i = 0; i < 2; i++)
            {
                var policy = channels[i];
                var timeline = timelines[i];
                string lang = i == 0 ? "en" : "tr";
                string source = policy.Live ? "feed1" : "feed2";
                if (!policy.Live) { policy.Navigate(5300); policy.Joined(5600); }
                timeline.Update(source, "Marker 10001.", lang, 5600, 2000, 5600);
                Check(timeline.Current.Text.Length == 0, $"history hidden {lost}/{lang}");
                timeline.Update(source, "Marker 10001. Marker 10002.", lang, 5700, 2000, 5700);
                Check(timeline.Current.Text == "Marker 10002." && timeline.Current.HideAt == 7700,
                    $"only new cue {lost}/{lang}");
            }
            Check(channels.All(p => p.Live), $"both live after recovery {lost}");
        }
    }
    static void ContrastChecks()
    {
        // ui_spec §8.1. Check source colours, independently of the user's monitor settings.
        foreach (var (fg, bg, min) in new[] {
            ("#111827","#FFFFFF",4.5), ("#374151","#FFFFFF",4.5), ("#4B5563","#FFFFFF",4.5),
            ("#4B5563","#F3F4F6",4.5), ("#005FB8","#FFFFFF",4.5), ("#15803D","#FFFFFF",4.5),
            ("#B45309","#FFFFFF",4.5), ("#B91C1C","#FFFFFF",4.5), ("#92400E","#FFFBEB",4.5),
            ("#8A8F98","#FFFFFF",3d), ("#FFFFFF","#1F2937",4.5), ("#D1D5DB","#1F2937",4.5) })
        {
            double ratio = Contrast.Ratio(fg, bg, 1, 1, 0);
            Check(ratio >= min, $"spec {fg}/{bg} {ratio:F2}");
        }
    }
    static void Guard()
    {
        var ep = new Endpoint(IPAddress.Parse("192.168.1.5"), 28150, 24, SecretBox.Generate());
        Check(ep.Allowed(IPAddress.Parse("192.168.1.2")) && !ep.Allowed(IPAddress.Parse("192.168.2.2")), "subnet");
        Check(ep.Route("/s/" + ep.Code + "/live") == "/live" && ep.Route("/s/aaaaaaaaaaaa/live") == "" && ep.Route("/live") == "", "access");
        var codes = Enumerable.Range(0, 1000).Select(_ => SecretBox.Generate()).ToArray();
        Check(codes.Distinct().Count() == 1000 && codes.All(c => c.Length == 12 && c.All(k => !"0O1lI".Contains(k))), "1000 codes");
        var cmd = WindowsNetwork.Command(28150, path: @"D:\中文 路径\SubtitleDisplay.exe");
        Check(cmd.Contains("profile=private remoteip=localsubnet") && cmd.Contains("localport=28150") && cmd.Contains("program=\"D:\\中文 路径\\SubtitleDisplay.exe\""), "T11 netsh");
        var fake = new FakeNetwork(); var s = new ObsSettings { Mode = ObsMode.Lan, Port = 28150, AdapterId = "A" };
        Check(NetworkGuard.Check(fake, s, out _) == "Os_LanFw", "closed before rule");
        fake.Result = Rule.Ready; Check(NetworkGuard.Check(fake, s, out _) is null, "rule ok");
        fake.Private = false; Check(NetworkGuard.Check(fake, s, out _) == "Os_LanPublic", "public stopped");
        fake.Private = true; fake.Up = false; Check(NetworkGuard.Check(fake, s, out _) == "Os_LanAdapter", "offline");
        Check(Contrast.Ratio("#FFFFFF", "#000000", 1, 1, 0) == 21 && !Contrast.Low(new()) && Contrast.Low(new() { BackgroundOpacity = 50 }), "contrast");
    }
    static async Task Coded()
    {
        var model = new AppSettings();
        using var hub = new FrameHub(new(new(), new(), SubtitleDisplay.Obs.Style.Read(model, new()), 0, 2, 2));
        string code = SecretBox.Generate();
        // A loopback-only fixture exercises the real LAN handler without exposing a LAN listener.
        var ep = new Endpoint(IPAddress.Loopback, PortPicker.First(), 32, code);
        await using var host = new ObsHost(ep, hub); await host.Start();
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(ep.Url(true)) };
        Check((int)(await http.GetAsync("/ready.gif")).StatusCode == 404, "no LAN probe");
        var errors = new HashSet<string>();
        foreach (string suffix in new[] { "overlay", "live" })
        {
            foreach (string bad in new[] { "", code[..11], code + "a", "0" + code[1..], SecretBox.Generate() })
            {
                var response = await http.GetAsync("/s/" + bad + "/" + suffix);
                errors.Add(await response.Content.ReadAsStringAsync());
                Check((int)response.StatusCode == 404, "coded " + suffix + " length=" + bad.Length);
            }
            Check((int)(await http.GetAsync("/" + suffix)).StatusCode == 404, "no bypass " + suffix);
        }
        Check(errors.Count == 1 && !errors.Single().Contains(code), "uniform transparent error");
        var clients = new List<TcpClient>();
        try
        {
            for (int i = 0; i < 40; i++) { var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, ep.Port); clients.Add(c); }
            Check((await http.GetAsync(ep.Url(true))).IsSuccessStatusCode, "T10 valid under idle TCP connections");
        }
        finally { foreach (var c in clients) c.Dispose(); }
        using var limit = new CancellationTokenSource(6000);
        foreach (string origin in new[] { "", "null", "http://other.invalid" })
        {
            using var bad = new ClientWebSocket(); bad.Options.Proxy = null;
            if (origin != "") bad.Options.SetRequestHeader("Origin", origin);
            bool rejected = false;
            try { await bad.ConnectAsync(new Uri($"ws://{ep.Authority}/s/{code}/live"), limit.Token); } catch (WebSocketException) { rejected = true; }
            Check(rejected, "WS origin");
        }
        using var ws = new ClientWebSocket(); ws.Options.Proxy = null;
        ws.Options.SetRequestHeader("Origin", "http://" + ep.Authority);
        ws.Options.SetRequestHeader("User-Agent", "OBS/30.0");
        await ws.ConnectAsync(new Uri($"ws://{ep.Authority}/s/{code}/live"), limit.Token);
        await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { type = "hello", v = 1, page = "1234567890abcdef", w = 800, h = 600, c0 = 1 }), WebSocketMessageType.Text, true, limit.Token);
        var buf = new byte[16384]; var msg = await ws.ReceiveAsync(buf, limit.Token);
        Check(host.Connected.Single().Obs && !Encoding.UTF8.GetString(buf, 0, msg.Count).Contains(code), "OBS and no code in frame");
        host.Revoke(4001);
        var stop = await ws.ReceiveAsync(buf, limit.Token);
        Check((int?)stop.CloseStatus == 4001 && !host.Running, "rotation disconnect");
    }
    static async Task Controller()
    {
        var s = new ObsSettings();
        var model = new AppSettings();
        var network = new FakeNetwork();
        var controller = new OutputController(s, new(new(), new(), SubtitleDisplay.Obs.Style.Read(model, new()), 0, 2, 2), network);
        try
        {
            Check(await controller.Apply(s with { ObsEnabled = true }), "enable local");
            var endpoint = controller.Host!.Endpoint;
            string launcher = File.ReadAllText(Path.Combine(AppSettings.LocalDataDirectory, "obs-start.html"));
            Check(launcher.Contains(endpoint.Authority) && !launcher.Contains("/s/"), "F6 launcher");
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
            Check((await client.GetByteArrayAsync("http://" + endpoint.Authority + "/ready.gif")).Length > 0, "F6 ready");
            Check(endpoint.Address.Equals(IPAddress.Loopback) && endpoint.Code == null, "explicit local only");
            var invalid = controller.Settings with { Mode = ObsMode.Lan, AdapterId = "A" };
            Check(!await controller.Apply(invalid) && controller.Host?.Endpoint == endpoint, "missing rule preserves local");
            network.Result = Rule.Ready;
            Check(!await controller.Apply(invalid with { ProtectedAccessCode = "invalid-format" }) &&
                controller.Error == "Os_Code" && controller.Host?.Endpoint == endpoint &&
                SettingsStore.LoadObs().Mode == ObsMode.Local, "unreadable access code keeps LAN closed and local intact");
            var saved = controller.Settings;
            Check(await controller.Apply(saved with { ObsEnabled = false }) && controller.Host == null, "off");
            using var socket = new TcpListener(IPAddress.Loopback, endpoint.Port); socket.Start();
            Check(!await controller.Apply(saved) && controller.Settings.Port == endpoint.Port && controller.Host == null, "same port retained");
            socket.Stop();
            Check(await controller.Apply(saved) && controller.Host?.Endpoint == endpoint, "same port recovered");
        }
        finally { await controller.Shutdown(); }
    }
    static async Task Web()
    {
        int p = PortPicker.First(); using (var busy = new TcpListener(IPAddress.Loopback, p)) { busy.Start(); Check(!PortPicker.Available(p) && PortPicker.First() != p, "T12 occupied"); }
        var s = new AppSettings(); Scene scene = new(new(), new(), SubtitleDisplay.Obs.Style.Read(s, new()), 0, 2, 2);
        using var hub = new FrameHub(scene);
        var ep = new Endpoint(IPAddress.Loopback, p);
        await using var host = new ObsHost(ep, hub);
        await host.Start();
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(ep.Url()) };
        var ok = await http.GetAsync("/overlay"); string page = await ok.Content.ReadAsStringAsync();
        Check(ok.IsSuccessStatusCode && page.Contains("textContent") && !page.Contains("innerHTML") && ok.Headers.CacheControl!.NoStore, "overlay CSP");
        foreach (string path in new[] { "/", "/live", "/overlay?a=1", "/s/x/overlay", "/overlay/", "/foo" }) Check((await http.GetAsync(path)).StatusCode == HttpStatusCode.NotFound, "reject " + path);
        http.DefaultRequestHeaders.Host = "other.invalid"; Check((int)(await http.GetAsync("/overlay")).StatusCode == 404, "reject host");
        http.DefaultRequestHeaders.Host = null; http.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "iframe");
        Check((int)(await http.GetAsync("/overlay")).StatusCode == 404, "reject frame");
        using var ws = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(6000); var ct = timeout.Token;
        ws.Options.Proxy = null; ws.Options.SetRequestHeader("Origin", "http://" + ep.Authority);
        await ws.ConnectAsync(new Uri("ws://" + ep.Authority + "/live"), ct);
        async Task Send(object obj) => await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(obj), WebSocketMessageType.Text, true, ct);
        async Task<JsonElement> Next()
        {
            var buffer = new byte[20000]; var res = await ws.ReceiveAsync(buffer, ct);
            return JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, res.Count));
        }
        await Send(new { type = "hello", v = 1, page = "0123456789abcdef", w = 1280, h = 720, c0 = 1 });
        Check((await Next()).GetProperty("type").GetString() == "welcome", "hello");
        hub.SendTest(); Check((await Next()).GetProperty("kind").GetString() == "test", "T13 browser sample");
        hub.Post(scene with { En = new("hello", 1, 0, Clock.Now + 500, 1, "en-US") });
        var frame = await Next();
        Check(frame.GetProperty("blocks")[0].GetProperty("lines")[0].GetProperty("text").GetString() == "hello" && !hub.SendTest(), "frame and real priority");
        Check((await Next()).GetProperty("blocks").GetArrayLength() == 0, "deadline");
        // A canvas that changes size while the test subtitle is on gets it again for the new size, until the same moment.
        hub.Post(scene); await Task.Delay(60);
        hub.SendTest(); var sample = await Next();
        while (sample.GetProperty("kind").GetString() != "test") sample = await Next();
        double until = sample.GetProperty("blocks")[0].GetProperty("hideAt").GetDouble();
        long last = sample.GetProperty("seq").GetInt64();
        foreach (var (w, h) in new[] { (1920, 1080), (1024, 768) })
        {
            await Send(new { type = "hello", v = 1, page = "0123456789abcdef", w, h, c0 = 3 });
            var hello = await Next(); var again = await Next();
            long seq = again.GetProperty("seq").GetInt64();
            Check(hello.GetProperty("type").GetString() == "welcome" && again.GetProperty("kind").GetString() == "test" && seq > last && seq > hello.GetProperty("frame").GetProperty("seq").GetInt64() &&
                again.GetProperty("blocks")[0].GetProperty("hideAt").GetDouble() == until, $"test subtitle after a change to {w}x{h}");
            last = seq;
        }
        await Send(new { type = "ping", c0 = 2, active = true });
        Check((await Next()).GetProperty("type").GetString() == "pong", "ping");
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", ct);
    }
}
