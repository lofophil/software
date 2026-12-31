using System.Diagnostics;
using System.Management;
using OmniPilot.App.Games;
using OmniPilot.Assist;
using OmniPilot.Assist.Voice;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Engine;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;
using OmniPilot.UI;

namespace OmniPilot.App.Tests;

[Trait("Kind", "Ui")]
public class HostTests
{
    /// <summary>全部模块组装在一起，入口、工具和文字都登记了，启动后不发送模型请求。</summary>
    [Fact]
    public Task EverythingIsAssembledAndIdleCostsNothing() => UiHost.Run(async r =>
    {
        r.Host.Start();
        var entries = r.Core.Ui.Entries.Select(e => e.Id).ToList();
        foreach (var id in new[] { "search", "translate", "solve", "todo", "plugins", "history", "settings", "bar.voice", "bar.shot", "bar.guide" }) Assert.Contains(id, entries);
        Assert.DoesNotContain(r.Core.Ui.Entries, e => r.Core.Text[e.TextKey] == e.TextKey);
        Assert.Contains(r.Core.Tools.All, t => t.Name == GameTool.Name);
        await Until.True(() => r.Codex.Count("start") > 0 && r.Host.Assist.Voice.State == VoiceState.Standby, "准备好");
        Assert.True(r.Page.Mic); // 监听随软件启动
        await Task.Delay(3000);
        Assert.Equal(0, r.Codex.Turns);
        Assert.Equal(0, r.Claude.Turns);
        Assert.Empty(r.Api.Requests);
        Assert.Equal(0, r.Page.Connects);
    });

    /// <summary>从文字要求到完成，经过完整程序。</summary>
    [Fact]
    public Task ATaskRunsThroughTheWholeApp() => UiHost.Run(async r =>
    {
        r.Host.Start();
        var t = (await Task.Run(() => r.Host.Engine.Tasks.SubmitAsync(new("讲一下什么是缓存"))))!;
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(TaskState.Completed, t.Status);
        Assert.Contains("缓存就是", t.Answer);
        Assert.Equal(1, r.Codex.Turns);
        Assert.Equal(TaskState.Completed, r.Core.History.Get(t.Id)!.Status);
    }, codex: new() { Turns = [[Step.Say("缓存就是把常用的内容放在近处。")]] });

