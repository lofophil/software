using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
namespace SubtitleDisplay.Network;

/// <summary>Why: text key for an adapter that cannot be used. Without an address IP is IPAddress.None.</summary>
internal record Adapter(string Id, string Name, IPAddress IP, int Prefix, bool IsPrivate, string Why = "Denied")
{
    public bool HasAddress => !IP.Equals(IPAddress.None);
    public override string ToString() => Name + (HasAddress ? $" · {IP}" : "") + " · " + Loc.Get(IsPrivate ? "Private" : Why);
}
internal enum Rule { Missing, Ready, Conflict, Policy, OwnBlock }
internal interface INetwork
{
    Adapter[] List();
    Rule Inspect(int port);
    Task Run(string command);
    /// <summary>The rule added by this program is still there, whether or not it is enough to open the port.</summary>
    bool HasOwnRule(int port) => Inspect(port) != Rule.Missing;
}
internal sealed class WindowsNetwork : INetwork
{
    public Adapter[] List()
    {
        var result = new List<Adapter>();
        var kinds = new Dictionary<Guid, int>();
        try
        {
            dynamic manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!)!;
            foreach (dynamic connection in manager.GetNetworkConnections())
            {
                Guid id = connection.GetAdapterId();
                int category = (int)connection.GetNetwork().GetCategory();
                kinds[id] = kinds.TryGetValue(id, out int prior) && category != prior ? -1 : category;
            }
        }
        catch { kinds.Clear(); }
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (nic.OperationalStatus != OperationalStatus.Up) { result.Add(new(nic.Id, nic.Name, IPAddress.None, 0, false, "Nic_Down")); continue; }
            bool known = Guid.TryParse(nic.Id, out var id) & kinds.TryGetValue(id, out int category);
            bool priv = known && category == 1;
            int before = result.Count;
            foreach (var addr in nic.GetIPProperties().UnicastAddresses)
            {
                if (addr.Address.AddressFamily != AddressFamily.InterNetwork || addr.PrefixLength == 0 || addr.Address.ToString().StartsWith("169.254.") || IPAddress.IsLoopback(addr.Address)) continue;
                result.Add(new(nic.Id, nic.Name, addr.Address, addr.PrefixLength, priv, known && category == 0 ? "Nic_Public" : "Denied"));
            }
            if (result.Count == before) result.Add(new(nic.Id, nic.Name, IPAddress.None, 0, false, "Nic_NoAddress"));
        }
        return result.OrderByDescending(a => a.IsPrivate).ThenByDescending(a => a.HasAddress).ToArray();
    }
    public const string Name = "SubtitleDisplay OBS Output";
    public static string Command(int port, string action = "add", int? next = null, string? path = null)
    {
        path ??= Environment.ProcessPath!;
        if (path.IndexOfAny(new[] { '"', '\n', '\r', '\0', '%' }) >= 0 || !Path.IsPathFullyQualified(path) || port is < 1024 or > 49151) throw new ArgumentException();
        string filter = $"name=\"{Name}\" dir=in program=\"{path}\" protocol=TCP localport={port} profile=private remoteip=localsubnet";
        return "advfirewall firewall " + (action switch
        {
            "add" => "add rule " + filter + " action=allow edge=no",
            "set" when next is >= 1024 and <= 49151 => "set rule " + filter + " new localport=" + next,
            "delete" => "delete rule " + filter,
            _ => throw new ArgumentException()
        });
    }
    static bool Includes(string? ports, int port)
    {
        if (string.IsNullOrEmpty(ports) || ports == "*") return true;
        foreach (string part in ports.Split(','))
        {
            var bounds = part.Split('-');
            if (int.TryParse(bounds[0], out int lo) && int.TryParse(bounds[^1], out int hi) && lo <= port && port <= hi) return true;
        }
        return false;
    }
    public Rule Inspect(int port)
    {
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!)!;
            if ((int)policy.LocalPolicyModifyState != 0 || !(bool)policy.FirewallEnabled[2] || (bool)policy.BlockAllInboundTraffic[2]) return Rule.Policy;
            int count = 0; bool block = false;
            foreach (dynamic r in policy.Rules)
            {
                if ((int)r.Direction != 1 || ((int)r.Profiles & 2) == 0 || !r.Enabled) continue;
                string? program = r.ApplicationName;
                bool same = string.Equals(program, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
                int proto = r.Protocol;
                if (!same && !string.IsNullOrEmpty(program) && program != "*") continue;
                if (proto != 256 && proto != 6) continue;
                string? ports = proto == 6 ? r.LocalPorts : null;
                if (!Includes(ports, port)) continue;
                bool deny = (int)r.Action == 0;
                bool own = same && (string)r.Name == Name && proto == 6 && ports == port.ToString() && (int)r.Profiles == 2 &&
                    string.Equals((string)r.RemoteAddresses, "LocalSubnet", StringComparison.OrdinalIgnoreCase) &&
                    !r.EdgeTraversal && (string)r.LocalAddresses == "*" && (string)r.RemotePorts == "*" && string.IsNullOrEmpty((string?)r.ServiceName);
                if (own) { count++; block = deny; }
                else if (deny || same) return Rule.Conflict;
            }
            return count switch { 0 => Rule.Missing, 1 => block ? Rule.OwnBlock : Rule.Ready, _ => Rule.Conflict };
        }
        catch { return Rule.Policy; }
    }
    public bool HasOwnRule(int port)
    {
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!)!;
            foreach (dynamic r in policy.Rules)
                if ((int)r.Direction == 1 && (string)r.Name == Name && string.Equals((string?)r.ApplicationName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) &&
                    (int)r.Protocol == 6 && (string?)r.LocalPorts == port.ToString()) return true;
            return false;
        }
        catch { return true; }     // not readable: do not claim that nothing is left
    }
    public async Task Run(string command)
    {
        using var proc = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), command)
        {
            Verb = "runas",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Environment.SystemDirectory
        })!;
        await proc.WaitForExitAsync();
    }
}
internal static class NetworkGuard
{
    public static Adapter? Select(Adapter[] all, ObsSettings s)
    {
        var candidates = all.Where(a => a.Id == s.AdapterId && a.HasAddress).ToArray();
        return candidates.FirstOrDefault(a => a.IP.ToString() == s.LastIPv4) ?? (candidates.Length == 1 ? candidates[0] : null);
    }
    public static string? Check(INetwork net, ObsSettings settings, out Adapter? adapter)
    {
        adapter = Select(net.List(), settings);
        if (adapter == null) return "Os_LanAdapter";
        if (!adapter.IsPrivate) return "Os_LanPublic";
        if (settings.Port is not int port || net.Inspect(port) != Rule.Ready) return "Os_LanFw";
        return null;
    }
}
