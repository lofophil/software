using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using SubtitleDisplay;
using SubtitleDisplay.Network;
using SubtitleDisplay.Obs;

// LAN access that was switched off, or whose code was replaced, must not come back after a restart, whatever happens to
// the new listener. Two loopback addresses stand in for the adapter and for this computer. Needs CurrentUser DPAPI.
internal partial class Program
{
    static async Task Withdraw()
    {
        var net = new FakeNetwork { Result = Rule.Ready, IP = IPAddress.Parse("127.0.0.2") };
        int port = PortPicker.First();
        static Scene Empty() => new(new(), new(), SubtitleDisplay.Obs.Style.Read(new AppSettings(), new()), 0, 2, 2);
        bool Listening(string address) => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port == port && p.Address.ToString() == address);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
        async Task<int> Open(string code) { try { return (int)(await http.GetAsync($"http://127.0.0.2:{port}/s/{code}/overlay")).StatusCode; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return 0; } }
        // A running LAN output, as saved by an earlier session.
        async Task<(OutputController, string)> Lan(int generation = 1)
        {
            string code = SecretBox.Generate();
            var s = new ObsSettings { ObsEnabled = true, Mode = ObsMode.Lan, Port = port, AdapterId = "A", ProtectedAccessCode = SecretBox.Protect(code), AccessGeneration = generation, RulePort = port };
            var c = new OutputController(s, Empty(), net);
            bool up = await c.Apply(s);
            Check(up && Listening("127.0.0.2") && SettingsStore.LoadObs() is { Mode: ObsMode.Lan, ObsEnabled: true } && await Open(code) == 200, "withdraw: LAN runs and is saved");
            return (c, code);
        }
        // What the program does at its next start.
        async Task<OutputController> Restart() { var s = SettingsStore.LoadObs(); var c = new OutputController(s, Empty(), net); if (s.ObsEnabled) await c.Apply(s); return c; }

        // 1. Back to this computer while another program has the port there.
        var (output, old) = await Lan();
        using (var busy = new TcpListener(IPAddress.Loopback, port))
        {
            busy.Start();
            bool done = await output.Apply(output.Settings with { Mode = ObsMode.Local });
            Check(!done && output.Error == "Os_Port" && output.Settings.Mode == ObsMode.Local && !Listening("127.0.0.2"), "withdraw: port taken, LAN closed at once");
            var saved = SettingsStore.LoadObs();
            Check(saved is { Mode: ObsMode.Local, ObsEnabled: true } && !output.RevokeUnsaved, $"withdraw: port taken, saved as {saved.Mode}");
            await output.Shutdown();
            output = await Restart();
            Check(!Listening("127.0.0.2") && output.Settings.Mode == ObsMode.Local && output.Error == "Os_Port", "withdraw: restart with the port still taken keeps LAN closed");
        }
        Check(await output.Apply(output.Settings, monitor: true) && output.Host?.Endpoint is { Code: null } && !Listening("127.0.0.2"), "withdraw: port free again, this computer only");
        await output.Shutdown();
        output = await Restart();
        Check(output.Host?.Endpoint.Code == null && Listening("127.0.0.1") && await Open(old) == 0, "withdraw: restart with a free port, this computer only");
        await output.Shutdown();

