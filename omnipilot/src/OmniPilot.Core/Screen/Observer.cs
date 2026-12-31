using System.Collections.Concurrent;
using System.Text;
using FlaUI.Core.Conditions;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;

namespace OmniPilot.Core.Screen;

/// <summary>一次观察。Map 总是有值：没有截图时，控件坐标也按同样的比例给出。</summary>
public sealed record Observation(long Id, WindowRef Window, string? Url, IReadOnlyList<UiNode> Nodes, bool Truncated,
    bool UiaFailed, byte[]? Png, ScaleMap Map)
{
    /// <summary>目标被本软件的窗口挡住，图片中有一部分没有取到。</summary>
    public bool PartialImage { get; init; }

    public UiNode? Node(int id) => id >= 1 && id <= Nodes.Count ? Nodes[id - 1] : null;

    /// <summary>每个控件一行，坐标是截图坐标。名称和内容来自屏幕，只能放进 untrusted_data。</summary>
    public string Describe() => Describe([.. Texts().Select(p => p.Text)]);

    /// <summary>每个控件的名称和内容，依次各一段，已经截短。冒充命令的文字在这里检查，不和坐标混在一起。</summary>
    public IReadOnlyList<TextPart> Texts()
    {
        var parts = new List<TextPart>(Nodes.Count * 2);
        for (int i = 0; i < Nodes.Count; i++)
        {
            var n = Nodes[i];
            // 网页正文的每一行常常是单独的文字控件
            parts.Add(new(Short(n.Name, 120), i > 0 && n.Type == "Text" && Nodes[i - 1] is { Type: "Text" } p && string.IsNullOrEmpty(p.Value)));
            parts.Add(new(n.IsPassword ? "" : Short(n.Value ?? "", 600)));
        }
        return parts;
    }

    /// <summary>texts 和 Texts() 的顺序相同。</summary>
    public string Describe(IReadOnlyList<string> texts)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < Nodes.Count; i++)
        {
            var n = Nodes[i];
            var (x, y) = Map.ToImage(new(n.Bounds.X, n.Bounds.Y));
            sb.Append('[').Append(n.Id).Append("] ").Append(n.Type).Append(' ').Append(Quote(texts[2 * i]));
            if (n.IsPassword) sb.Append(" 密码框");
            else if (texts[2 * i + 1].Length > 0) sb.Append(" = ").Append(Quote(texts[2 * i + 1]));
            sb.Append($" @{Math.Max(0, (int)x)},{Math.Max(0, (int)y)},{(int)(n.Bounds.Width * Map.Scale)},{(int)(n.Bounds.Height * Map.Scale)}");
            if (n.State.Length > 0) sb.Append(' ').Append(n.State);
            if (n.Focused) sb.Append(" focus");
            if (!n.Enabled) sb.Append(" disabled");
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private static string Short(string s, int max) => s.Length > max ? s[..max] + "…" : s;
    private static string Quote(string s) => "“" + s.ReplaceLineEndings("⏎") + "”";
}

/// <summary>读取窗口：先读控件，太少或超时才截图。</summary>
public sealed class Observer(UiaWorker uia, AppRules rules) : IDisposable
{
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromMilliseconds(800);
    /// <summary>能操作的控件少于这个数，就认为控件信息不够用。</summary>
    private const int MinUseful = 3;

    private readonly ConcurrentDictionary<long, Observation> _store = new();
    private readonly ConcurrentDictionary<nint, (string Title, long At, string? Url)> _urls = new();
    /// <summary>超时后再读一次仍然没有回答的窗口。</summary>
    private readonly ConcurrentDictionary<nint, byte> _silent = new();
    private long _lastId = DateTimeOffset.Now.ToUnixTimeSeconds() % 100000 * 1000; // 重启后编号不重复，避免用到旧编号

    /// <summary>本软件中不需要涂黑的窗口（边框和标注，没有内容）。由 Overlay 登记。</summary>
    public ConcurrentDictionary<nint, byte> HarmlessWindows { get; } = new();

    internal UiaWorker Uia => uia;