    [Fact]
    public Task StopAllEndsEveryTask() => UiHost.Run(async r =>
    {
        r.Host.Start();
        var t = (await Task.Run(() => r.Host.Engine.Tasks.SubmitAsync(new("写一份很长的方案"))))!;
        await Until.True(() => r.Codex.Turns == 1, "开始回答");
        r.Host.StopAll();
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TaskState.Stopped, t.Status);
        Assert.Empty(r.Host.Engine.Tasks.Active);
    }, codex: new() { Turns = [[Step.Hang]] });

    [System.Runtime.InteropServices.DllImport("user32")] private static extern int RegisterHotKey(nint h, int id, uint modifiers, uint key);
    [System.Runtime.InteropServices.DllImport("user32")] private static extern int UnregisterHotKey(nint h, int id);

    /// <summary>快捷键被占用时，欢迎提示不能让用户去按它。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WelcomeOnlyMentionsAWorkingShortcut(bool taken)
    {
        const int id = 0x7100;
        await UiHost.On(() => { if (taken) Assert.NotEqual(0, RegisterHotKey(0, id, 7, 0x71)); return Task.CompletedTask; }); // Ctrl+Alt+Shift+F2
        try
        {
            await UiHost.Run(async r =>
            {
                r.Core.Settings.Set(AppKeys.Welcomed, false);
                r.Host.Start();
                await Until.True(() => r.Host.Ui.Notices.Any(x => x.Title == "OmniPilot 已启动"), "欢迎提示");
                var n = Assert.Single(r.Host.Ui.Notices, x => x.Title == "OmniPilot 已启动");
                Assert.Contains(n.Lines, l => l.StartsWith("语音监听已打开"));
                Assert.Equal(!taken, r.Host.Ui.HotkeyReady);
                Assert.Equal(!taken, n.Text.StartsWith("按 Ctrl+Alt+Shift+F2 打开输入条"));
                Assert.Equal(taken, n.Text.Contains("已被其他软件占用"));
                Assert.Equal(taken, n.Actions.Any(a => a.Id == "hotkey"));
            });
        }
        finally { await UiHost.On(() => { if (taken) _ = UnregisterHotKey(0, id); return Task.CompletedTask; }); }
    }

    /// <summary>没有麦克风时，欢迎提示不能说监听已打开，浮标写明没有麦克风；欢迎只出现一次。</summary>
    /// <summary>首次提示和浮标的实际作用一致：点一下是展开，不是开始对话。</summary>
    [Fact]
    public Task WelcomeSaysWhatAClickOnTheFloaterDoes() => UiHost.Run(r =>
    {
        Assert.Contains("点一下展开，里面可以开始或结束对话", r.Core.Text["app.welcome.floater"]);
        r.Core.Settings.Set(SettingKeys.Language, "en");
        Assert.Contains("click to expand it, then start or end a conversation there", r.Core.Text["app.welcome.floater"]);
        return Task.CompletedTask;
    });

    [Fact]
    public Task WelcomeDoesNotClaimToListenWithoutAMicrophone() => UiHost.Run(async r =>
    {
        r.Core.Settings.Set(AppKeys.Welcomed, false);
        r.Host.Start();
        await Until.True(() => r.Host.Ui.Notices.Any(x => x.Title == "OmniPilot 已启动"), "欢迎提示");
        var n = r.Host.Ui.Notices.Single(x => x.Title == "OmniPilot 已启动");
        Assert.DoesNotContain(n.Lines, l => l.Contains("监听已打开"));
        Assert.Contains(n.Lines, l => l.StartsWith("没有找到麦克风"));
        Assert.True(r.Floater.NoMicrophone);
        Assert.True(r.Core.Settings.Get(AppKeys.Welcomed, false));
    }, micError: "NotFoundError");

    // ---------- 没有 Codex 的电脑 ----------

    /// <summary>1.1.0 第 4 条：没有 Codex 时，语音照样启动，能做基本操作；没有上传和 API 请求。欢迎提示不能说会连接语音服务。</summary>
    [Fact]
    public Task VoiceWorksWithoutAnyModel() => UiHost.Run(async r =>
    {
        r.Core.Settings.Set(AppKeys.Welcomed, false);
        r.Host.Start();
        var voice = r.Host.Assist.Voice;
        await Until.True(() => voice.Basic && voice.State == VoiceState.Standby, "由这台电脑听");
        Assert.True(r.Page.Mic);
        await Until.True(() => r.Host.Ui.Notices.Any(x => x.Title == "OmniPilot 已启动"), "欢迎提示");
        var lines = r.Host.Ui.Notices.Single(x => x.Title == "OmniPilot 已启动").Lines;
        Assert.Contains(lines, l => l.StartsWith("语音监听已打开") && l.Contains("这台电脑"));
        Assert.DoesNotContain(lines, l => l.Contains("上传声音"));

        r.Page.Raise(new("speech") { On = true }); // 真实的页面也是先听到声音，说完再交出这句话
        r.Page.Raise(new("take") { Data = "打开记事本" });
        r.Page.Raise(new("speech"));
        await Until.True(() => r.Launcher.Opened.Contains("app:记事本"), "执行说的话");
        Assert.Equal(0, r.Page.Connects);
        Assert.Empty(r.Api.Requests);
        Assert.False(voice.Uploading);
    }, places: UiHost.Nothing, recognizer: new FakeRecognizer(), keys: ["openai"]);

    /// <summary>没有 Codex，Windows 也没有语音识别：不能说语音可以用。</summary>
    [Fact]
    public Task WelcomeSaysWhenVoiceCannotWork() => UiHost.Run(async r =>
    {
        r.Core.Settings.Set(AppKeys.Welcomed, false);
        r.Host.Start();
        await Until.True(() => r.Host.Ui.Notices.Any(x => x.Title == "OmniPilot 已启动"), "欢迎提示");
        var lines = r.Host.Ui.Notices.Single(x => x.Title == "OmniPilot 已启动").Lines;
        Assert.DoesNotContain(lines, l => l.StartsWith("语音监听已打开"));
        Assert.Contains(lines, l => l.StartsWith("语音现在不能用"));
    }, places: UiHost.Nothing);

    /// <summary>选用 Claude Code、没有 Codex：启动时就知道语音要由这台电脑识别，第一句话不会丢掉。</summary>
    [Fact]
    public Task TheFirstSentenceIsNotLostWhenClaudeIsChosen() => UiHost.Run(async r =>
    {
        MockProgram.Install(Path.Combine(r.Dir, "P", ".local", "bin"), "claude.exe");
        r.Core.Settings.Set(EngineKeys.Source, OmniPilot.Engine.Sources.SourceIds.ClaudeCode);
        r.Host.Start();
        await Until.True(() => r.Host.Assist.Voice.Basic, "还没有说话时就改由这台电脑识别");
        Assert.Equal(0, r.Page.Connects);
        Assert.Equal(0, r.Claude.Turns);
        Assert.True(r.Host.Engine.Router.Usable);
    }, places: UiHost.Nothing, recognizer: new FakeRecognizer());

    private static MainWindow? Main => System.Windows.Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => w.IsVisible);

    /// <summary>
    /// 第 16、17 条：启动后不打开主界面；从输入条、主界面提问，各读一次回答，主界面不自己出现；“打开记事本”不读；读的时候可以停。
    /// </summary>
    [Fact]
    public Task AnswersAreSpokenWhileTheMainWindowStaysHidden() => UiHost.Run(async r =>
    {
        r.Host.Start();
        await UiHost.Pump();
        Assert.Null(Main);

        r.Host.Ui.ShowBar();
        var bar = System.Windows.Application.Current.Windows.OfType<BarWindow>().Single(w => w.IsVisible);
        await bar.SetTextAsync("什么是缓存");
        await bar.RunAsync(bar.Items[^1]);
        await Until.True(() => r.Speaker.Said.Count == 1, "读出输入条的回答");
        Assert.Null(Main);

        r.Host.Ui.ShowMain();
        await UiHost.Pump();
        var main = Main!;
        main.Input.Text = "什么是内存";
        UiHost.Click(UiHost.Button(main, "发送"));
        Assert.False(main.IsVisible); // 提交后马上隐藏
        await Until.True(() => r.Speaker.Said.Count == 2, "读出主界面的回答");
        await Task.Delay(300);
        await UiHost.Pump();
        Assert.Null(Main);
        Assert.Equal(["缓存就是放在近处的常用内容。", "内存就是正在使用的内容。"], r.Speaker.Said);
        Assert.Equal(2, r.Floater.Results.Count);

        var open = (await Task.Run(() => r.Host.Engine.Tasks.SubmitAsync(new("打开记事本"))))!;
        await open.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        await Task.Delay(300);
        Assert.True(open.Direct);
        if (open.Status == TaskState.Completed) Assert.Equal(2, r.Speaker.Said.Count);

        r.Speaker.Long = true;
        var t = (await Task.Run(() => r.Host.Engine.Tasks.SubmitAsync(new("什么是硬盘"))))!;
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        await Until.True(() => r.Floater.Speaking, "正在读");
        var sw = Stopwatch.StartNew();
        r.Core.Stop.Stop(StopReason.StopButton);
        await Until.True(() => r.Speaker.Stopped == 1 && !r.Floater.Speaking, "安静");
        Assert.InRange(sw.ElapsedMilliseconds, 0, 1000);

        r.Floater.Send(FloaterCommand.OpenResult, t.Id); // 点浮标上的结果才打开主界面
        await Until.True(() => Main is not null, "主界面");
    }, codex: new() { Turns = [[Step.Say("缓存就是放在**近处**的常用内容。")], [Step.Say("内存就是正在使用的内容。")], [Step.Say("硬盘用来长期保存。")]] });

    /// <summary>全部模块的文字都能从一种语言换到另一种，不会认成别的句子。固定部分太短的除外。</summary>
    [Fact]
    public Task EveryShownTextCanChangeLanguage() => UiHost.Run(r =>
    {
        var all = (Dictionary<string, Dictionary<string, string>>)typeof(OmniPilot.Core.Store.TextCatalog).GetField("_texts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(r.Core.Text)!;
        object[] args = [.. Enumerable.Range(0, 10).Select(i => $"样品{i}")];
        foreach (var (from, to) in new[] { ("zh", "en"), ("en", "zh") })
        {
            r.Core.Text.Language = to;
            foreach (var (key, text) in all[from])
            {
                var got = r.Core.Text.Again(string.Format(text, args));
                var right = all[from].Where(x => x.Value == text).Select(x => string.Format(all[to][x.Key], args)).ToList();
                if (right.Contains(got)) continue;
                // 只有固定部分太短的（一个英文单词、两个汉字以内）可以不换，但不能换错
                var solid = System.Text.RegularExpressions.Regex.Replace(text, @"\{\d[^{}]*\}|\s", " ");
                int weight = System.Text.RegularExpressions.Regex.Replace(solid, "[A-Za-z']+", "ab").Count(c => c != ' ');
                Assert.True(text.Contains("{0") && got == string.Format(text, args) && weight < 3, $"{from}/{key}：{text} → {got}");
            }
        }
        return Task.CompletedTask;
    });

    /// <summary>AT10-02：左侧全部入口的英文名称都显示得下。</summary>
    [Theory]
    [InlineData("zh")]
    [InlineData("en")]
    public Task EveryEntryFitsTheSideBar(string language) => UiHost.Run(async r =>
    {
        var w = new MainWindow(r.Host.Engine);
        w.Flush();
        await UiHost.Layout(w, 1280, 800);
        UiHost.Shot(w, "main-entries-" + language);
        var entries = w.NavTop.Children.OfType<System.Windows.Controls.Button>().Concat(w.NavBottom.Children.OfType<System.Windows.Controls.Button>()).ToList();
        Assert.Equal(8, entries.Count);
        foreach (var b in entries)
        {
            var t = UiHost.All<System.Windows.Controls.TextBlock>(b).Single();
            var need = new System.Windows.Controls.TextBlock { Text = t.Text, FontSize = t.FontSize, FontFamily = t.FontFamily, FontWeight = System.Windows.FontWeights.Bold };
            need.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            double all = 30 + need.DesiredSize.Width + b.Padding.Left + b.Padding.Right;
            Assert.True(all <= b.ActualWidth, $"“{t.Text}”需要 {all:0}，只有 {b.ActualWidth:0}");
        }
    }, language: language);

    // ---------- 开机启动 ----------

    private sealed class Memory : ISettings
    {
        private readonly Dictionary<string, object?> _v = [];
        public T Get<T>(string key, T def) => _v.TryGetValue(key, out var v) ? (T)v! : def;
        public void Set<T>(string key, T v) { _v[key] = v; Changed?.Invoke(key); }
        public event Action<string>? Changed;
    }

    [Fact]
    public void InstalledVersionStartsWithWindowsAndPortableDoesNot()
    {
        const string exe = @"C:\sample\OmniPilot.exe", command = "\"" + exe + "\" --background";
        var store = new MemoryAutoStart();
        var installed = new AutoStartSetting(new Memory(), store, exe, true);
        installed.Sync();
        Assert.Equal(command, store.Command);
        installed.Enabled = false;
        Assert.Null(store.Command);
        installed.Sync();
        Assert.Null(store.Command); // 用户关掉后，下次启动不会自己打开

        var portable = new AutoStartSetting(new Memory(), store, exe, false);
        portable.Sync();
        Assert.Null(store.Command);
        portable.Enabled = true;
        Assert.Equal(command, store.Command);
        store.Command = "\"D:\\old\\OmniPilot.exe\" --background"; // 换了文件夹
        portable.Sync();
        Assert.Equal(command, store.Command);
        store.Command = "\"D:\\other\\OmniPilot.exe\" --background";
        new AutoStartSetting(new Memory(), store, exe, false).Sync();
        Assert.NotNull(store.Command); // 不删除另一份程序的登记
        store.Blocked = true;
        Assert.True(portable.Blocked);
    }

    // ---------- 单实例 ----------

    [Fact]
    public async Task SecondStartShowsTheFirst()
    {
        var scope = "-test-" + Guid.NewGuid().ToString("N");
        int shown = 0, exits = 0;
        var ready = new TaskCompletionSource();
        var leave = new ManualResetEventSlim();
        var first = Task.Factory.StartNew(() =>
        {
            using var one = SingleInstance.Claim(scope)!;
            one.Show += () => Interlocked.Increment(ref shown);
            one.Exit += () => { Interlocked.Increment(ref exits); leave.Set(); };
            ready.SetResult();
            leave.Wait();
        }, TaskCreationOptions.LongRunning);
        await ready.Task;
        Assert.Null(SingleInstance.Claim(scope));
        await Until.True(() => shown == 1, "显示主界面");
        Assert.True(await Task.Run(() => SingleInstance.AskToExit(scope, TimeSpan.FromSeconds(5))));
        await first;
        Assert.Equal(1, exits);
        await Task.Factory.StartNew(() => { using var again = SingleInstance.Claim(scope); Assert.NotNull(again); }, TaskCreationOptions.LongRunning);
        Assert.True(SingleInstance.AskToExit(scope, TimeSpan.FromSeconds(1))); // 没有在运行
    }
}

