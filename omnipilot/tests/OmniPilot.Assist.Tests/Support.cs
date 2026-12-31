using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OmniPilot.Assist.Voice;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Engine;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;
using OmniPilot.UI;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace OmniPilot.Assist.Tests;

internal static class Startup
{
    [ModuleInitializer]
    internal static void Init() => Dpi.EnsureProcess();
}

internal sealed class FakePrompt : IConfirmPrompt
{
    public readonly ConcurrentQueue<ConfirmRequest> Asked = new();
    public ConfirmAnswer Answer = ConfirmAnswer.Denied;
    public Task<ConfirmResult> AskAsync(ConfirmRequest r, CancellationToken ct) { Asked.Enqueue(r); return Task.FromResult(new ConfirmResult(Answer, ConfirmBy.Mouse)); }
}

/// <summary>真实的确认逻辑，只是不显示卡片。</summary>
internal sealed class RealPrompt : IConfirmPrompt, IVoiceConfirm, OmniPilot.Core.Safety.IConfirmView
{
    public OmniPilot.Core.Safety.ConfirmCenter? Center;
    public bool Waiting => Center!.Waiting;
    public VoiceOffer Offer(VoicePhrase phrase) => Center!.Offer(phrase);
    public string Card => Center!.Card;
    public Task<ConfirmResult> AskAsync(ConfirmRequest r, CancellationToken ct) => Center!.AskAsync(r, ct);
    public void Show(ConfirmRequest r, DateTimeOffset deadline, Action<ConfirmAnswer, ConfirmBy> answer) { }
    public void Close(string id) { }
    /// <summary>卡片上再问了几次。</summary>
    public int Asked;
    public void Again(string id) => Interlocked.Increment(ref Asked);
}

internal sealed class FakeNotifier : INotifier
{
    public readonly ConcurrentQueue<Notice> Shown = new();
    public void Show(Notice n) => Shown.Enqueue(n);
}

/// <summary>代替 OpenAI 的实时语音接口。</summary>
internal sealed class FakeHttp : HttpMessageHandler
{
    public readonly ConcurrentQueue<(string Url, string Key, string Body)> Requests = new();
    public HttpStatusCode Status = HttpStatusCode.Created;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken ct)
    {
        Requests.Enqueue((q.RequestUri!.ToString(), q.Headers.Authorization?.ToString() ?? "", await q.Content!.ReadAsStringAsync(ct)));
        return new(Status) { Content = new StringContent(JsonSerializer.Serialize(new { id = "live_1", transport = new { type = "webrtc", sdp = "answer-sdp" } }), Encoding.UTF8, "application/json") };
    }
}

/// <summary>代替麦克风和 WebRTC。只记录收到的要求，声音是否上传由 Sending 判断。</summary>
internal sealed class FakePage : IVoicePage
{
    public event Action<PageEvent>? Received;
    public string MicError = "";
    public bool Mic, Open, Linked, Audible, Standing, LocalOn, Whole;
    public int Id, Connects, Kept, Replays, Cuts;
    public void Keep() => Kept++;
    public void Replay() => Replays++;
    public void Cut() => Cuts++;
    public readonly ConcurrentQueue<string> Sent = new();
    /// <summary>这一刻说的话会不会离开本机。</summary>
    public bool Sending => Mic && Open && Id > 0;

    public void Raise(PageEvent e) => Received?.Invoke(e);
    public void Microphone(bool on) { Mic = on && MicError.Length == 0; Raise(new("mic") { On = Mic, Error = on ? MicError : "" }); }
    public void Capture(bool on, bool drop = false) => Open = on;
    public void Standby(bool on) => Standing = on;
    public void Local(bool on, bool whole = false) => (LocalOn, Whole) = (on, whole);
    public void Connect(int id) { Id = id; Connects++; Raise(new("offer") { Id = id, Data = "offer-sdp" }); }
    public void Answer(int id, string sdp) { if (id != Id) return; Linked = true; Raise(new("link") { Id = id, On = true }); }
    public void Hang() { Linked = false; Id = 0; }
    public void Play(bool on) => Audible = on;
    public void SendEvent(string json) => Sent.Enqueue(json);
    public void Dispose() { Mic = false; }
}