    /// <summary>有没有屏幕权限。没有时，这里和 Verifier 都不截图，也不读取窗口。</summary>
    public Func<bool> Allowed { get; init; } = () => true;

    public Observation? Get(long id) => Allowed() ? _store.GetValueOrDefault(id) : null;

    public async Task<Observation> ObserveAsync(WindowRef w, bool screenshot, CancellationToken ct)
    {
        var url = await UrlAsync(w, ct).ConfigureAwait(false);
        var started = Environment.TickCount64;
        var (nodes, truncated, failed) = await ReadNodesAsync(w, ct).ConfigureAwait(false);
        // 刚打开或正忙的软件，第一次可能来不及回答，马上再读多半就有了，比截图省额度。连续两次都没有回答的窗口，以后不再多等，直到读到为止
        if (failed && Allowed() && Environment.TickCount64 - started >= ReadTimeout.TotalMilliseconds - 50 && _silent.TryAdd(w.Hwnd, 0)) (nodes, truncated, failed) = await ReadNodesAsync(w, ct).ConfigureAwait(false);
        if (!failed) _silent.TryRemove(w.Hwnd, out _);
        var region = Region(w);
        var map = ScaleMap.For(region);
        int useful = nodes.Count(n => n.IsButtonLike || n.IsTextInput || n.Type is "ListItem" or "TreeItem" or "DataItem" or "Slider");
        byte[]? png = null;
        bool complete = true;
        if (screenshot || failed || useful < MinUseful)
        {
            (var img, complete) = await GrabTargetAsync(w, region, ct).ConfigureAwait(false);
            png = img.ToPng(map.Scale);
        }
        var o = new Observation(Interlocked.Increment(ref _lastId), w, url, nodes, truncated, failed, png, map) { PartialImage = !complete };
        _store[o.Id] = o;
        foreach (var old in _store.Keys.Where(k => k <= o.Id - 12)) _store.TryRemove(old, out _);
        return o;
    }

