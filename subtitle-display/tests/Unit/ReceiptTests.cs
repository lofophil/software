using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using SubtitleDisplay;
using SubtitleDisplay.Captions;
using SubtitleDisplay.Network;
using SubtitleDisplay.Obs;

// Delay samples against the real service with a hand-driven page, and the order of failures on the OBS tab.
internal partial class Program
{
    static async Task PaintReceipts()
    {
        TimingTrace.Enabled = true;
        int before = TimingTrace.Lines().Length;
        try
        {
            Scene scene = new(new(), new(), SubtitleDisplay.Obs.Style.Read(new AppSettings(), new()), 0, 2, 2);
            using var hub = new FrameHub(scene);
            var ep = new Endpoint(IPAddress.Loopback, PortPicker.First());
            await using var host = new ObsHost(ep, hub);
            await host.Start();
            using var limit = new CancellationTokenSource(15000);
            using var ws = new ClientWebSocket();
            ws.Options.Proxy = null; ws.Options.SetRequestHeader("Origin", "http://" + ep.Authority);
            await ws.ConnectAsync(new Uri("ws://" + ep.Authority + "/live"), limit.Token);
            Task Send(object o) => ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(o), WebSocketMessageType.Text, true, limit.Token);
            var buffer = new byte[20000];
            async Task<JsonElement> Frame(string type = "frame")
            {
                while (true)
                {
                    int size = 0;
                    while (true)
                    {
                        var got = await ws.ReceiveAsync(new ArraySegment<byte>(buffer, size, buffer.Length - size), limit.Token);
                        if (got.MessageType == WebSocketMessageType.Close) { Check(false, $"receipt: the service closed the page, code {(int?)got.CloseStatus}"); throw new InvalidOperationException(); }
                        size += got.Count;
                        if (got.EndOfMessage) break;
                    }
                    var m = JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, size));
                    if (m.GetProperty("type").GetString() == type) return m;
                }
            }
            Task Ping() => Send(new { type = "ping", c0 = 1, active = true });
            Task Paint(JsonElement frame) => Send(new
            {
                type = "painted", epoch = frame.GetProperty("epoch").GetString(), seq = frame.GetProperty("seq").GetInt64(),
                lines = frame.GetProperty("blocks").EnumerateArray().SelectMany(b => b.GetProperty("lines").EnumerateArray()).Select(l => l.GetProperty("id").GetString()).ToArray()
            });
            long n = 900000;
            Cue Say(string text, bool cn = false, int segment = 1) { TimingTrace.Received(++n, Clock.Now); return new(text, segment, 0, Clock.Now + 9000, n, cn ? "zh-Hans" : "en-US"); }
            string[] Rows() => TimingTrace.Lines().Skip(before).ToArray();
            // kind and reason for one sample; empty while it is still open
            string Of(long sample) => string.Join(" ", Rows().Select(r => r.Split(',')).Where(r => r[0] is "1" or "3" && r[1] == sample.ToString()).Select(r => r[0] + "/" + r[6]));
            async Task<bool> Settled(long sample) { for (int i = 0; i < 100 && Of(sample) == ""; i++) await Task.Delay(20); return Of(sample) != ""; }

            await Send(new { type = "hello", v = 1, page = "0123456789abcdef", w = 1920, h = 1080, c0 = 1 });
            await Frame("welcome");       // words posted earlier would come with the welcome and are not a sample
            // English, then the translation before the page has painted: one receipt covers both.
            var en = Say("hello"); long first = n; hub.Post(scene = scene with { En = en }); await Frame();
            var tr = Say("你好", true); long second = n; hub.Post(scene = scene with { Tr = tr });
            var both = await Frame(); await Paint(both); await Settled(second);
            Check(Of(first) == "1/0" && Of(second) == "1/0", $"receipt: both languages in one paint en={Of(first)} tr={Of(second)}");
            await Paint(both); await Task.Delay(100);
            Check(Of(first) == "1/0" && Of(second) == "1/0", "receipt: repeated confirmation counts once");
            // Words added before the paint: the earlier ones are on screen too, also when they wrap to the next row.
            hub.Post(scene = scene with { En = Say("hello wor") }); long a = n; await Frame();
            hub.Post(scene = scene with { En = Say("hello world and all of you") }); long b = n;
            await Paint(await Frame()); await Settled(b);
            Check(Of(a) == "1/0" && Of(b) == "1/0", $"receipt: extended text {Of(a)} {Of(b)}");
            // Replaced before the paint: never seen, so not a success.
            hub.Post(scene = scene with { En = Say("alpha", segment: 2) }); a = n; await Frame();
            hub.Post(scene = scene with { En = Say("beta", segment: 3) }); b = n;
            await Paint(await Frame()); await Settled(b);
            Check(Of(a) == "3/1" && Of(b) == "1/0", $"receipt: replaced text {Of(a)} {Of(b)}");
            // Confirmed for a frame although a newer one is already on its way.
            hub.Post(scene = scene with { En = Say("gamma", segment: 4) }); a = n; var older = await Frame();
            hub.Post(scene = scene with { En = Say("delta", segment: 5) }); b = n; var newer = await Frame();
            await Paint(older); await Settled(a); bool open = Of(b) == ""; await Paint(newer); await Settled(b);
            Check(Of(a) == "1/0" && open && Of(b) == "1/0", $"receipt: overlapping frames {Of(a)} {Of(b)}");
            // No receipt at all, then the page goes away.
            hub.Post(scene = scene with { En = Say("silent", segment: 6) }); a = n; await Frame();
            for (int i = 0; i < 3; i++) { await Ping(); await Task.Delay(800); }
            Check(await Settled(a) && Of(a) == "3/2", $"receipt: no confirmation is a timeout {Of(a)}");
            hub.Post(scene with { En = Say("leaving", segment: 7) }); b = n; await Frame();
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", limit.Token);
            await Settled(b); await Task.Delay(50);
            var kinds = Rows().Select(r => r[0]).ToArray();
            Check(Of(b) == "3/3" && kinds.Count(k => k == '5') == 1 && kinds.Count(k => k == '6') == 1, $"receipt: page closed {Of(b)}");
        }
        finally { TimingTrace.Enabled = false; }
    }

    static async Task FailureOrder()
    {
        var net = new FakeNetwork { Result = Rule.Ready, IP = IPAddress.Parse("127.0.0.1") };
        string Error(Exception e) => PortPicker.Reason(new System.IO.IOException("", e));
        Check(Error(new SocketException((int)SocketError.AddressNotAvailable)) == "Os_LanAddress" && Error(new SocketException((int)SocketError.AddressAlreadyInUse)) == "Os_Port" &&
            Error(new InvalidOperationException()) == "Os_Fail", "AT5-10 bind failures told apart");
        // Real listeners: an address this computer does not have, and a port that is taken.
        using var hub = new FrameHub(new(new(), new(), SubtitleDisplay.Obs.Style.Read(new AppSettings(), new()), 0, 2, 2));
        async Task<string> Start(Endpoint end) { try { await using var h = new ObsHost(end, hub); await h.Start(false); return ""; } catch (Exception e) { return PortPicker.Reason(e); } }
        int port = PortPicker.First();
        Check(await Start(new(IPAddress.Parse("192.0.2.1"), port, 24, SecretBox.Generate())) == "Os_LanAddress", "AT5-10 missing address");
        using (var busy = new TcpListener(IPAddress.Loopback, port)) { busy.Start(); Check(await Start(new(IPAddress.Loopback, port)) == "Os_Port", "AT5-10 port in use"); }

        // AT5-12: both faults at once. The port comes first; without the other program the network remains.
        var s = new ObsSettings { ObsEnabled = true, Mode = ObsMode.Lan, Port = port, AdapterId = "A" };
        net.Up = false;
        var controller = new OutputController(s, new(new(), new(), SubtitleDisplay.Obs.Style.Read(new AppSettings(), new()), 0, 2, 2), net);
        try
        {
            using (var busy = new TcpListener(IPAddress.Any, port)) { busy.Start(); await controller.Apply(s); }
            string? both = controller.Error; await controller.Apply(s);
            Check(both == "Os_Port" && controller.Error == "Os_LanAdapter", $"AT5-12 order {both} {controller.Error}");
        }
        finally { await controller.Shutdown(); }
        Check(MainWindow.PortProblem("80", 28150) == Loc.Get("Dg_PortRange") && MainWindow.PortProblem("x", null) != null && MainWindow.PortProblem("28150", 28150) == null && MainWindow.PortProblem(port.ToString(), null) == null, "AT5-08 port text");
        using (var busy = new TcpListener(IPAddress.Loopback, port)) { busy.Start(); Check(MainWindow.PortProblem(port.ToString(), null) == Loc.Format("Dg_PortBusy", port), "AT5-08 port in use"); }
    }

    /// <summary>ui_spec 5.3: symbol, text and buttons for each failure, on the real tab.</summary>
    static void FailureButtons()
    {
        var w = new MainWindow(new FakeNetwork { Up = false }, (_, _) => false);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var output = (OutputController)typeof(MainWindow).GetField("_output", flags)!.GetValue(w)!;
        var settings = typeof(OutputController).GetField("settings", flags)!;
        void Show(ObsMode mode, string? error)
        {
            settings.SetValue(output, new ObsSettings { ObsEnabled = true, Mode = mode, Port = 28150 });
            typeof(OutputController).GetProperty("Error")!.SetValue(output, error);
            typeof(MainWindow).GetMethod("UpdateObs", flags)!.Invoke(w, null);
        }
        try
        {
            foreach (var (error, buttons) in new[]
            {
                ("Os_LanAdapter", "FixLocal FixNetwork"), ("Os_LanAddress", "FixLocal FixNetwork"), ("Os_LanPublic", "FixLocal FixNetwork"),
                ("Os_LanFw", "FixLocal FixSetup"), ("Os_Port", ""), ("Os_Fail", "FixRetry"),
            })
            {
                Show(ObsMode.Lan, error);
                string shown = string.Join(" ", new FrameworkElement[] { w.FixLocal, w.FixNetwork, w.FixRetry, w.FixSetup }.Where(b => b.Visibility == Visibility.Visible).Select(b => b.Name));
                Check(shown == buttons && w.ObsBadge.Text.StartsWith("✕ ") && w.ObsStatus.Text == Loc.Format(error + "Long", 28150), $"AT5-10 {error}: {shown}");
            }
            Check(w.LanFont.Visibility == Visibility.Visible, "AT3-14 font hint with LAN");
            Show(ObsMode.Local, null);
            Check(w.LanFont.Visibility == Visibility.Collapsed && w.FixLocal.Visibility == Visibility.Collapsed, "AT3-14 no font hint on this computer");
            foreach (string key in new[] { "StateOk", "StateWarn", "StateError" })
            {
                string hex = ((SolidColorBrush)Application.Current.FindResource(key)).Color.ToString().Remove(1, 2);
                Check(Contrast.Ratio(hex, "#FFFFFF", 1, 1, 1) >= 3, $"AT5-21 {key} {Contrast.Ratio(hex, "#FFFFFF", 1, 1, 1).ToString("F2", CultureInfo.InvariantCulture)}");
            }
            // Only this program's own rule is removed, and success is what the firewall says afterwards.
            var remove = typeof(MainWindow).GetMethod("RemoveRule", flags)!;
            var net = (FakeNetwork)output.Net; net.Result = Rule.Ready;
            var saved = SynchronizationContext.Current; SynchronizationContext.SetSynchronizationContext(null);
            bool removed = ((Task<bool>)remove.Invoke(w, new object[] { 28150 })!).GetAwaiter().GetResult();
            SynchronizationContext.SetSynchronizationContext(saved);
            Check(removed && net.Result == Rule.Missing, "AT4-09 rule removed and checked");
            var down = new Adapter("B", "Wi-Fi", IPAddress.None, 0, false, "Nic_Down");
            Check(NetworkGuard.Select(new[] { down }, new ObsSettings { AdapterId = "B" }) == null && down.ToString() == "Wi-Fi · " + Loc.Get("Nic_Down"), "AT4-14 disconnected adapter listed with its reason, never used");
        }
        finally { output.Shutdown().GetAwaiter().GetResult(); }
    }
}
