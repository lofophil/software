using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OmniPilot.App.Games;
using OmniPilot.Assist;
using OmniPilot.Assist.Voice;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Engine;
using OmniPilot.Mocks;
using OmniPilot.UI;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace OmniPilot.App.Tests;

internal static class Startup
{
    [ModuleInitializer]
    internal static void Init() => Dpi.EnsureProcess();
}

internal sealed class FakePrompt : IConfirmPrompt
{
    public readonly ConcurrentQueue<ConfirmRequest> Asked = new();
    public ConfirmAnswer Answer = ConfirmAnswer.Approved;
    public Action? Before;
    public Task<ConfirmResult> AskAsync(ConfirmRequest r, CancellationToken ct) { Asked.Enqueue(r); Before?.Invoke(); return Task.FromResult(new ConfirmResult(Answer, ConfirmBy.Mouse)); }
}

/// <summary>代替麦克风：只记录开关，不收声音。</summary>
internal sealed class FakePage : IVoicePage
{
    public event Action<PageEvent>? Received;
    public bool Mic;
    public string MicError = "";
    public int Connects;
    public void Raise(PageEvent e) => Received?.Invoke(e);
    public void Microphone(bool on) { Mic = on && MicError.Length == 0; Raise(new("mic") { On = Mic, Error = on ? MicError : "" }); }
    public void Capture(bool on, bool drop = false) { }
    public void Standby(bool on) { }
    public void Connect(int id) => Connects++;
    public void Answer(int id, string sdp) { }
    public void Hang() { }
    public void Play(bool on) { }
    public void SendEvent(string json) { }
    public void Dispose() => Mic = false;
}

/// <summary>代替 Windows 的语音识别：声音的内容就是文字。</summary>
internal sealed class FakeRecognizer : ILocalRecognizer
{
    public bool Available { get; init; } = true;
    public Task<LocalText> HearAsync(string take, IReadOnlyList<string> words, CancellationToken ct) => Task.FromResult(new LocalText(take));
    public void Dispose() { }
}

/// <summary>代替 Windows 朗读：记录要读的文字，不发出声音。Long 为 true 时一直“读”到被停止。</summary>
internal sealed class FakeSpeaker : ISpeaker
{
    public readonly ConcurrentQueue<string> Said = new();
    public bool Long;
    public int Stopped;
    public async Task<SpeakEnd> SpeakAsync(string text, CancellationToken ct)
    {
        Said.Enqueue(text);
        if (!Long) return SpeakEnd.Finished;
        try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { Interlocked.Increment(ref Stopped); }
        return SpeakEnd.Stopped;
    }
    public void Dispose() { }
}

/// <summary>代替游戏窗口和键盘。</summary>
internal sealed class FakeGame : IGameDevice
{
    public WindowRef? Window = Make("SampleRacer", "示例赛车");
    public bool Front = true;
    public string? Refuse;
    public readonly ConcurrentQueue<(ushort Vk, bool Up, long At)> Sent = new();
    public Action<int>? OnSend;

    public static WindowRef Make(string process, string title, int hwnd = 1) => new(hwnd, 999999, 1, process, title, "Game", new(0, 0, 800, 600), false);
    public WindowRef? Find(string? query) => Window;
    public string? Url;
    public bool InFront(WindowRef w) => Front;
    public Task<string?> UrlAsync(WindowRef w, CancellationToken ct) => Task.FromResult(Browsers.Is(w.Process) ? Url : null);
    public Task<bool> ActivateAsync(WindowRef w, CancellationToken ct) => Task.FromResult(Front);
    public string? Unavailable(WindowRef w) => Refuse;
    public Task MouseStillAsync(CancellationToken ct) => Task.CompletedTask;
    public void Send(ushort vk, bool up) { Sent.Enqueue((vk, up, Environment.TickCount64)); OnSend?.Invoke(Sent.Count); }

    /// <summary>例如“+W -W”。</summary>
    public string Keys => string.Join(" ", Sent.Select(s => (s.Up ? "-" : "+") + (s.Vk is >= 0x30 and <= 0x5A ? ((char)s.Vk).ToString() : s.Vk.ToString("X2"))));
    public IEnumerable<ushort> Held => Sent.GroupBy(s => s.Vk).Where(g => !g.Last().Up).Select(g => g.Key);
}