    internal async Task<(List<UiNode> Nodes, bool Truncated, bool Failed)> ReadNodesAsync(WindowRef w, CancellationToken ct)
    {
        if (!Allowed()) return ([], false, true);
        var popups = WindowService.Popups(w);
        var clip = popups.Aggregate(w.Bounds, (r, p) => r.Union(p.Bounds));
        // 弹出菜单排在前面：它们在最上层，也最可能是下一步的目标
        var roots = popups.Select(p => p.Hwnd).Append(w.Hwnd).ToList();
        try
        {
            return await uia.RunAsync(a => { var n = UiReader.ReadWindow(a, roots, clip, out var cut); return (n, cut, false); }, ReadTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException && UiReader.IsGone(e)) { return ([], false, true); }
    }

    /// <summary>窗口和它的弹出菜单，限制在屏幕范围内。</summary>
    public static PixelRect Region(WindowRef w)
    {
        var r = WindowService.Popups(w).Aggregate(w.Bounds, (a, p) => a.Union(p.Bounds)).Intersect(VirtualDesktop.Current().Bounds);
        return r.IsEmpty ? throw new InvalidOperationException("窗口不在屏幕上") : r;
    }

    /// <summary>截图，并涂黑禁止的窗口和本软件的窗口。涂黑在缩小和发送之前完成。</summary>
    public async Task<RawImage> GrabMaskedAsync(PixelRect region, CancellationToken ct) => (await GrabAsync(region, ct).ConfigureAwait(false)).Image;

    /// <summary>
    /// 给模型看的截图。从主界面发出要求时，本软件的窗口常常挡住目标：被挡住的部分改用目标窗口自己画出的画面，
    /// 不移动窗口，也不会带出其他软件的内容。目标画不出来时仍然涂黑。
    /// </summary>
    public async Task<RawImage> GrabWindowAsync(WindowRef w, PixelRect region, CancellationToken ct) => (await GrabTargetAsync(w, region, ct).ConfigureAwait(false)).Image;

    /// <summary>同上。Complete 为 false 表示目标的画面有一部分没有取到。</summary>
    internal async Task<(RawImage Image, bool Complete)> GrabTargetAsync(WindowRef w, PixelRect region, CancellationToken ct)
    {
        var (img, own, others) = await GrabAsync(region, ct).ConfigureAwait(false);
        if (own.Count == 0) return (img, true);
        bool complete = true;
        // 从最下层到最上层：先是窗口本身，再是它的菜单和对话框
        foreach (var part in WindowService.Popups(w).Append(w).Reverse())
        {
            var covered = own.Select(r => r.Intersect(part.Bounds)).Where(r => !r.IsEmpty).ToList();
            if (covered.Count == 0) continue;
            if (rules.IsForbidden(part, await UrlAsync(part, ct).ConfigureAwait(false))) { foreach (var r in covered) img.FillBlack(r); continue; }
            var (self, whole) = await ScreenGrabber.GrabWindowAsync(part, ct).ConfigureAwait(false);
            complete &= whole;
            foreach (var r in covered) if (self is null) img.FillBlack(r); else img.CopyFrom(self, r);
        }
        foreach (var r in others) img.FillBlack(r);
        return (img, complete);
    }

    /// <summary>Own：本软件窗口涂黑的部分；Others：禁止的窗口涂黑的部分。</summary>
    private async Task<(RawImage Image, List<PixelRect> Own, List<PixelRect> Others)> GrabAsync(PixelRect region, CancellationToken ct)
    {
        if (!Allowed()) throw new InvalidOperationException("没有屏幕权限，没有截图");
        async Task<HashSet<nint>> HiddenAsync(List<WindowRef> all)
        {
            var hidden = new HashSet<nint>();
            foreach (var w in all.Where(w => !w.Minimized && !w.Bounds.Intersect(region).IsEmpty))
                if (!HarmlessWindows.ContainsKey(w.Hwnd) && rules.IsForbidden(w, w.IsOwn ? null : await UrlAsync(w, ct).ConfigureAwait(false)))
                    hidden.Add(w.Hwnd);
            return hidden;
        }
        var before = WindowService.TopLevel();
        var hide = await HiddenAsync(before).ConfigureAwait(false);
        var img = ScreenGrabber.Grab(region);
        // 截图期间窗口可能移动或弹出，前后两次的位置都涂黑
        var after = WindowService.TopLevel();
        hide.UnionWith(await HiddenAsync(after).ConfigureAwait(false));
        List<PixelRect> own = [], others = [];
        foreach (var z in new[] { before, after })
        {
            own.AddRange(ScreenMask.Regions(z, region, w => w.IsOwn && hide.Contains(w.Hwnd), w => !hide.Contains(w.Hwnd) && ScreenMask.IsOpaque(w)));
            others.AddRange(ScreenMask.Regions(z, region, w => !w.IsOwn && hide.Contains(w.Hwnd), w => !hide.Contains(w.Hwnd) && ScreenMask.IsOpaque(w)));
        }
        foreach (var r in own.Concat(others)) img.FillBlack(r);
        return (img, own, others);
    }

    /// <summary>浏览器当前网址；不是浏览器或读不到时返回 null。</summary>
    public async Task<string?> UrlAsync(WindowRef w, CancellationToken ct)
    {
        if (!Browsers.Is(w.Process) || !Allowed()) return null;
        if (_urls.TryGetValue(w.Hwnd, out var c) && c.Title == w.Title && Environment.TickCount64 - c.At < 2000) return c.Url;
        string? url = null;
        try
        {
            url = await uia.RunAsync(a =>
            {
                var p = a.PropertyLibrary.Element;
                var cond = new OrCondition(new PropertyCondition(p.AutomationId, "urlbar-input"), new PropertyCondition(p.AutomationId, "view_1012"),
                    new PropertyCondition(p.Name, "地址和搜索栏"), new PropertyCondition(p.Name, "Address and search bar"),
                    new PropertyCondition(p.Name, "地址栏"), new PropertyCondition(p.Name, "Address bar"));
                return a.FromHandle(w.Hwnd).FindFirstDescendant(cond)?.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault;
            }, TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException && UiReader.IsGone(e)) { }
        _urls[w.Hwnd] = (w.Title, Environment.TickCount64, url);
        return url;
    }

    public void Dispose() => uia.Dispose();
}