        // 2. A new code that cannot be put into use: the adapter goes away. Then back to this computer, as the button does.
        (output, old) = await Lan();
        var current = output.Settings;
        string fresh = SecretBox.Generate();
        var next = current with { ProtectedAccessCode = SecretBox.Protect(fresh), AccessGeneration = current.AccessGeneration + 1 };
        net.Up = false;
        bool changed = await output.Apply(next, rotate: true);
        var disk = SettingsStore.LoadObs();
        Check(!changed && output.Host == null && SecretBox.Open(disk.ProtectedAccessCode) == fresh && disk.AccessGeneration == 2, "withdraw: the old code is gone from disk although LAN did not start");
        using (var busy = new TcpListener(IPAddress.Loopback, port))
        {
            busy.Start();
            Check(!await output.Apply(next with { Mode = ObsMode.Local }) && SettingsStore.LoadObs().Mode == ObsMode.Local, "withdraw: falling back with the port taken is saved as well");
        }
        await output.Shutdown();
        net.Up = true;
        output = await Restart();
        Check(output.Settings.Mode == ObsMode.Local && !Listening("127.0.0.2"), "withdraw: restart after a failed change of code keeps LAN closed");
        // The user switches LAN on again: with the new code, never with the old one.
        bool again = await output.Apply(output.Settings with { Mode = ObsMode.Lan });
        Check(again && await Open(old) == 404 && await Open(fresh) == 200, "withdraw: LAN switched on again accepts the new code only");
        await output.Shutdown();

        // 3. The change cannot be written. LAN closes all the same, the risk is reported and saving goes on.
        foreach (string way in new[] { "local", "off", "code" })
        {
            (output, old) = await Lan();
            var before = output.Settings;
            using (new FileStream(SettingsStore.ObsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                bool did = way == "code"
                    ? await output.Apply(before with { ProtectedAccessCode = SecretBox.Protect(SecretBox.Generate()) }, rotate: true)
                    : await output.Apply(way == "off" ? before with { ObsEnabled = false } : before with { Mode = ObsMode.Local });
                Check(output.RevokeUnsaved && !Listening("127.0.0.2") && output.Settings is not { ObsEnabled: true, Mode: ObsMode.Lan } && did == (way == "local"), $"withdraw {way}: not saved, LAN closed, reported");
                // What runs in the background keeps the withdrawal and never goes back to what is on disk.
                await output.Apply(output.Settings, monitor: true);
                Check(output.RevokeUnsaved && !Listening("127.0.0.2") && SettingsStore.LoadObs().Mode == ObsMode.Lan, $"withdraw {way}: still not saved, still closed");
            }
            await output.Apply(output.Settings, monitor: true);
            var after = SettingsStore.LoadObs();
            Check(!output.RevokeUnsaved && after is not { ObsEnabled: true, Mode: ObsMode.Lan }, $"withdraw {way}: saved as soon as it is possible");
            await output.Shutdown();
            output = await Restart();
            Check(!Listening("127.0.0.2"), $"withdraw {way}: restart keeps LAN closed");
            await output.Shutdown();
        }

        // 4. The program ends while a check of the adapter is still holding everything up.
        (output, _) = await Lan();
        net.Hold = new();
        var check = output.Apply(output.Settings, monitor: true);
        while (net.Waiting == 0) await Task.Delay(10);
        var off = output.Apply(output.Settings with { Mode = ObsMode.Local });
        var end = output.Shutdown();
        net.Hold.Set();
        await Task.WhenAll(check, off, end); net.Hold = null;
        Check(SettingsStore.LoadObs().Mode == ObsMode.Local && !Listening("127.0.0.2"), "withdraw: ending the program right after the click still saves it");
        SettingsStore.SaveFailed = false;
    }

    /// <summary>The warning about a withdrawal that is not on disk is visible on every tab, in both languages.</summary>
    static void WithdrawWarning()
    {
        var w = new MainWindow(new FakeNetwork(), (_, _) => false);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var output = (OutputController)typeof(MainWindow).GetField("_output", flags)!.GetValue(w)!;
        void Update() => typeof(MainWindow).GetMethod("UpdateObs", flags)!.Invoke(w, null);
        try
        {
            typeof(OutputController).GetField("unsaved", flags)!.SetValue(output, true); Update();
            bool shown = w.SaveWarning.Text == Loc.Get("Ob_RevokeUnsaved");
            typeof(OutputController).GetField("unsaved", flags)!.SetValue(output, false); Update();
            Check(shown && w.SaveWarning.Text != Loc.Get("Ob_RevokeUnsaved"), "withdraw: warning shown until saved");
        }
        finally { output.Shutdown().GetAwaiter().GetResult(); }
    }
}