/// <summary>代替 Windows 语音识别：声音就是要说的文字。</summary>
internal sealed class FakeRecognizer : ILocalRecognizer
{
    public bool Available { get; set; } = true;
    /// <summary>不在这里的都当作词表里的话，把握为 1。</summary>
    public readonly Dictionary<string, LocalText> Results = [];
    public readonly ConcurrentQueue<(string Take, IReadOnlyList<string> Words)> Heard = new();
    public Task<LocalText> HearAsync(string take, IReadOnlyList<string> words, CancellationToken ct)
    {
        Heard.Enqueue((take, words));
        return Task.FromResult(ct.IsCancellationRequested ? LocalText.Nothing : Results.GetValueOrDefault(take) ?? new(take));
    }
    public void Dispose() { }
}

/// <summary>记下浮标上本机语音的状态，其余交给共用的替身。</summary>
internal sealed class SeenFloater(FakeFloater inner) : IFloater
{
    public volatile LocalVoice Local;
    public void SetLocalVoice(LocalVoice v) => Local = v;
    public void SetWork(string? text) => inner.SetWork(text);
    public void SetSpeaking(bool on) => inner.SetSpeaking(on);
    public void SetMicrophone(bool missing) => inner.SetMicrophone(missing);
    public void ShowResult(string title, string text, long taskId) => inner.ShowResult(title, text, taskId);
    public void ShowProblem(string title, string text, long taskId) => inner.ShowProblem(title, text, taskId);
    public void ShowHint(string title, string text) => inner.ShowHint(title, text);
    public PixelRect Bounds => inner.Bounds;
    public event Action? Moved { add => inner.Moved += value; remove => inner.Moved -= value; }
    public event Action<FloaterCommand, long>? Command { add => inner.Command += value; remove => inner.Command -= value; }
}

/// <summary>代替 Windows 朗读：记录要读的文字，不发出声音。Long 为 true 时一直“读”到被停止。</summary>
internal sealed class FakeSpeaker : ISpeaker
{
    public readonly ConcurrentQueue<string> Said = new();
    public bool Long;
    public int Stopped;
    public SpeakEnd End = SpeakEnd.Finished;
    public async Task<SpeakEnd> SpeakAsync(string text, CancellationToken ct)
    {
        Said.Enqueue(text);
        if (!Long) return End;
        try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { Interlocked.Increment(ref Stopped); }
        return SpeakEnd.Stopped;
    }
    public void Dispose() { }
}

internal sealed class FakeLink(string source) : IVoiceLink
{
    public string Source { get; } = source;
    public event Action<LinkEvent>? Received;
    public string? Refuse;
    /// <summary>拒绝的原因是断网。</summary>
    public bool Offline;
    public bool Closed;
    public readonly ConcurrentQueue<(string Text, string? Delegation)> Said = new();
    public Task<string> StartAsync(string offer, CancellationToken ct) => Refuse is { } r ? Task.FromException<string>(new VoiceUnavailableException(r, Offline)) : Task.FromResult("answer-sdp");
    public void OnPageEvent(string json) { }
    public Task SayAsync(string text, string? delegation, CancellationToken ct) { Said.Enqueue((text, delegation)); return Task.CompletedTask; }
    public ValueTask DisposeAsync() { Closed = true; return ValueTask.CompletedTask; }
    public void Raise(string kind, string text = "", string id = "", double seconds = 0) => Received?.Invoke(new(kind, text, id, seconds));
}

internal sealed record Setup
{
    public MockScript? Codex { get; init; }
    public MockStep[][] Api { get; init; } = [];
    public string[] Keys { get; init; } = [];
    public string? Dir { get; init; }
    public PermissionMode Permission { get; init; } = PermissionMode.Auto;
    /// <summary>已经允许使用屏幕。为 false 时第一次使用会询问。</summary>
    public bool Screen { get; init; } = true;
    /// <summary>显示真实的状态条、确认卡和标注，只有桌面测试使用。</summary>
    public bool Overlay { get; init; }
    /// <summary>使用本测试程序模拟的实时语音接口。</summary>
    public bool Realtime { get; init; }
    public TimeProvider? Time { get; init; }
    /// <summary>这台电脑没有安装 Codex 和 Claude Code。Claude 为 true 时只装了 Claude Code。</summary>
    public bool Bare { get; init; }
    public MockScript? Claude { get; init; }
    /// <summary>代替 FakePrompt，用真实的规则判断语音回答。</summary>
    public RealPrompt? Confirm { get; init; }
    /// <summary>用真实的软件索引、窗口和这个打开方式，只有桌面测试使用。</summary>
    public OmniPilot.Engine.Direct.ILauncher? RealApps { get; init; }
}

