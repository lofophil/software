using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace SubtitleDisplay.Reader
{
    /// <summary>
    /// Reads Sunflower's official live caption page (https://app.sunflowerai.io/caption/{room}/{language})
    /// in hidden WebView2 instances owned by this program. New text is pushed instantly by a MutationObserver,
    /// so it works no matter whether the user's Chrome/Edge is minimized, covered or on another tab.
    /// The user's own browser is never touched.
    /// </summary>
    public sealed class CaptionFeed : IDisposable
    {
        public const string DefaultSource = "en-US";

        readonly Dispatcher _ui;
        CoreWebView2Environment? _env;
        HwndSource? _host;
        readonly FeedChannel _en, _tr;
        readonly DispatcherTimer _watchdog;
        string _room = "";
        bool _disposed, _ready, _configLogged;
        Task? _starting;
        double _retry;
        int _attempt;
        internal int InitializationFailures => _attempt;
        internal Func<Task>? BeforeInitialize { get; init; }
        internal bool Alive => !_disposed;
        readonly System.Net.Http.HttpClient _http = new(new System.Net.Http.SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromMilliseconds(LinkCheck.Limit), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        }) { Timeout = TimeSpan.FromMilliseconds(LinkCheck.Limit) };
        readonly LinkCheck _link = new();
        internal bool SiteAnswers => _link.Known && !_link.Down;

        public event EventHandler? Changed;
        public event EventHandler? LanguagesChanged;

        public bool RuntimeAvailable { get; private set; }
        public string RuntimeVersion { get; private set; } = "";
        public bool Started => _ready;
        public string Room => _room;
        public IReadOnlyList<string> SourceLanguages { get; private set; } = Array.Empty<string>();
        public IReadOnlyList<string> TargetLanguages { get; private set; } = Array.Empty<string>();

        public FeedChannel English => _en;
        public FeedChannel Translation => _tr;

        /// <summary>Both channels joined their Sunflower group.</summary>
        public bool Healthy => _en.Joined && _tr.Joined;

        public CaptionFeed(Dispatcher ui)
        {
            _ui = ui;
            _en = new FeedChannel(this, DefaultSource);
            _tr = new FeedChannel(this, "zh-Hans");
            try
            {
                RuntimeVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
                RuntimeAvailable = !string.IsNullOrEmpty(RuntimeVersion);
            }
            catch (Exception)
            {
                RuntimeAvailable = false;
                Log.Event(LogCode.Runtime);
            }
            _watchdog = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromSeconds(1) };
            _watchdog.Tick += (_, _) => Check();
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += Network;
        }

        /// <summary>Base URL override for development (mock caption page).</summary>
        static string? TestSource()
        {
            string? raw = Environment.GetEnvironmentVariable("SUBTITLE_DISPLAY_FEED_BASE");
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SUBTITLE_DISPLAY_DATA")) ||
               !Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "") return null;
            return uri.IsFile && !uri.IsUnc || uri.Scheme == "http" && uri.IsLoopback ? uri.AbsoluteUri : null;
        }
        static readonly string? FeedBase = TestSource();

        internal string UrlFor(string lang)
        {
            if (!string.IsNullOrEmpty(FeedBase))
                return $"{FeedBase}?room={Uri.EscapeDataString(_room)}&lang={Uri.EscapeDataString(lang)}";
            return $"https://app.sunflowerai.io/caption/{Uri.EscapeDataString(_room)}/{Uri.EscapeDataString(lang)}?lines=0";
        }

        /// <summary>Start (or retarget) both channels. Safe to call repeatedly.</summary>
        void Network(object? sender, System.Net.NetworkInformation.NetworkAvailabilityEventArgs e)
        {
            if (e.IsAvailable && !_disposed) _ui.BeginInvoke(new Action(() => { _en.Restored(); _tr.Restored(); Check(); }));
        }
        public void Retry() { _retry = 0; _en.Policy.Wake(Clock.Now, true); _tr.Policy.Wake(Clock.Now, true); Check(); }
        void Check()
        {
            if (_disposed || _room == "") return;
            if (!_ready) { if (Clock.Now >= _retry) _ = Ensure(); return; }
            foreach (var c in new[] { _en, _tr }) c.Watchdog(_env!, _host!.Handle);
            Ask();
            Tidy();
        }

        // When the network stops without closing anything, the page goes on saying "connected". So the site is asked for the
        // headers of its start page now and then, and only while no words arrive. Nothing is sent but the request itself.
        async void Ask()
        {
            if (!Uri.TryCreate(UrlFor(_en.Language), UriKind.Absolute, out var page) || page.IsFile) return;
            double begun = Clock.Now;
            if (!_link.Begin(begun, Math.Max(_en.Received, _tr.Received))) return;
            bool answered = false;
            try
            {
                using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Head, new Uri(page, "/"));
                using var response = await _http.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                answered = true;      // any status will do: the site is there
            }
            catch (Exception e) when (e is System.Net.Http.HttpRequestException or OperationCanceledException or ObjectDisposedException) { }
            if (_disposed) return;
            bool before = _link.Down;
            _link.End(Clock.Now, answered, Math.Max(_en.Received, _tr.Received));
            if (before == _link.Down)
            {
                // Asked again at once instead of on the next tick: the user should know within 10 s.
                if (!answered && !_link.Down) { await Task.Delay((int)LinkCheck.Again + 20); if (_ready && !_disposed) Ask(); }
                return;
            }
            Log.Event(LogCode.Channel, _link.Down ? 1 : 0);
            _en.Link(!_link.Down); _tr.Link(!_link.Down);
            RaiseChanged();
        }

        // Every new caption replaces text nodes, but the page allocates so little otherwise that the browser hardly ever
        // collects them: about 2 KB stay behind per update, up to 100 MB. So each page is asked to collect in turn, in a
        // pause if there is one. It takes 10 to 30 ms.
        internal double TidyEvery { get; init; } = 300000;
        const double TidyPause = 300;
        double _tidied = Clock.Now;
        bool _tidyTranslation;
        internal int Tidied { get; private set; }
        async void Tidy()
        {
            double now = Clock.Now, waited = now - _tidied;
            if (waited < TidyEvery / 2 || waited < TidyEvery && now - Math.Max(_en.Received, _tr.Received) < TidyPause) return;
            _tidied = now;
            var channel = _tidyTranslation ? _tr : _en; _tidyTranslation = !_tidyTranslation;
            if (channel.Joined && await channel.Collect()) Tidied++;
        }
        public void Stop()
        {
            _room = ""; _watchdog.Stop(); _en.Clear(); _tr.Clear();
            if (_ready) { _ready = false; _en.Dispose(); _tr.Dispose(); _host?.Dispose(); _host = null; _env = null; }
        }
        public Task StartAsync(string room, string translationLang)
        {
            if (!RuntimeAvailable || _disposed || !RoomUrl.Valid(room)) return Task.CompletedTask;
            if (room != _room)
            {
                _room = room; _configLogged = false; _link.Reset();
                SourceLanguages = TargetLanguages = Array.Empty<string>();
                _en.Language = DefaultSource; _en.Clear(); _tr.Clear();
            }
            _tr.Language = translationLang;
            _watchdog.Start();
            return Ensure();
        }
        Task Ensure()
        {
            if (_ready) { _en.Navigate(false); _tr.Navigate(false); return Task.CompletedTask; }
            return _starting ??= Initialize();
        }
        async Task Initialize()
        {
            await Task.Yield();
            try
            {
                if (_disposed) return;
                if (BeforeInitialize != null) await BeforeInitialize();
                var options = new CoreWebView2EnvironmentOptions(
                    // this embedded browser only: keep the caption page running at full speed while hidden
                    "--disable-background-timer-throttling --disable-renderer-backgrounding " +
                    "--disable-backgrounding-occluded-windows " +
                    "--disable-features=CalculateNativeWinOcclusion,IntensiveWakeUpThrottling " +
                    "--autoplay-policy=user-gesture-required");
                var dataDir = Path.Combine(AppSettings.LocalDataDirectory, "WebView2");
                var env = await CoreWebView2Environment.CreateAsync(null, dataDir, options).WaitAsync(TimeSpan.FromSeconds(20));
                if (_disposed) return;
                // hidden parent window for the two browser controllers (never shown)
                var p = new HwndSourceParameters("SubtitleDisplayFeedHost")
                {
                    WindowStyle = unchecked((int)0x80000000), // WS_POPUP, not visible
                    Width = 1280,
                    Height = 720,
                    PositionX = -20000,
                    PositionY = -20000,
                };
                _host = new HwndSource(p);
                await _en.InitAsync(env, _host.Handle);
                await _tr.InitAsync(env, _host.Handle);
                if (_disposed) throw new ObjectDisposedException("Feed");
                _env = env; _ready = true; _attempt = 0;
                if (_room != "") { _en.Navigate(true); _tr.Navigate(true); }
            }
            catch
            {
                _ready = false; _env = null; _en.Dispose(); _tr.Dispose(); _host?.Dispose(); _host = null;
                _retry = Clock.Now + Math.Min(5, 1 << Math.Min(3, _attempt++)) * 1000;
                Log.Event(LogCode.Launch);
            }
            finally { _starting = null; }
        }

        public void SetTranslationLanguage(string lang)
        {
            if (string.Equals(_tr.Language, lang, StringComparison.OrdinalIgnoreCase)) return;
            _tr.Language = lang;
            if (Started && _room != "") _tr.Navigate(force: true);
        }

        internal void OnConfig(string[] source, string[] target, bool log = true)
        {
            if (!log && _configLogged || source.Length == 0 && target.Length == 0) return;
            _configLogged |= log;
            if (SourceLanguages.SequenceEqual(source) && TargetLanguages.SequenceEqual(target)) return;

            SourceLanguages = source;
            TargetLanguages = target;
            if (source.Length > 0 && !string.Equals(source[0], _en.Language, StringComparison.OrdinalIgnoreCase))
            {
                _en.Language = source[0];
                _en.Navigate(force: true);
            }
            LanguagesChanged?.Invoke(this, EventArgs.Empty);
        }

        internal void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            _disposed = true;
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= Network;
            _watchdog.Stop();
            _en.Dispose();
            _tr.Dispose();
            _host?.Dispose();
            _http.Dispose();
        }

        // Structure of the page for the diagnosis: never any text.
        internal const string Structure = @"
