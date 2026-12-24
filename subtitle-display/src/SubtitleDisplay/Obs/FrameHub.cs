using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using SubtitleDisplay.Captions;

namespace SubtitleDisplay.Obs;
internal record Style(string Font, bool Bold, double EnSize, double TrSize, string EnColor, string TrColor, string BgColor, string EdgeColor, double TextOpacity, double BgOpacity, int Edge, double CenterX, double Width, double Bottom, double Gap)
{
    public static Style Read(AppSettings s, ObsLayoutSettings l)
    {
        double tr = l.FontPct * s.TranslationScale / 100;
        string font = s.FontFamily.Length <= 64 && !s.FontFamily.Any(c => char.IsControl(c) || "\"\\;{}:".Contains(c)) ? s.FontFamily : "Microsoft YaHei UI";
        return new(font, s.Bold, l.FontPct, tr, s.TextColor, s.TranslationColor, s.BackgroundColor, s.EdgeColor, s.TextOpacity / 100, s.BackgroundOpacity / 100, s.Edge, l.CenterXPct, l.WidthPct, l.BottomPct, Math.Max(tr, l.FontPct) * .25);
    }
}
internal record Scene(Cue En, Cue Tr, Style Style, int Order, int Max, double Hold);
internal record Line(string Id, string Text, bool Rtl);
internal record Block(string Role, string Lang, double HideAt, Line[] Lines);
/// <summary>The words behind a block and how many rows they added. For delay samples only, never sent.</summary>
internal record Said(Cue Cue, int Rows);
internal record Frame(string Epoch, long Seq, string Kind, Style Style, Block[] Blocks)
{
    public string Type => "frame";
    [JsonIgnore] public Said? En { get; init; }
    [JsonIgnore] public Said? Tr { get; init; }
    public Frame Current(double t) => this with { Blocks = Blocks.Where(b => b.HideAt > t).ToArray() };
}
internal sealed class Layout(int aspect)
{
    readonly CaptionStream en = new(), tr = new();
    Scene? last;
    public Frame? Frame;
    public bool Advance(Scene scene, double now)
    {
        var style = scene.Style;
        bool reflow = last?.Style != style || last.Max != scene.Max;
        if (reflow)
        {
            var face = new Typeface(new FontFamily(style.Font + ", Microsoft YaHei UI, Microsoft YaHei, Segoe UI"), FontStyles.Normal, style.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
            double width = 1080d * aspect / 1000 * style.Width / 100 - 2 * Math.Round(Math.Max(style.EnSize, style.TrSize) * 10.8 * .3) - 8;
            CaptionStream.WrapFunc Wrap(double size) => text =>
            {
                var flow = TextUtil.IsRtl(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                return TextUtil.Wrap(text, Math.Max(20, width), s => new FormattedText(s, CultureInfo.CurrentUICulture, flow, face, size, Brushes.White, 1).WidthIncludingTrailingWhitespace + (style.Edge == 0 ? 0 : Math.Max(2, size * .1)));
            };
            en.Wrap = Wrap(style.EnSize * 10.8); tr.Wrap = Wrap(style.TrSize * 10.8);
            en.MaxLines = tr.MaxLines = scene.Max; en.Invalidate(); tr.Invalidate();
        }
        en.Hold = tr.Hold = TimeSpan.FromSeconds(scene.Hold);
        bool changed = en.Tick(scene.En, now, last == null) | tr.Tick(scene.Tr, now, last == null) | (last?.Order != scene.Order);
        last = scene; return changed;
    }
    public Frame Next(string epoch, long seq, Scene scene) => new(epoch, seq, "live", scene.Style, Blocks())
    {
        En = new(scene.En, en.Added), Tr = new(scene.Tr, tr.Added)
    };
    Block[] Blocks()
    {
        var result = new List<Block>();
        void Add(CaptionStream s, string role)
        {
            var rows = s.Rows().Select(r => new Line($"{role}-{s.Cue.Segment}-{r.Id}", r.Text, TextUtil.IsRtl(r.Text))).ToArray();
            if (rows.Length > 0) result.Add(new(role, s.Cue.Lang, s.Cue.HideAt, rows));
        }
        Add(en, "en"); Add(tr, "tr"); if (last?.Order == 1) result.Reverse();
        return result.ToArray();
    }
}
internal sealed class FrameHub : IDisposable
{
    readonly string epoch = Guid.NewGuid().ToString("N");
    long seq;
    readonly ConcurrentDictionary<Session, int> pages = new();
    readonly Dictionary<int, Layout> layouts = new();
    readonly BlockingCollection<Scene> input = new(32);
    readonly Thread render;
    Scene current;
    volatile Scene latest;
    volatile bool stop;
    int test;
    public FrameHub(Scene initial)
    {
        latest = current = initial;
        render = new Thread(Loop) { IsBackground = true, Name = "OBS layout" };
        render.SetApartmentState(ApartmentState.STA); render.Start();
    }
    public void Post(Scene s)
    {
        if (s == latest) return;
        latest = s;
        if (!input.TryAdd(s))
        {
            while (input.TryTake(out _)) { }
            input.TryAdd(s); Log.Event(LogCode.Overflow);
        }
    }
    public bool SendTest()
    {
        if (latest.En.HideAt > Clock.Now || latest.Tr.HideAt > Clock.Now) return false;
        if (!pages.IsEmpty) Interlocked.Exchange(ref test, 1);
        return true;
    }
    public void Attach(Session page, int aspect) => pages[page] = aspect;
    public void Drop(Session page) => pages.TryRemove(page, out _);
    /// <summary>Frame numbers. Layout thread only, so also from Offer.</summary>
    public long Next() => ++seq;
    void Loop()
    {
        while (!stop)
        {
            try
            {
                if (input.TryTake(out var next, 16)) current = next;
                double now = Clock.Now;
                bool sample = Interlocked.Exchange(ref test, 0) == 1 && current.En.HideAt <= now && current.Tr.HideAt <= now;
                var groups = pages.ToArray().GroupBy(k => k.Value).ToArray();
                foreach (var key in layouts.Keys.Except(groups.Select(g => g.Key)).ToArray()) layouts.Remove(key);
                foreach (var group in groups)
                {
                    if (!layouts.TryGetValue(group.Key, out var layout)) layouts[group.Key] = layout = new Layout(group.Key);
                    bool changed = layout.Advance(current, now);
                    if (changed || layout.Frame == null) layout.Frame = layout.Next(epoch, Next(), current);
                    Frame? preview = sample ? new(epoch, Next(), "test", current.Style, new Block[]{
                        new("en","en-US",now+10000,new[]{new Line("en-test","Test / 测试",false)}),
                        new("tr","zh-Hans",now+10000,new[]{new Line("tr-test","测试 / Test",false)})}) : null;
                    foreach (var pair in group) pair.Key.Offer(group.Key, layout.Frame, changed, preview, current);
                }
            }
            catch { Log.Event(LogCode.Host); Thread.Sleep(50); }
        }
    }
    public void Dispose() => stop = true;
}