/// <summary>完整的引擎，来源全部是模拟的，不打开真实软件。</summary>
internal sealed class Bench : IAsyncDisposable
{
    public static string NewDir()
    {
        var d = Path.Combine(AppContext.BaseDirectory, "testdata", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(d);
        return d;
    }

    public readonly string Dir;
    public readonly FakePrompt Prompt = new();
    public readonly FakeNotifier Notices = new();
    public readonly FakeFloater Floater = new();
    public readonly SeenFloater Seen;
    public readonly CoreServices Core;
    public readonly EngineServices Engine;
    public readonly MockProgram Codex;
    public readonly MockApi Api;
    public readonly MemoryVault Vault;
    public readonly FakePower Power = new();
    public readonly FakeVolume Volume = new();
    public readonly FakeLauncher Launcher = new();
    public readonly FakeDesk Desk = new();
    /// <summary>测试工具 erase 执行的次数；它是危险操作，执行前一定要确认。</summary>
    public int Erased;
    public string RtNotes => Path.Combine(Dir, "rt-notes.txt");
    public string RtLog => Path.Combine(Dir, "rt-log.txt");
    private readonly bool _keep;

    /// <param name="texts">AssistServices 会自己加入文字；不创建它的测试在这里加入。</param>
    public Bench(Setup? setup = null, bool texts = true)
    {
        var s = setup ?? new();
        (Dir, _keep) = (s.Dir ?? NewDir(), s.Dir is not null);
        Seen = new(Floater);
        Core = new(new CoreOptions { DataDir = Path.Combine(Dir, "data"), ShowOverlay = s.Overlay, InstallHooks = false, ConfirmPrompt = s.Overlay ? null : s.Confirm is { } real ? real : Prompt, Floater = s.Overlay ? null : Seen });
        if (s.Confirm is not null) s.Confirm.Center = new(s.Confirm, Core.StopControl, null);
        Core.Notifier.Target = Notices;
        if (s.Screen) Core.Settings.Set(SettingKeys.Screen, "allow");
        Core.Permission = s.Permission;
        if (texts) { Core.Text.AddDictionary("zh", AssistText.Zh); Core.Text.AddDictionary("en", AssistText.En); }
        (Codex, Api, Vault) = (new(Dir, "codex", s.Codex), new(s.Api), new(s.Keys));
        var claude = new MockProgram(Dir, "claude", s.Claude);
        string Nowhere(string name) => Path.Combine(Dir, "none", name);
        Core.Tools.Add(new("erase", "测试", JsonDocument.Parse("""{"type":"object"}""").RootElement, Risk.MustConfirm, "test", (_, _, _) => { Interlocked.Increment(ref Erased); return Task.FromResult(ToolResult.Success(null)); }) { UsesScreen = false });
        var env = new Dictionary<string, string?>(Codex.Env) { [RealtimeProxy.Notes] = RtNotes, [RealtimeProxy.LogName] = RtLog };
        Engine = new(Core, new EngineOptions
        {
            CodexPath = s.Bare ? null : s.Realtime ? RealtimeProxy.Exe : MockProgram.Exe, ClaudePath = s.Bare && s.Claude is null ? null : MockProgram.Exe, Places = new(Nowhere("L"), Nowhere("R"), Nowhere("P"), ""), CodexEnv = env, ClaudeEnv = claude.Env, ApiBase = Api.Base, Vault = Vault,
            Apps = s.RealApps is not null ? null : new FakeApps("记事本", "计算器", "我的电脑", "Google Chrome"), Files = new FakeFiles(@"C:\sample\报告.docx"),
            Power = Power, Volume = Volume, Launcher = s.RealApps ?? Launcher, Desk = s.RealApps is not null ? null : Desk, Time = s.Time ?? TimeProvider.System, RetryDelays = [.. Enumerable.Repeat(TimeSpan.FromMilliseconds(20), 3)],
        });
    }

    public IReadOnlyList<EngineTask> Tasks => Engine.Tasks.Recent;

    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync();
        Core.Dispose();
        Api.Dispose();
        if (_keep) return;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        for (int i = 0; i < 20 && Directory.Exists(Dir); i++)
            try { Directory.Delete(Dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(50); }
    }
}

/// <summary>语音控制器和替身，时间由测试推动。</summary>
internal sealed class VoiceBench : IAsyncDisposable
{
    public readonly Bench B;
    public readonly FakePage Page = new();
    public readonly ManualTime Time = new(DateTimeOffset.UtcNow);
    public readonly List<FakeLink> Links = [];
    public readonly FakeSpeaker Speaker = new();
    public readonly VoiceController Voice;
    /// <summary>不为空时，订阅语音以这个原因拒绝。</summary>
    public string? Refuse;
    public bool Offline;
    public readonly ConcurrentQueue<VoiceProblem> Problems = new();