/// <summary>运行真正的 OmniPilot.exe，使用单独的数据文件夹、模拟来源，并关闭语音。需要已解锁的桌面。</summary>
[Trait("Kind", "Desktop")]
public class ProcessTests
{
    /// <summary>设置 OMNIPILOT_APP_EXE 后，改为检查发布文件夹中的程序。</summary>
    private static string Exe => Environment.GetEnvironmentVariable("OMNIPILOT_APP_EXE") is { Length: > 0 } published ? Path.GetFullPath(published) : Path.Combine(AppContext.BaseDirectory, "OmniPilot.exe");

    private sealed class Running : IAsyncDisposable
    {
        public readonly string Dir = UiHost.NewDir();
        public readonly MockProgram Codex;
        public Process Process = null!;
        /// <summary>用环境变量代替 --data。</summary>
        public bool UseVariable;
        public string Data => Path.Combine(Dir, "data");

        public Running(bool stayInTray = true)
        {
            Codex = new(Dir, "codex");
            using var c = new CoreServices(new CoreOptions { DataDir = Data, ShowOverlay = false, InstallHooks = false });
            UiHost.Seed(c.Settings);
            c.Settings.Set(AssistKeys.VoiceSource, "text");
            c.Settings.Set(AppKeys.StayInTray, stayInTray);
            c.Settings.Set(EngineKeys.CodexPath, MockProgram.Exe);
            c.Settings.Set(EngineKeys.ClaudePath, MockProgram.Exe);
        }

