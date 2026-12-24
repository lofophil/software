using System.Net;
using System.Net.NetworkInformation;
using System.Net.WebSockets;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using SubtitleDisplay;
using SubtitleDisplay.Network;
using SubtitleDisplay.Obs;

// The LAN path from the switch to the listener, on two loopback addresses instead of a network adapter.
// The access code needs CurrentUser DPAPI, so this group is not part of the components subset.
internal partial class Program
{
    static void LanSaved()
    {
        var sync = new ClickContext();
        var saved = SynchronizationContext.Current;
        var net = new FakeNetwork { Result = Rule.Ready, IP = IPAddress.Parse("127.0.0.1") };
        int asked = 0;
        bool agree = true, closed = true;
        OutputController? output = null;
        var w = new MainWindow(net, (_, _) => { asked++; closed &= output!.Host == null; return agree; });
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        output = (OutputController)typeof(MainWindow).GetField("_output", flags)!.GetValue(w)!;

        void Update() => typeof(MainWindow).GetMethod("UpdateObs", flags)!.Invoke(w, null);
        void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        void Toggle(bool on)
        {
            w.ObsSwitch.IsChecked = on;
            Click(w.ObsSwitch);
            // A refusal is followed by a second change that saves "this computer".
            sync.Until(() => w.ObsSwitch.IsEnabled && (agree || !on || output.Settings.Mode == ObsMode.Local));
        }
        bool Listening(string address) => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Any(p => p.Port == output.Settings.Port && p.Address.ToString() == address);
        void Connect(bool obs)
        {
            SynchronizationContext.SetSynchronizationContext(saved);
            var end = output.Host!.Endpoint;
            using var ws = new ClientWebSocket();
            using var limit = new CancellationTokenSource(4000);
            ws.Options.Proxy = null;
            ws.Options.SetRequestHeader("Origin", "http://" + end.Authority);
            ws.Options.SetRequestHeader("User-Agent", obs ? "OBS/31.0" : "Browser");
            ws.ConnectAsync(new Uri($"ws://{end.Authority}/s/{end.Code}/live"), limit.Token).GetAwaiter().GetResult();
            var hello = JsonSerializer.SerializeToUtf8Bytes(new { type = "hello", v = 1, page = Guid.NewGuid().ToString("N")[..16], w = 1920, h = 1080, c0 = 0 });
            ws.SendAsync(hello, WebSocketMessageType.Text, true, limit.Token).GetAwaiter().GetResult();
            ws.ReceiveAsync(new byte[16384], limit.Token).GetAwaiter().GetResult();
            Update();
            ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", limit.Token).GetAwaiter().GetResult();
            SynchronizationContext.SetSynchronizationContext(sync);
        }
        bool Announced() => w.ObsBadge.Text.Contains(Loc.Get("Os_NewUrl"));

        try
        {
            SynchronizationContext.SetSynchronizationContext(sync);
            Click(w.LanButton);
            Toggle(true);
            string url = output.Host?.Endpoint.Url(true) ?? "";
            Check(asked == 1 && closed && url.Contains("/s/") && output.Settings.Mode == ObsMode.Lan && Listening("127.0.0.1"),
                "D4 preselected LAN starts after one confirmation");

            Toggle(false);
            Check(output.Host == null && !Listening("127.0.0.1"), "D4 saved LAN off");
            Toggle(true);
            Check(asked == 1 && output.Host?.Endpoint.Url(true) == url, "D4 approved LAN starts again without asking, same URL");

            Toggle(false);
            net.Up = false;
            Toggle(true);
            Check(asked == 1 && output.Host == null && output.Settings.Mode == ObsMode.Lan && w.Feedback.Text == Loc.Get("Os_LanAdapterLong"),
                "D4 missing adapter explained, LAN choice kept");
            net.Up = true;
            Toggle(true);
            Check(asked == 1 && output.Host?.Endpoint.Url(true) == url, "D4 adapter back, same URL");

            // AT4-15: the address moves twice. Each move is announced once and only OBS at the new URL ends it.
            foreach (string address in new[] { "127.0.0.2", "127.0.0.1" })
            {
                string before = output.Host!.Endpoint.Address.ToString();
                net.IP = IPAddress.Parse(address);
                SynchronizationContext.SetSynchronizationContext(saved);
                output.Apply(output.Settings, monitor: true).GetAwaiter().GetResult();
                SynchronizationContext.SetSynchronizationContext(sync);
                Check(output.Host?.Endpoint.Url(true) == url.Replace("127.0.0.1", address) && Listening(address) && !Listening(before),
                    $"D3 moved to {address}, same port and code");
                // The announcement also refreshes the adapter list, which can be counted.
                int lists = net.Lists;
                Update();
                sync.Until(() => net.Lists > lists);
                Update();
                Update();
                Check(net.Lists == lists + 1 && Announced(), $"D3 {address} announced once");
                Connect(false);
                Check(Announced(), $"D3 {address} an ordinary browser does not end it");
                Connect(true);
                Check(!output.ChangedAddress && w.ObsBadge.Text.Contains(Loc.Format("Os_On", 1)), $"D3 {address} OBS ends it");
            }

            // AT5-12: the network goes away and comes back while the new address is not used yet.
            net.IP = IPAddress.Parse("127.0.0.2");
            void Look() { SynchronizationContext.SetSynchronizationContext(saved); output.Apply(output.Settings, monitor: true).GetAwaiter().GetResult(); SynchronizationContext.SetSynchronizationContext(sync); Update(); }
            Look(); bool changed = Announced() && w.ObsBadge.Text.StartsWith("✕ ");
            net.Up = false; Look(); bool down = output.Host == null && w.ObsBadge.Text.Contains(Loc.Get("Os_LanAdapter"));
            net.Up = true; Look();
            Check(changed && down && Announced(), "AT5-12 new address still announced after the network came back");
            Toggle(false); Toggle(true);
            Check(Announced(), "AT5-12 and after switching the output off and on");
            Connect(true);
            Check(!Announced(), "AT5-12 until OBS uses it");

            Toggle(false);
            net.Result = Rule.Missing;
            agree = false;
            Toggle(true);
            Check(asked == 2 && output.Host == null && output.Settings.Mode == ObsMode.Local && !Listening("127.0.0.1"),
                "D4 rule gone: asked again, declined, back to this computer");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(saved);
            output.Shutdown().GetAwaiter().GetResult();
        }
    }
}