    private readonly bool _real;

    /// <param name="real">使用真实时间，和真实的确认卡一起测试时需要。</param>
    /// <param name="local">这台电脑的语音识别；不填时没有。</param>
    public VoiceBench(Setup? setup = null, bool real = false, FakeRecognizer? local = null)
    {
        (B, _real) = (new(setup), real);
        Voice = new(B.Engine, Page, (source, _) => { var l = new FakeLink(source) { Refuse = source == "codex" ? Refuse : null, Offline = Offline }; lock (Links) Links.Add(l); return l; }, Speaker, real ? TimeProvider.System : Time, local);
        Voice.Blocked += Problems.Enqueue;
    }

    public FakeLink Link { get { lock (Links) return Links[^1]; } }
    public string[] Said => [.. Link.Said.Select(s => s.Text)];

    public async Task Advance(double seconds)
    {
        if (_real) { await Task.Delay(TimeSpan.FromSeconds(seconds)); await Voice.Settled(); return; }
        for (double t = 0; t < seconds - 0.001; t += 0.25) { Time.Advance(TimeSpan.FromSeconds(Math.Min(0.25, seconds - t))); await Voice.Settled(); }
    }

    public Task Live() => Until.True(() => Voice.State == VoiceState.Live, "语音连接");

    public async Task Speech(bool on) { Page.Raise(new("speech") { On = on }); await Voice.Settled(); }

    /// <summary>说一段话：声音、转写片段、定稿、停下。不等这句话处理完。</summary>
    public async Task Hear(string text)
    {
        await Speech(true);
        if (Voice.State != VoiceState.Live) await Live();
        await Advance(0.5);
        foreach (var c in text.Chunk(4)) Link.Raise("user_delta", new(c));
        await Voice.Settled();
        await Speech(false);
        await Advance(0.25);
        Link.Raise("user_done", text);
        await Voice.Settled();
    }

    /// <summary>由这台电脑识别时说一句话：和页面发来的消息顺序相同。</summary>
    public async Task HearLocal(string text, double seconds = 1)
    {
        await Speech(true);
        await Advance(seconds);
        Page.Raise(new("take") { Data = text });
        await Speech(false);
        await Until.True(() => !Voice.Recognizing && B.Seen.Local != LocalVoice.Hearing || Voice.State == VoiceState.Off, "识别完");
        await Voice.Settled();
    }

    /// <summary>说一句完整的话并等它处理完。</summary>
    public async Task Say(string text) { await Hear(text); await Advance(4); }

    /// <summary>
    /// 说一句指令，等任务建立；交给模型的还要等它结束。直接打开软件的不等，因为替身不会出现窗口。
    /// 规则判断不了的话由对方判断，这里代替对方请求处理。
    /// </summary>
    public async Task<EngineTask> SayTask(string text)
    {
        int n = B.Tasks.Count;
        await Say(text);
        if (IntentRules.Classify(text, true) == Intent.Unsure && B.Engine.Direct.Match(text) is null) Link.Raise("delegate", text, "h" + n);
        await Until.True(() => B.Tasks.Count > n, "任务：" + text);
        var t = B.Tasks[^1];
        return t.Direct ? t : await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
    }

    public async ValueTask DisposeAsync() { Voice.Dispose(); await B.DisposeAsync(); }
}

internal static class Until
{
    public static async Task True(Func<bool> f, string what, int ms = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!f())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException("没有等到：" + what);
            await Task.Delay(15);
        }
    }
}

/// <summary>所有界面测试共用一个 Application 和界面线程。</summary>
internal static class UiHost
{
    private static readonly Lazy<Application> App = new(() =>
    {
        var ready = new TaskCompletionSource<Application>();
        var t = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Dispatcher.BeginInvoke(() => ready.SetResult(app));
            app.Run();
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return ready.Task.Result;
    });

    public static async Task On(Func<Dispatcher, Task> test) { var d = App.Value.Dispatcher; await d.InvokeAsync(() => test(d)).Task.Unwrap(); }