        public Process Launch(params string[] args)
        {
            var si = new ProcessStartInfo(Exe) { UseShellExecute = false };
            foreach (var a in (UseVariable ? args : ["--data", Data, .. args])) si.ArgumentList.Add(a);
            foreach (var (k, v) in Codex.Env) si.Environment[k] = v;
            si.Environment["OMNIPILOT_DATA"] = UseVariable ? Data : null;
            return Process.Start(si)!;
        }

        public async Task Start(params string[] args)
        {
            Process = Launch(args);
            await Until.True(() => Codex.Count("start") > 0 || Process.HasExited, "启动", 30000);
            Assert.False(Process.HasExited);
        }

        public WindowRef? Main => WindowService.TopLevel().FirstOrDefault(w => w.Pid == Process.Id && w.Title == "OmniPilot" && w.Bounds.Width > 400);
        /// <summary>语音浮标，启动后一直显示。</summary>
        public WindowRef? Floater => WindowService.TopLevel().FirstOrDefault(w => w.Pid == Process.Id && w.Title == "OmniPilot floater");

        /// <summary>启动后只有浮标，再次启动才打开主界面。</summary>
        public async Task OpenMain()
        {
            await Until.True(() => Floater is not null, "浮标");
            Assert.Null(Main);
            using var second = Launch();
            await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(0, second.ExitCode);
            await Until.True(() => Main is not null, "主界面");
        }