(() => {
  const name = e => e.tagName.toLowerCase() + [...e.classList].filter(c => /^[\w:.\/\[\]-]{1,40}$/.test(c)).slice(0, 8).map(c => '.' + c).join('');
  const found = new Map(); let shadows = 0, frames = 0;
  const walk = root => root.querySelectorAll('*').forEach(e => {
    if (e.shadowRoot) { shadows++; walk(e.shadowRoot); }
    if (e.tagName === 'IFRAME') frames++;
    if (/^(SCRIPT|STYLE|NOSCRIPT|TITLE)$/.test(e.tagName)) return;
    const own = [...e.childNodes].filter(n => n.nodeType === 3).reduce((n, t) => n + t.data.trim().length, 0);
    if (!own) return;
    const key = name(e.parentElement || e) + ' > ' + name(e), x = found.get(key) || { n: 0, chars: 0 };
    x.n++; x.chars += own; found.set(key, x);
  });
  walk(document);
  return {
    path: location.pathname.split('/').map((p, i) => i === 2 ? '*' : p).join('/'), query: [...new URLSearchParams(location.search).keys()],
    ready: document.readyState, visible: document.visibilityState, captions: document.querySelectorAll('p.transcript-text').length,
    shadows, frames, text: [...found].slice(0, 30).map(([at, x]) => ({ at, n: x.n, chars: x.chars }))
  };
})()";

        // Injected into the caption page (our own embedded browser only).
        internal const string Script = @"
