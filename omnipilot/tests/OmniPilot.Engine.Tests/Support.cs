using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace OmniPilot.Engine.Tests;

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

internal sealed class FakeNotifier : INotifier
{
    public readonly ConcurrentQueue<Notice> Shown = new();
    public void Show(Notice n) => Shown.Enqueue(n);
}

internal sealed record Setup
{
    public MockScript? Codex { get; init; }
    public MockScript? Claude { get; init; }
    public MockStep[][] Api { get; init; } = [];
    public string[] Keys { get; init; } = [];
    public ManualTime? Time { get; init; }
    public string? Dir { get; init; }
    public string? CodexPath { get; init; }
    /// <summary>不直接指定程序，在这些文件夹里自动查找。</summary>
    public ProgramPlaces? Places { get; init; }
    public PermissionMode Permission { get; init; } = PermissionMode.Auto;
    /// <summary>已经允许使用屏幕。为 false 时第一次使用会询问。</summary>
    public bool Screen { get; init; } = true;
    /// <summary>用真实的软件索引和打开方式，只有桌面测试使用。</summary>
    public bool RealApps { get; init; }
    /// <summary>代替默认的几个软件。</summary>
    public FakeApps? Apps { get; init; }
    /// <summary>能按名称找到的文件；不填时用示例文件。</summary>
    public string[] Files { get; init; } = [@"C:\sample\报告.docx", @"C:\sample\旧\报告.docx", @"C:\sample\setup-tool.exe"];
}

/// <summary>完整的引擎，全部来源都是模拟的；不读取真实窗口，不打开真实软件。</summary>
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
    public readonly CoreServices Core;
    public readonly EngineServices Engine;
    public readonly MockProgram Codex, Claude;
    public readonly MockApi Api;
    public readonly MemoryVault Vault;
    public readonly FakePower Power = new();
    public readonly FakeVolume Volume = new();
    public readonly FakeLauncher Launcher = new();
    public readonly FakeDesk Desk = new();
    /// <summary>测试工具 probe 实际执行的编号和时间。</summary>
    public readonly ConcurrentQueue<(int N, long At)> Probes = new();
    public Func<int, Task>? OnProbe;
    private readonly bool _keep;

    public Bench(Setup? setup = null)
    {
        var s = setup ?? new();
        (Dir, _keep) = (s.Dir ?? NewDir(), s.Dir is not null);
        Core = new(new CoreOptions { DataDir = Path.Combine(Dir, "data"), ShowOverlay = false, InstallHooks = false, ConfirmPrompt = Prompt, Floater = Floater });
        Core.Notifier.Target = Notices;
        if (s.Screen) Core.Settings.Set(SettingKeys.Screen, "allow");
        Core.Permission = s.Permission;
        (Codex, Claude, Api, Vault) = (new(Dir, "codex", s.Codex), new(Dir, "claude", s.Claude), new(s.Api), new(s.Keys));
        // UsesScreen=true 才会受停止和无进展限制
        Core.Tools.Add(new("probe", "测试", JsonDocument.Parse("""{"type":"object","properties":{"n":{"type":"integer"},"fail":{"type":"boolean"}}}""").RootElement, Risk.Normal, "test", async (a, _, ct) =>
        {
            int n = a.GetProperty("n").GetInt32();
            Probes.Enqueue((n, Environment.TickCount64));
            if (OnProbe is not null) await OnProbe(n).WaitAsync(ct);
            return a.TryGetProperty("fail", out var f) && f.GetBoolean() ? ToolResult.Fail(ResultCode.NotVerified, "没有效果") : ToolResult.Success(new { n });
        }));
        Core.Tools.Add(new("picture", "测试", JsonDocument.Parse("""{"type":"object"}""").RootElement, Risk.ReadOnly, "test", (_, _, _) => Task.FromResult(ToolResult.Success(null, [1, 2, 3]))) { UsesScreen = false });
        Engine = new(Core, new EngineOptions
        {
            CodexPath = s.Places is null ? s.CodexPath ?? MockProgram.Exe : null, ClaudePath = s.Places is null ? MockProgram.Exe : null, Places = s.Places, CodexEnv = Codex.Env, ClaudeEnv = Claude.Env, ApiBase = Api.Base, Vault = Vault,
            Apps = s.RealApps ? null : s.Apps ?? new FakeApps("记事本", "计算器", "Google Chrome", "Google Earth"), Files = new FakeFiles(s.Files),
            Power = Power, Volume = Volume, Launcher = s.RealApps ? null : Launcher, Desk = s.RealApps ? null : Desk, Time = s.Time ?? TimeProvider.System, RetryDelays = [.. Enumerable.Repeat(TimeSpan.FromMilliseconds(20), 3)],
        });
        Engine.Tasks.ObserveOnHandoff = false;
    }

    public int[] Done => [.. Probes.Select(p => p.N)];
    public static MockStep Probe(int n, bool fail = false) => Step.Call("probe", new { n, fail });
    /// <summary>检查一定存在的文件，所以会通过。</summary>
    public MockStep Finish(string summary = "做完了") => FinishStep(summary);
    public static MockStep FinishStep(string summary = "做完了") => Step.Call("finish", new { success = true, summary, checks = new[] { new { kind = "file_exists", value = MockProgram.Exe } } });

    public Task<EngineTask?> Submit(string text, InputChannel channel = InputChannel.Text, string id = "") => Engine.Tasks.SubmitAsync(new(text) { Channel = channel, UtteranceId = id });

    public async Task<EngineTask> Run(string text, InputChannel channel = InputChannel.Text)
    {
        var t = await Submit(text, channel) ?? throw new InvalidOperationException("没有建立任务");
        return await t.Completion.WaitAsync(TimeSpan.FromSeconds(30));
    }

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

internal static class Until
{
    public static async Task True(Func<bool> f, string what, int ms = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!f())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException("没有等到：" + what);
            await Task.Delay(20);
        }
    }

    public static Task Paused(EngineTask t) => True(() => t.Status == TaskState.Paused || t.Ended, "任务暂停");
}