        public async ValueTask DisposeAsync()
        {
            if (Process is { HasExited: false }) { Process.Kill(); await Process.WaitForExitAsync(); }
            Process?.Dispose();
            await UiHost.DeleteDir(Dir);
        }
    }

    private static List<int> Children(int pid)
    {
        using var q = new ManagementObjectSearcher($"SELECT ProcessId FROM Win32_Process WHERE ParentProcessId={pid}");
        return [.. q.Get().Cast<ManagementObject>().Select(o => Convert.ToInt32(o["ProcessId"]))];
    }

    private static bool Alive(int pid) { try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch (ArgumentException) { return false; } }

    [System.Runtime.InteropServices.DllImport("user32")] private static extern nint GetWindowLongPtrW(nint h, int index);
    [System.Runtime.InteropServices.DllImport("user32")] private static extern nint GetWindow(nint h, uint what);

    /// <summary>Windows 只给没有主人、不是工具窗口的可见窗口显示任务栏按钮。</summary>
    private static bool HasTaskbarButton(WindowRef w)
    {
        long style = GetWindowLongPtrW(w.Hwnd, -20);
        return (style & 0x40000) != 0 || (style & 0x08000080) == 0 && GetWindow(w.Hwnd, 4) == 0;
    }

    /// <summary>第 17 条：直接启动（和双击一样）也只有浮标，没有主界面和任务栏按钮；再次启动打开主界面，关闭后回到只有浮标。</summary>
    [Fact]
    public async Task OnlyTheFloaterIsVisibleAfterStart()
    {
        await using var r = new Running();
        await r.Start("--no-listen");
        await Until.True(() => r.Floater is not null, "浮标");
        await Task.Delay(1500);
        var windows = WindowService.TopLevel().Where(w => w.Pid == r.Process.Id && !w.Minimized && w.Bounds is { Width: > 0, Height: > 0 }).ToList();
        Assert.True(WindowService.Foreground()?.Pid != r.Process.Id, "启动时抢走了键盘焦点：" + WindowService.Foreground());
        Assert.True(windows.Count == 1 && windows[0].Title == "OmniPilot floater", string.Join("\n", windows.Select(w => $"“{w.Title}” {w.ClassName} {w.Bounds} 样式 {GetWindowLongPtrW(w.Hwnd, -16):x} 扩展 {GetWindowLongPtrW(w.Hwnd, -20):x}")));
        Assert.DoesNotContain(windows, HasTaskbarButton);
        await r.OpenMain();
        Assert.True(HasTaskbarButton(r.Main!)); // 主界面打开时才有任务栏按钮
        WindowService.RequestClose(r.Main!);
        await Until.True(() => r.Main is null, "主界面关闭");
        Assert.NotNull(r.Floater);
    }