    public static async Task Run(Setup? setup, Func<Bench, AssistServices, Task> test, AssistOptions? options = null, string theme = "light", string language = "zh")
    {
        await using var b = new Bench(setup, texts: false);
        b.Core.Settings.Set(SettingKeys.Theme, theme);
        b.Core.Settings.Set(SettingKeys.Language, language);
        b.Core.Settings.Set(UiServices.HotkeySetting, "ctrl+alt+shift+f7");
        b.Core.Settings.Set(AssistKeys.TalkHotkey, "ctrl+alt+shift+f9"); // 默认的 Ctrl+Alt+V 在有的电脑上已被占用
        await On(async _ =>
        {
            var ui = new UiServices(b.Engine);
            b.Core.Notifier.Target = b.Notices;
            var assist = new AssistServices(b.Engine, ui, (options ?? new() { Page = new FakePage(), Hotkeys = false }) is var o && o.Speaker is null ? o with { Speaker = new FakeSpeaker() } : o);
            try { await test(b, assist); }
            finally { assist.Dispose(); ui.Dispose(); Application.Current.Resources.MergedDictionaries.Clear(); }
        });
    }

    public static async Task Pump() { for (int i = 0; i < 3; i++) await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }

    public static async Task Layout(Window w, double width = 0, double height = 0)
    {
        var root = (FrameworkElement)w.Content;
        for (int i = 0; i < 2; i++)
        {
            await Pump();
            root.Measure(new(width > 0 ? width : w.Width, height > 0 ? height : double.PositiveInfinity));
            root.Arrange(new(0, 0, width > 0 ? width : w.Width, height > 0 ? height : root.DesiredSize.Height));
            root.UpdateLayout();
        }
    }

    /// <summary>设置了 OMNIPILOT_UI_SHOTS 时把画面存到那个文件夹，供人检查。返回不同颜色的数量。</summary>
    public static int Shot(Window w, string name)
    {
        var root = (FrameworkElement)w.Content;
        const double scale = 1.25;
        var size = new Size(root.RenderSize.Width + root.Margin.Left + root.Margin.Right, root.RenderSize.Height + root.Margin.Top + root.Margin.Bottom);
        int pw = (int)(size.Width * scale), ph = (int)(size.Height * scale);
        var bmp = new RenderTargetBitmap(pw, ph, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen()) dc.DrawRectangle(w.Background == Brushes.Transparent ? Brushes.Gray : w.Background, null, new(size));
        bmp.Render(back);
        bmp.Render(root);
        if (Environment.GetEnvironmentVariable("OMNIPILOT_UI_SHOTS") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
            using var f = File.Create(Path.Combine(dir, name + ".png"));
            png.Save(f);
        }
        var px = new int[pw * ph];
        bmp.CopyPixels(px, pw * 4, 0);
        return px.Distinct().Count();
    }

    public static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is Window w) root = (DependencyObject)w.Content;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is UIElement { Visibility: not Visibility.Visible }) continue;
            if (c is T t) yield return t;
            foreach (var x in All<T>(c)) yield return x;
        }
    }

    /// <summary>读屏软件读到的列表条目名称。</summary>
    public static List<string> ItemNames(Window w)
    {
        var names = new List<string>();
        void Walk(System.Windows.Automation.Peers.AutomationPeer p) { foreach (var c in p.GetChildren() ?? []) { names.Add(c.GetName()); Walk(c); } }
        foreach (var c in All<ItemsControl>(w)) if (System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(c) is { } p) Walk(p);
        return names;
    }

    /// <summary>条目名称不能是内部数据；空白输入框的提示要全部看得到。</summary>
    public static void CheckReadable(Window w)
    {
        Assert.DoesNotContain(ItemNames(w), n => n.Contains(" { ") || n.Contains("OmniPilot.") || n.Contains("System."));
        foreach (var box in All<TextBox>(w).Where(b => b.Text.Length == 0 && b.Tag is string { Length: > 0 }))
        {
            var hint = All<TextBlock>(box).First(t => t.Name == "hint");
            Assert.Equal(box.Tag, hint.Text);
            var need = new TextBlock { Text = hint.Text, FontSize = hint.FontSize, FontFamily = hint.FontFamily, TextWrapping = hint.TextWrapping, Padding = hint.Padding };
            need.Measure(new(hint.TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : hint.ActualWidth, double.PositiveInfinity));
            Assert.True(need.DesiredSize.Width <= hint.ActualWidth + 0.5 && need.DesiredSize.Height <= hint.ActualHeight + 0.5, $"提示“{hint.Text}”需要 {need.DesiredSize}，只有 {hint.RenderSize}");
        }
    }

    public static List<string> Words(Window w) => [.. All<TextBlock>(w).Select(t => t.Text).Where(t => t.Length > 0)];
    public static Button Button(Window w, string text) => All<Button>(w).First(b => b.Content as string == text);
    public static void Click(ButtonBase b) => b.RaiseEvent(new(ButtonBase.ClickEvent, b));
}
