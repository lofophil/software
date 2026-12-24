using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using SubtitleDisplay.Network;
namespace SubtitleDisplay.Obs;

// Reconcile immutable settings on a worker. Never bind an adapter to test a rule.
internal sealed class OutputController
{
    public readonly INetwork Net;
    public readonly FrameHub Hub;
    readonly SemaphoreSlim gate = new(1);
    volatile ObsHost? host;
    volatile ObsSettings settings;
    int revision;
    volatile bool closed;
    volatile bool unsaved;     // LAN was withdrawn, but the settings on disk may still allow it
    volatile ObsSettings? withdrawal;     // asked for, not written yet
    bool newUrl;     // the address changed and OBS has not used the new one yet. Outlives the listener. Guarded by gate.
    public ObsSettings Settings => settings;
    public ObsHost? Host => host?.Running == true ? host : null;
    public string? Error { get; private set; }
    /// <summary>LAN access was switched off or its code replaced, and that could not be saved: a restart might open it again.</summary>
    public bool RevokeUnsaved => unsaved;
    public bool ChangedAddress
    {
        get => Host?.AddressPending == true;
        set { if (Host is { } current) current.AddressPending = value; }
    }
    public OutputController(ObsSettings initial, Scene scene, INetwork? network = null)
    {
        settings = initial; Hub = new(scene); Net = network ?? new WindowsNetwork();
        NetworkChange.NetworkAddressChanged += NetworkChanged;
    }
    void NetworkChanged(object? sender, EventArgs e)
    {
        if (settings.Mode == ObsMode.Lan && settings.ObsEnabled && !closed)
        {
            host?.Revoke(); _ = Apply(settings, true);
        }
    }
    // Withdrawing access comes before anything that can fail, on disk as well: whatever happens to the new listener,
    // the next start must not find the old permission.
    async Task<bool> Withdraw(ObsSettings next)
    {
        settings = next; withdrawal = null;
        return !(unsaved = !await SettingsStore.Save(next));
    }
    public Task<bool> Apply(ObsSettings requested, bool monitor = false, bool rotate = false)
    {
        int id = monitor ? revision : Interlocked.Increment(ref revision);
        bool withdrawn = rotate || settings.Mode == ObsMode.Lan && (requested.Mode == ObsMode.Local || !requested.ObsEnabled);
        if (!monitor) withdrawal = withdrawn ? requested : null;
        if (!requested.ObsEnabled || withdrawn) host?.Revoke(rotate ? 4001 : 1001);
        return Task.Run(async () =>
        {
            await gate.WaitAsync();
            ObsHost? candidate = null;
            try
            {
                if (closed || id != revision) return false;
                if (monitor) requested = settings;
                var old = host;
                if (old != null) newUrl = old.AddressPending;
                async Task Stop()
                {
                    if (old != null) { host = null; old.Revoke(); newUrl = old.AddressPending; await old.DisposeAsync(); old = null; }
                }
                bool withdraws = settings.Mode == ObsMode.Lan && (requested.Mode == ObsMode.Local || !requested.ObsEnabled);
                if (!requested.ObsEnabled)
                {
                    await Stop(); Error = null;
                    if (withdraws || unsaved) return await Withdraw(requested);
                    settings = requested; return await SettingsStore.Save(requested);
                }
                if (withdraws || rotate || unsaved && requested.Mode == ObsMode.Local)
                {
                    if (withdraws || rotate) await Stop();
                    // Without a saved new code, the old one would be valid again after a restart: LAN stays closed.
                    if (!await Withdraw(requested) && requested.Mode == ObsMode.Lan)
                    {
                        settings = requested with { Mode = ObsMode.Local }; Error = "Os_Fail"; return false;
                    }
                }
                int port = requested.Port ?? PortPicker.First();
                if (port == 0) { settings = requested; Error = "Os_Port"; return false; }
                requested = requested with { Port = port };
                Endpoint end = new(IPAddress.Loopback, port);
                if (requested.Mode == ObsMode.Lan)
                {
                    var failure = NetworkGuard.Check(Net, requested, out var adapter);
                    var code = SecretBox.Open(requested.ProtectedAccessCode);
                    if (failure != null || code == null)
                    {
                        if (old?.Endpoint.Code != null) await Stop();
                        // A port that is taken needs another port in any case, so that is said first.
                        Error = failure != null && old?.Endpoint.Port != port && PortPicker.Taken(port) ? "Os_Port" : failure ?? "Os_Code"; return false;
                    }
                    end = new(adapter!.IP, port, adapter.Prefix, code);
                    requested = requested with { LastIPv4 = adapter.IP.ToString() };
                }
                if (old?.Running == true && old.Endpoint == end)
                {
                    if (settings != requested)
                    {
                        if (!await SettingsStore.Save(requested)) return false;
                        settings = requested;
                    }
                    Error = null; return true;
                }
                if (old != null && (!old.Running || old.Endpoint.Code != null)) await Stop();
                if (id != revision || closed) return false;
                candidate = new(end, Hub);
                try { await candidate.Start(false); } catch (Exception e) { if (old == null && requested.Mode == ObsMode.Local) settings = requested; Error = PortPicker.Reason(e); return false; }
                if (id != revision || closed) return false;
                // A withdrawal that cannot be saved is reported on its own and does not keep the subtitles from this computer.
                bool saved = await SettingsStore.Save(requested);
                if (saved) unsaved = false;
                else if (!unsaved || requested.Mode == ObsMode.Lan) { Error = "Os_Fail"; return false; }
                await Stop();
                if (id != revision || closed) return false;
                candidate.AddressPending = requested.Mode == ObsMode.Lan &&
                    (newUrl || settings.LastIPv4 != null && settings.LastIPv4 != requested.LastIPv4);
                settings = requested; host = candidate; candidate.Activate(); candidate.SaveLauncher(); candidate = null; Error = null; return true;
            }
            catch
            {
                if (host?.Endpoint.Code != null) { host.Revoke(); await host.DisposeAsync(); host = null; }
                Error = "Os_Fail"; Log.Event(LogCode.Host); return false;
            }
            finally { if (candidate != null) await candidate.DisposeAsync(); gate.Release(); }
        });
    }
    public async Task Shutdown()
    {
        closed = true; Interlocked.Increment(ref revision); NetworkChange.NetworkAddressChanged -= NetworkChanged;
        host?.Revoke(); await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // The program ends right after LAN was switched off: still write it.
            if (withdrawal is { } last) await SettingsStore.Save(last).ConfigureAwait(false);
            if (host != null) await host.DisposeAsync(); host = null; Hub.Dispose();
        }
        finally { gate.Release(); }
    }
}