(() => {
  if (window !== window.top) return;
  const post = (o) => { try { window.chrome.webview.postMessage(JSON.stringify(o)); } catch (e) {} };
  const log = console.log.bind(console);
  let lost = false;
  console.log = function (...a) {
    try {
      const s = typeof a[0] === 'string' ? a[0] : '';
      // After a loss the page connects again by itself and says only that. By then it has joined its groups again.
      if (s.indexOf('Joined group') >= 0 || lost && s.indexOf('[EVENT] ""connected""') >= 0) { lost = answered = false; post({ type: 'status', state: 'joined' }); }
      else if (s.indexOf('""disconnected""') >= 0 || s.indexOf('""stopped""') >= 0) { lost = true; post({ type: 'status', state: 'disconnected' }); }
      else if (s.indexOf('Loaded room configuration') >= 0 && a[1])
        post({ type: 'config', source: a[1].source_languages || [], target: a[1].target_languages || [] });
    } catch (e) {}
    return log(...a);
  };
  let last = null, answered = true, known = new WeakSet();
  // After a join the page may write the same words again. That is its answer: nothing was said meanwhile.
  const caption = n => n.nodeType === 1 && (n.matches('p.transcript-text') || !!n.querySelector('p.transcript-text'));
  const written = rs => rs.some(r => (r.target.nodeType === 1 ? r.target : r.target.parentElement)?.closest('p.transcript-text') || [...r.addedNodes].some(caption));
  // kept: paragraphs that were already there at the previous look. added: new ones behind the last of them, tail: their length.
  const read = rs => {
    let t = '', kept = 0, added = 0, tail = 0;
    const present = [];
    document.querySelectorAll('p.transcript-text').forEach(p => {
      const x = (p.textContent || '').trim();
      if (!x) return;
      t += (t ? ' ' : '') + x;
      present.push(p);
      if (known.has(p)) { kept++; added = tail = 0; } else tail += x.length + (added++ ? 1 : 0);
    });
    known = new WeakSet(present);
    if (t === 'Captions by Sunflower AI') t = '';
    if(t.length>16384)t=t.slice(-16384);
    if (t !== last || !answered && t && rs && written(rs)) { last = t; answered = true; post({ type: 'text', text: t, added: kept ? added : 0, tail }); }
  };
  const start = () => {
    new MutationObserver(read).observe(document.documentElement, { subtree: true, childList: true, characterData: true });
    read();
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();";
    }

    /// <summary>One hidden caption page (one language).</summary>
    public sealed class FeedChannel : IDisposable
    {
        readonly CaptionFeed _owner;
        CoreWebView2Controller? _ctl;
        CoreWebView2? _web;
        public JoinPolicy Policy { get; private set; } = new();
        public long Generation { get; private set; }
        bool rebuilding, broken;
        double restored;
        ulong navigation;
        public double Received { get; private set; }
        /// <summary>When this page last brought words. Negative infinity: never since it was chosen.</summary>
        public double Delivered { get; private set; } = double.NegativeInfinity;
        string _loadedUrl = "";
        public string Language { get; set; }
        public bool Joined => Policy.Live;
        public string RawText { get; private set; } = "";
        public PanelSnapshot Snapshot { get; private set; } = PanelSnapshot.Empty;

        internal FeedChannel(CaptionFeed owner, string lang)
        {
            _owner = owner;
            Language = lang;
        }

        internal async Task InitAsync(CoreWebView2Environment env, IntPtr parent)
        {
            var opts = env.CreateCoreWebView2ControllerOptions();
            opts.IsInPrivateModeEnabled = true;
            var pending = env.CreateCoreWebView2ControllerAsync(parent, opts);
            CoreWebView2Controller controller;
            try { controller = await pending.WaitAsync(TimeSpan.FromSeconds(20)); }
            catch (TimeoutException)
            {
                _ = pending.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Close(); }, TaskScheduler.FromCurrentSynchronizationContext());
                throw;
            }
            if (!_owner.Alive) { controller.Close(); throw new ObjectDisposedException("Feed"); }
            _ctl = controller;
            _ctl.Bounds = new System.Drawing.Rectangle(0, 0, 1280, 720);
            _ctl.IsVisible = true;
            _web = _ctl.CoreWebView2;
            _web.IsMuted = true;
            _web.Settings.AreDevToolsEnabled = false;
            _web.Settings.AreDefaultContextMenusEnabled = false;
            _web.Settings.IsStatusBarEnabled = false;
            _web.Settings.AreBrowserAcceleratorKeysEnabled = false;
            await _web.AddScriptToExecuteOnDocumentCreatedAsync(CaptionFeed.Script).WaitAsync(TimeSpan.FromSeconds(10));
            _web.WebMessageReceived += OnMessage;
            var web = _web;
            web.NavigationStarting += (_, e) =>
            {
                if (web != _web || e.Uri != _loadedUrl || e.IsRedirected || navigation != 0) { e.Cancel = true; return; }
                navigation = e.NavigationId;
            };
            web.ContentLoading += (_, e) => { if (web == _web && navigation == e.NavigationId) Policy.Progress(Clock.Now); };
            web.DOMContentLoaded += (_, e) => { if (web == _web && navigation == e.NavigationId) Policy.Progress(Clock.Now); };
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.ProcessFailed += (_, e) => { if (web == _web) { broken = true; Policy.Failed(Clock.Now); _owner.RaiseChanged(); } };
            web.NavigationCompleted += (_, e) =>
            {
                if (web == _web && navigation == e.NavigationId && !e.IsSuccess) { Policy.Failed(Clock.Now); _owner.RaiseChanged(); }
            };
            _web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny; // no mic / camera
            _web.NewWindowRequested += (_, e) => e.Handled = true;
        }

        // Responses matter while a page loads: progress, and the language list as a second source. After that the handler
        // must go. For its sake WebView2 keeps the body of every response in the page's process, and the connection that
        // brings the captions is one response that never ends: over 100 MB in the end.
        bool _listening;
        void Listen(bool on)
        {
            if (_web == null || _listening == on) return;
            _listening = on;
            if (on) _web.WebResourceResponseReceived += OnResponse; else _web.WebResourceResponseReceived -= OnResponse;
        }
        internal async Task<bool> Collect()
        {
            try
            {
                if (_web == null) return false;
                await _web.CallDevToolsProtocolMethodAsync("HeapProfiler.collectGarbage", "{}");
                return true;
            }
            catch (Exception) { Log.Event(LogCode.Runtime); return false; }   // the page closed meanwhile, or does not offer it: reading goes on
        }
        /// <summary>
        /// What the page is made of, to find out why nothing can be read. Tags, class names, counts and lengths only:
        /// no text, and the room code in the address is replaced.
        /// </summary>
        internal async Task<string> Describe()
        {
            try
            {
                if (_web == null || _loadedUrl == "") return "{\"page\":\"none\"}";
                return await _web.ExecuteScriptAsync(CaptionFeed.Structure).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception e) { Log.Event(LogCode.Runtime); return "{\"page\":\"" + e.GetType().Name + "\"}"; }
        }
        public void Clear()
        {
            _loadedUrl = ""; Generation++; Policy = new(); RawText = ""; Snapshot = PanelSnapshot.Empty;
            Delivered = double.NegativeInfinity; EndBurst();
            try { _web?.Stop(); } catch { }
        }
        public void Restored()
        {
            if (Joined) restored = Clock.Now + 5000;
            else Policy.Wake(Clock.Now);
        }

        // What was said while the network stood still arrives all at once when it goes on. It is out of date by then, so the
        // first words afterwards are held back until it is clear whether more come right behind them.
        const double BurstGap = 150, BurstLimit = 1500;
        bool _interrupted;
        int _burst;
        void EndBurst() { _interrupted = false; _burst = 0; }
        /// <summary>The network stands still although the page has not noticed, or it goes on.</summary>
        internal void Link(bool up)
        {
            double now = Clock.Now;
            if (!up) { if (Policy.Unreachable(now)) { _interrupted = true; _burst = 0; } }
            else if (Policy.Cut) { if (_burst == 0) Policy.Reachable(now); }      // with a burst under way, its end decides
            else if (!Joined) Policy.Wake(now, true);                             // a page that got no answer is opened anew
        }
        void Publish(Appended added) => Snapshot = new PanelSnapshot(true, Generation.ToString(), RawText, Language, added);
        async void Burst(Appended added)
        {
            long id = Generation; double begun = Received;
            do await Task.Delay(30); while (id == Generation && _burst > 0 && Clock.Now - Received < BurstGap && Clock.Now - begun < BurstLimit);
            if (id != Generation || _burst == 0 || !_owner.Alive) return;
            bool backlog = _burst > 1;
            EndBurst();
            if (backlog)
            {
                // History, like the text a page shows when it joins. A new generation makes it the baseline.
                double now = Received = Clock.Now;
                if (!Policy.Reachable(now)) Policy.CaughtUp(now);
                Generation++; Publish(default);
            }
            else { Policy.Reachable(Received - 1000); Publish(added); }           // one update may be new: the usual rules after a join
            _owner.RaiseChanged();
        }
        /// <summary>Connected, but the browser shows speech that never came here: opened again, at most once a minute.</summary>
        internal void Reopen(double now, bool always = false) { if (Joined && (always || now - Policy.StartedAt >= 60000)) Navigate(true); }
        internal void Navigate(bool force)
        {
            if (_web == null || _owner.Room == "") return;
            string url = _owner.UrlFor(Language);
            if (!force && _loadedUrl == url) return;
            if (url != _loadedUrl) { Policy = new(); Delivered = double.NegativeInfinity; }
            _loadedUrl = url; Generation++; navigation = 0; restored = 0; EndBurst();
            RawText = ""; Snapshot = PanelSnapshot.Empty;
            Policy.Navigate(Clock.Now);
            Listen(true);
            try { _web.Navigate(url); } catch { broken = true; Policy.Failed(Clock.Now); }
            _owner.RaiseChanged();
        }
        internal async void Watchdog(CoreWebView2Environment env, IntPtr parent)
        {
            if (rebuilding || !_owner.Alive) return;
            if (_listening && Joined && (_owner.TargetLanguages.Count > 0 || Clock.Now - Policy.JoinedAt > 60000)) Listen(false);
            if (restored != 0 && Clock.Now >= restored) { Navigate(true); return; }
            if (!Policy.Due(Clock.Now)) return;
            try
            {
                if (broken)
                {
                    rebuilding = true;
                    Dispose(); await InitAsync(env, parent); broken = false;
                }
                Navigate(true);
            }
            catch { broken = true; Policy.Failed(Clock.Now); }
            finally { rebuilding = false; }
        }
        void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            // Not a plain comparison: soon after opening, the page adds its display settings to its own address.
            if (_web == null || _loadedUrl == "" || !PageUrl.Same(_loadedUrl, e.Source) || !_owner.Alive || navigation == 0) return;
            double arrival = Clock.Now;
            string json;
            try { json = e.TryGetWebMessageAsString(); } catch { return; }
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                switch (root.GetProperty("type").GetString())
                {
                    case "text":
                        RawText = root.GetProperty("text").GetString() ?? "";
                        Received = arrival; restored = 0;
                        if (RawText.Length > 0) Delivered = arrival;
                        Appended fresh = root.TryGetProperty("added", out var added) && root.TryGetProperty("tail", out var tail) ? new(added.GetInt32(), tail.GetInt32()) : default;
                        if (_interrupted && Joined && arrival - Policy.JoinedAt > 10000) EndBurst();      // nothing was left to come
                        if (_interrupted) { if (_burst++ == 0) Burst(fresh); break; }
                        Policy.Text(Received, RawText.Length != 0);
                        Publish(fresh);
                        _owner.RaiseChanged();
                        break;
                    case "status":
                        string state = root.GetProperty("state").GetString() ?? "";
                        if (state == "joined")
                        {
                            restored = 0;
                            if (Policy.Joined(Clock.Now)) { Generation++; if (_burst > 0) Publish(default); EndBurst(); }
                            (_owner.English == this ? _owner.Translation : _owner.English).Policy.Wake(Clock.Now);
                        }
                        else if (state == "disconnected") { Policy.Lost(Clock.Now); Generation++; EndBurst(); }
                        _owner.RaiseChanged();
                        break;
                    case "config":
                        Policy.Progress(Clock.Now);
                        _owner.OnConfig(ReadArray(root, "source"), ReadArray(root, "target"));
                        break;
                }
            }
            catch (Exception) { Log.Event(LogCode.Message); }
        }

        static string[] ReadArray(JsonElement root, string name) =>
            root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => System.Text.RegularExpressions.Regex.IsMatch(x, @"^[a-zA-Z0-9-]{2,32}$")).ToArray()
                : Array.Empty<string>();

        // Backup source of the room's language list: the page's own request for the room configuration.
        async void OnResponse(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            try
            {
                if (_web == null || _loadedUrl == "") return;
                long id = Generation;
                Policy.Progress(Clock.Now);
                var uri = e.Request.Uri;
                if (uri.IndexOf("/rest/v1/rooms", StringComparison.OrdinalIgnoreCase) < 0 ||
                    uri.IndexOf("source_languages", StringComparison.OrdinalIgnoreCase) < 0) return;
                if (!string.Equals(e.Request.Method, "GET", StringComparison.OrdinalIgnoreCase) || e.Response.StatusCode != 200) return;
                if (_owner.TargetLanguages.Count > 0) return; // already known from the page
                using var stream = await e.Response.GetContentAsync();
                if (stream == null) return;
                using var doc = await JsonDocument.ParseAsync(stream);
                var root = doc.RootElement;
                var row = root.ValueKind == JsonValueKind.Array ? (root.GetArrayLength() > 0 ? root[0] : default) : root;
                if (row.ValueKind != JsonValueKind.Object) return;
                if (id != Generation || _web == null) return;
                _owner.OnConfig(ReadArray(row, "source_languages"), ReadArray(row, "target_languages"), false);
            }
            catch (Exception) { /* backup path only; the page's own log line normally provides the list */ }
        }

        public void Dispose()
        {
            var web = _web; _web = null; _listening = false;
            try { if (web != null) { web.WebMessageReceived -= OnMessage; web.WebResourceResponseReceived -= OnResponse; } } catch { }
            try { _ctl?.Close(); } catch { }
            _ctl = null;
        }
    }
}