/// <summary>完整程序，来源、麦克风、键盘和开机启动都用替身。</summary>
internal sealed class Rig
{
    public required string Dir { get; init; }
    public required AppHost Host { get; init; }
    public required MockProgram Codex { get; init; }
    public required MockProgram Claude { get; init; }
    public required MockApi Api { get; init; }
    public required MemoryVault Vault { get; init; }
    public required FakePrompt Prompt { get; init; }
    public required FakePage Page { get; init; }
    public required FakeSpeaker Speaker { get; init; }
    public required FakeFloater Floater { get; init; }
    public required FakeGame Game { get; init; }
    public required MemoryAutoStart Auto { get; init; }
    public required FakeLauncher Launcher { get; init; }
    public CoreServices Core => Host.Core;
}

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

    public static async Task On(Func<Task> test) => await App.Value.Dispatcher.InvokeAsync(test).Task.Unwrap();

    public static string NewDir()
    {
        var d = Path.Combine(AppContext.BaseDirectory, "testdata", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(d);
        return d;
    }

    public static async Task DeleteDir(string dir)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        for (int i = 0; i < 40 && Directory.Exists(dir); i++)
            try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(50); }
    }

    /// <summary>测试使用的快捷键，避免和电脑上其他软件冲突。</summary>
    public static void Seed(ISettings s, string theme = "light", string language = "zh")
    {
        s.Set(SettingKeys.Theme, theme);
        s.Set(SettingKeys.Language, language);
        s.Set(UiServices.HotkeySetting, "Ctrl+Alt+Shift+F2"); // Engine 的测试用 F11，Assist 的用 F7，可以同时运行
        s.Set(AssistKeys.TalkHotkey, "Ctrl+Alt+Shift+F9");
        s.Set(AssistKeys.TranslateHotkey, "Ctrl+Alt+Shift+F8");
        s.Set("app.welcomed", true);
        s.Set(SettingKeys.Screen, "allow");
    }

    public static async Task Run(Func<Rig, Task> test, string theme = "light", string language = "zh", MockScript? codex = null, string[]? keys = null, MockStep[][]? api = null, bool realKeys = false, bool listen = true, string micError = "", Func<string, OmniPilot.Engine.Sources.ProgramPlaces>? places = null, ILocalRecognizer? recognizer = null)
    {
        var dir = NewDir();
        using (var c = new CoreServices(new CoreOptions { DataDir = Path.Combine(dir, "data"), ShowOverlay = false, InstallHooks = false })) Seed(c.Settings, theme, language);
        var (mock, claude, server) = (new MockProgram(dir, "codex", codex), new MockProgram(dir, "claude"), new MockApi(api ?? []));
        var (vault, prompt, page, game, auto, launcher) = (new MemoryVault(keys ?? []), new FakePrompt(), new FakePage { MicError = micError }, new FakeGame(), new MemoryAutoStart(), new FakeLauncher());
        var (speaker, floater) = (new FakeSpeaker(), new FakeFloater());
        try
        {
            await On(async () =>
            {
                var host = new AppHost(new AppOptions
                {
                    Core = new() { DataDir = Path.Combine(dir, "data"), ShowOverlay = false, InstallHooks = false, ConfirmPrompt = prompt, Floater = floater },
                    Engine = new()
                    {
                        CodexPath = places is null ? MockProgram.Exe : null, ClaudePath = places is null ? MockProgram.Exe : null, Places = places?.Invoke(dir), CodexEnv = mock.Env, ClaudeEnv = claude.Env, ApiBase = server.Base, Vault = vault,
                        Apps = new FakeApps("记事本"), Files = new FakeFiles(), Power = new FakePower(), Volume = new FakeVolume(), Launcher = launcher, Desk = new FakeDesk(),
                    },
                    Assist = new() { Page = page, Hotkeys = false, Speaker = speaker, Recognizer = recognizer }, AutoStart = auto, GameKeys = realKeys ? null : game, Tray = false, Listen = listen,
                });
                try { await test(new() { Dir = dir, Host = host, Codex = mock, Claude = claude, Api = server, Vault = vault, Prompt = prompt, Page = page, Speaker = speaker, Floater = floater, Game = game, Auto = auto, Launcher = launcher }); }
                finally
                {
                    // 测试中途失败时窗口还开着，它的定时器会在数据库关闭后读数据，使后面的测试都不能运行
                    foreach (var w in Application.Current.Windows.OfType<SettingsWindow>().ToList()) w.Close();
                    await host.DisposeAsync();
                    Application.Current.Resources.MergedDictionaries.Clear();
                }
            });
        }
        finally { server.Dispose(); await DeleteDir(dir); }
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
    /// <summary>名称为 name 的输入框。</summary>
    public static TextBox Field(Window w, string name) => All<TextBox>(w).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == name);
    /// <summary>填写后离开输入框。</summary>
    public static void Type(TextBox b, string text)
    {
        b.Text = text;
        b.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, 0, b, null) { RoutedEvent = System.Windows.Input.Keyboard.LostKeyboardFocusEvent });
    }
    /// <summary>什么都没有安装的电脑。</summary>
    public static OmniPilot.Engine.Sources.ProgramPlaces Nothing(string dir) => new(Path.Combine(dir, "L"), Path.Combine(dir, "R"), Path.Combine(dir, "P"), "");
    public static Button Button(Window w, string text) => All<Button>(w).First(b => b.Content as string == text);
    public static void Click(ButtonBase b) => b.RaiseEvent(new(ButtonBase.ClickEvent, b));
}

internal static class Until
{
    public static async Task True(Func<bool> f, string what, int ms = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (!f())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException("没有等到：" + what);
            await Task.Delay(20);
        }
    }
}
