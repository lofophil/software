using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace SubtitleDisplay.Obs;
internal static class PortPicker
{
    public static bool Available(int port)
    {
        try
        {
            if (port is < 1024 or > 49151 || IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port == port)) return false;
            using var test = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
            test.Bind(new IPEndPoint(IPAddress.Loopback, port)); return true;
        }
        catch { return false; }
    }
    /// <summary>Another program listens on this port, on any address.</summary>
    public static bool Taken(int port)
    {
        try { return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port == port); }
        catch { return false; }
    }
    /// <summary>Why a listener could not be opened. A port that Windows has reserved is refused and counts as used.</summary>
    public static string Reason(Exception? e)
    {
        for (; e != null; e = e.InnerException)
        {
            if (e is Microsoft.AspNetCore.Connections.AddressInUseException) return "Os_Port";
            if (e is SocketException s)
                return s.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied ? "Os_Port" :
                    s.SocketErrorCode == SocketError.AddressNotAvailable ? "Os_LanAddress" : "Os_Fail";
        }
        return "Os_Fail";
    }
    public static int First() => Enumerable.Range(28150, 10).FirstOrDefault(Available);
}
internal record Endpoint(IPAddress Address, int Port, int Prefix = 32, string? Code = null)
{
    public string Authority => $"{Address}:{Port}";
    public string Url(bool reveal = false) => "http://" + Authority + (Code == null ? "" : "/s/" + (reveal ? Code : "••••••••••••")) + "/overlay";
    public bool Allowed(IPAddress? remote)
    {
        if (remote?.AddressFamily != AddressFamily.InterNetwork) return false;
        if (Code == null) return Address.Equals(IPAddress.Loopback) && remote.Equals(IPAddress.Loopback);
        if (Prefix is < 1 or > 32) return false;
        var x = Address.GetAddressBytes(); var y = remote.GetAddressBytes();
        for (int bit = 0; bit < Prefix; bit++)
            if (((x[bit / 8] ^ y[bit / 8]) & (128 >> (bit % 8))) != 0) return false;
        return true;
    }
    public string Route(string raw)
    {
        if (Code == null) return raw;
        if (raw.Length < 16 || !raw.StartsWith("/s/", StringComparison.Ordinal) || raw[15] != '/') return "";
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Code), Encoding.UTF8.GetBytes(raw.Substring(3, 12))) ? raw[15..] : "";
    }
}
internal sealed class ObsHost(Endpoint endpoint, FrameHub hub) : IAsyncDisposable
{
    readonly ConcurrentDictionary<Session, byte> sessions = new();
    readonly SemaphoreSlim slots = new(9);
    readonly Dictionary<string, Action> unverified = new();
    readonly object sync = new();
    WebApplication? app;
    volatile bool enabled;
    public bool Running => enabled && app?.Lifetime.ApplicationStopping.IsCancellationRequested == false;
    public Endpoint Endpoint => endpoint;
    public Session[] Connected => sessions.Keys.Where(s => s.Live).ToArray();
    public (string Address, DateTime At)? BadCode { get; private set; }
    public bool EverObs { get; private set; }
    // Owned by this listener so a late hello on a retired address cannot
    // acknowledge a different listener's notification.
    public volatile bool AddressPending;
    public bool NeedsRefresh { get; private set; }
    void Identify(Session next)
    {
        lock (sync)
        {
            NeedsRefresh = false;
            foreach (var prior in sessions.Keys)
                if (prior != next && (prior.Page == next.Page || Clock.Now - prior.Beat > 3000)) prior.Close(1001);
            if (sessions.Keys.Count(s => s.Live) > 8) next.Close(4004);
                else if (enabled && next.Obs && next.Live) AddressPending = false;
        }
    }
    static string Asset(string name)
    {
        using var stream = typeof(ObsHost).Assembly.GetManifestResourceStream("SubtitleDisplay.Obs.Web.overlay." + name)!;
        using var reader = new StreamReader(stream); return reader.ReadToEnd().Replace("\r\n", "\n");
    }
    public void SaveLauncher()
    {
        if (endpoint.Code != null) return;
        try
        {
            using var file = typeof(ObsHost).Assembly.GetManifestResourceStream("SubtitleDisplay.Obs.Web.obs-start.html")!;
            using var reader = new StreamReader(file);
            File.WriteAllText(Path.Combine(AppSettings.LocalDataDirectory, "obs-start.html"),
                reader.ReadToEnd().Replace("@port", endpoint.Port.ToString()));
        }
        catch { Log.Event(LogCode.Save); }
    }
    static readonly string Js = Asset("js"), Css = Asset("css");
    static readonly string Html = Asset("html").Replace("/*css*/", Css).Replace("/*js*/", Js);
    static string Hash(string text) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    readonly string policy = $"default-src 'none'; script-src 'sha256-{Hash(Js)}'; style-src 'sha256-{Hash(Css)}'; connect-src ws://{endpoint.Authority} http://{endpoint.Authority}; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
    public async Task Start(bool activate = true)
    {
        if (!endpoint.Allowed(endpoint.Address) || endpoint.Port is < 1024 or > 49151) throw new ArgumentException();
        var b = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = Array.Empty<string>(), ContentRootPath = AppContext.BaseDirectory });
        b.Logging.ClearProviders();
        b.WebHost.UseSockets().UseKestrelCore().ConfigureKestrel(o =>
        {
            o.AddServerHeader = false; o.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(3); o.Limits.MaxRequestBodySize = 0;
            o.Listen(endpoint.Address, endpoint.Port, l =>
            {
                l.Protocols = HttpProtocols.Http1;
                l.Use(next => async c =>
                {
                    Action? oldest = null;
                    lock (sync)
                    {
                        if (unverified.Count >= 32) { var first = unverified.First(); oldest = first.Value; unverified.Remove(first.Key); }
                        unverified[c.ConnectionId] = () => c.Abort();
                    }
                    oldest?.Invoke();
                    try { await next(c); } finally { lock (sync) unverified.Remove(c.ConnectionId); }
                });
            });
        });
        app = b.Build(); app.UseWebSockets(); app.Run(Request);
        try
        {
            await app.StartAsync();
            if (app.Urls.Count != 1 || app.Urls.Single() != "http://" + endpoint.Authority) throw new InvalidOperationException();
            enabled = activate;
        }
        catch { await DisposeAsync(); throw; }
    }
    public void Activate() => enabled = true;
    static async Task Reject(HttpContext c)
    {
        c.Response.StatusCode = 404;
        c.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
        await c.Response.WriteAsync("<!doctype html><html><head><meta charset=utf-8><title></title></head><body></body></html>" + new string(' ', 512));
    }
    async Task Request(HttpContext c)
    {
        try
        {
            var req = c.Request;
            var h = c.Response.Headers;
            h.CacheControl = "no-store"; h["Referrer-Policy"] = "no-referrer"; h.XContentTypeOptions = "nosniff"; h.XFrameOptions = "DENY";
            c.Response.ContentType = "text/html; charset=utf-8";
            if (!enabled || !endpoint.Address.Equals(c.Connection.LocalIpAddress) || !endpoint.Allowed(c.Connection.RemoteIpAddress) ||
                req.Method != "GET" || req.Host.Value != endpoint.Authority || req.ContentLength > 0) { await Reject(c); return; }
            var path = endpoint.Route(c.Features.Get<IHttpRequestFeature>()?.RawTarget ?? "");
            var origin = req.Headers.Origin.ToString();
            bool same = origin == "http://" + endpoint.Authority;
            bool nav = (!req.Headers.TryGetValue("Sec-Fetch-Mode", out var mode) || mode == "navigate") &&
                (!req.Headers.TryGetValue("Sec-Fetch-Dest", out var dest) || dest == "document") && (!req.Headers.ContainsKey("Origin") || same);
            if (path == "/ready.gif" && endpoint.Code == null && !c.WebSockets.IsWebSocketRequest)
            {
                h.ContentSecurityPolicy = "default-src 'none'";
                c.Response.ContentType = "image/gif";
                await c.Response.Body.WriteAsync(Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"));
                return;
            }
            if (path == "/overlay" && nav && !c.WebSockets.IsWebSocketRequest)
            {
                h.ContentSecurityPolicy = policy;
                await c.Response.WriteAsync(Html.Replace("@on", WebUtility.HtmlEncode(Loc.Get("Pg_On"))).Replace("@lost", WebUtility.HtmlEncode(Loc.Get("Pg_Lost")))); return;
            }
            if (path != "/live" || !same || !c.WebSockets.IsWebSocketRequest)
            {
                if (path == "" && endpoint.Code != null) lock (sync)
                    {
                        if (BadCode == null || (DateTime.Now - BadCode.Value.At).TotalSeconds >= 10) BadCode = (c.Connection.RemoteIpAddress!.ToString(), DateTime.Now);
                    }
                await Reject(c); return;
            }
            lock (sync) unverified.Remove(c.Connection.Id);
            using var ws = await c.WebSockets.AcceptWebSocketAsync();
            if (!slots.Wait(0))
            {
                using var timeout = new CancellationTokenSource(500);
                await ws.CloseOutputAsync((System.Net.WebSockets.WebSocketCloseStatus)4004, "", timeout.Token); return;
            }
            var session = new Session(ws, hub, Regex.IsMatch(req.Headers.UserAgent.ToString(), @"\bOBS/\d+", RegexOptions.IgnoreCase)) { Remote = c.Connection.RemoteIpAddress!.ToString(), Identify = Identify, Incompatible = () => NeedsRefresh = true };
            try
            {
                lock (sync) { if (!enabled) return; sessions.TryAdd(session, 0); }
                await session.Serve();
            }
            finally { if (session.Obs && session.Page != "") EverObs = true; sessions.TryRemove(session, out _); slots.Release(); }
        }
        catch { c.Abort(); }
    }
    public void Revoke(int reason = 1001)
    {
        lock (sync) { enabled = false; foreach (var s in sessions.Keys) s.Close(reason); }
    }
    public async ValueTask DisposeAsync()
    {
        Revoke(); var old = app; app = null; if (old == null) return;
        using var timeout = new CancellationTokenSource(1600);
        try { await old.StopAsync(timeout.Token); } catch { Log.Event(LogCode.Host); }
        try { await old.DisposeAsync(); } catch { Log.Event(LogCode.Host); }
    }
}