    /// <summary>A16：后台启动不显示主界面，再次启动显示它；退出后没有留下自己的进程，别的 Codex 不受影响。</summary>
    [Fact]
    public async Task StartSecondStartAndCleanExit()
    {
        await using var r = new Running();
        var other = new MockProgram(r.Dir, "other");
        using var stranger = Process.Start(new ProcessStartInfo(MockProgram.Exe, "app-server") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, Environment = { [MockScript.FileVariable] = other.Env[MockScript.FileVariable], [MockScript.LogVariable] = other.Env[MockScript.LogVariable] } })!;
        try
        {
            await r.Start("--background");
            await Task.Delay(1000);
            Assert.Null(r.Main);
            var children = Children(r.Process.Id);
            Assert.NotEmpty(children);

            using var second = r.Launch();
            await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            await Until.True(() => r.Main is not null, "主界面");
            Assert.False(r.Process.HasExited);

            // 关闭主界面后仍在托盘中运行
            WindowService.RequestClose(r.Main!);
            await Until.True(() => r.Main is null, "主界面关闭");
            await Task.Delay(500);
            Assert.False(r.Process.HasExited);

            using var exit = r.Launch("--exit");
            await exit.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, exit.ExitCode);
            await r.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, r.Process.ExitCode);
            await Until.True(() => !children.Any(Alive), "子进程结束", 5000);
            Assert.False(stranger.HasExited);
            Assert.Equal(0, r.Codex.Turns);
        }
        finally { if (!stranger.HasExited) stranger.Kill(); }
    }

    /// <summary>build.json 中的启动检查：--show 启动后，不用再次启动就有标题为 OmniPilot 的普通窗口（浮标是工具窗口，检查程序看不到），再用 --exit 退出。</summary>
    [Fact]
    public async Task ShowOpensTheMainWindowAtStart()
    {
        await using var r = new Running { UseVariable = true };
        await r.Start("--no-listen", "--show");
        await Until.True(() => r.Main is { } m && HasTaskbarButton(m), "主界面");
        Assert.NotNull(r.Floater);
        using var exit = r.Launch("--exit");
        await exit.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(0, exit.ExitCode);
        await r.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, r.Process.ExitCode);
    }

    /// <summary>数据文件夹由环境变量指定，显示浮标，再次启动显示主界面，再用 --exit 退出。</summary>
    [Fact]
    public async Task DataFolderFromTheVariableWorksForStartAndExit()
    {
        await using var r = new Running { UseVariable = true };
        await r.Start("--no-listen");
        await r.OpenMain();
        Assert.Equal("1.1.1.0", FileVersionInfo.GetVersionInfo(Exe).FileVersion);
        using var exit = r.Launch("--exit");
        await exit.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(0, exit.ExitCode);
        await r.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, r.Process.ExitCode);
    }

    /// <summary>不留在托盘时，关闭主界面就退出。</summary>
    [Fact]
    public async Task ClosingTheWindowExitsWhenNotStayingInTray()
    {
        await using var r = new Running(stayInTray: false);
        await r.Start();
        await r.OpenMain();
        WindowService.RequestClose(r.Main!);
        await r.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
        Assert.Equal(0, r.Process.ExitCode);
    }

    /// <summary>A16：主程序被强制结束时，子进程也结束；再次启动正常。</summary>
    [Fact]
    public async Task CrashLeavesNothingBehind()
    {
        await using var r = new Running();
        await r.Start("--background");
        var children = Children(r.Process.Id);
        Assert.NotEmpty(children);
        r.Process.Kill();
        await r.Process.WaitForExitAsync();
        await Until.True(() => !children.Any(Alive), "子进程结束", 5000);
        int before = r.Codex.Count("start");
        r.Process.Dispose();
        r.Process = r.Launch("--background");
        await Until.True(() => r.Codex.Count("start") > before, "重新启动", 30000);
        Assert.False(r.Process.HasExited);
    }
}
