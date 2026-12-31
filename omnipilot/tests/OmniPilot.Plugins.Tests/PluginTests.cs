using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace OmniPilot.Plugins.Tests;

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

/// <summary>代替 npm 和 PyPI。</summary>
internal sealed class FakeRegistry : HttpMessageHandler
{
    public readonly ConcurrentQueue<string> Urls = new();
    public Func<string, string?> Answer = _ => null;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken ct)
    {
        Urls.Enqueue(q.RequestUri!.AbsoluteUri);
        return Task.FromResult(Answer(q.RequestUri.AbsoluteUri) is { } s ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(s) } : new(HttpStatusCode.NotFound));
    }
}

internal sealed class Bench : IAsyncDisposable
{
    public readonly string Dir;
    public readonly FakePrompt Prompt = new();
    public readonly FakeNotifier Notices = new();
    public readonly FakeRegistry Registry = new();
    public readonly CoreServices Core;
    public readonly PluginManager Plugins;
    private readonly bool _keep;

    public Bench(string? dir = null, PermissionMode mode = PermissionMode.Auto, TimeSpan? timeout = null)
    {
        (Dir, _keep) = (dir ?? NewDir(), dir is not null);
        Core = new(new CoreOptions { DataDir = Path.Combine(Dir, "data"), ShowOverlay = false, InstallHooks = false, ConfirmPrompt = Prompt });
        Core.Notifier.Target = Notices;
        Core.Settings.Set(SettingKeys.Screen, "allow");
        Core.Permission = mode;
        Plugins = new(Core, new PluginOptions { Registry = Registry, CallTimeout = timeout ?? TimeSpan.FromSeconds(20) });
    }

    public static string NewDir()
    {
        var d = Path.Combine(AppContext.BaseDirectory, "testdata", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(d);
        return d;
    }

    public PluginSource Stdio(string name = "示例笔记插件") => new(name, PluginTransport.Stdio, $"\"{Path.Combine(AppContext.BaseDirectory, "OmniPilot.Plugins.Tests.exe")}\" --plugin \"{Dir}\"");
    public void Mode(string s) => File.WriteAllText(Path.Combine(Dir, "mode.txt"), s);
    public string[] Calls => File.Exists(Path.Combine(Dir, "calls.log")) ? File.ReadAllLines(Path.Combine(Dir, "calls.log")) : [];
    public int Count(string tool) => Calls.Count(l => l.StartsWith(tool + " "));
    public PluginStatus Only => Assert.Single(Plugins.All);

    public async Task<long> InstallAsync(PluginSource s, bool on = true)
    {
        long id = Plugins.Install(await Plugins.InspectAsync(s, default)).Id;
        if (on) await Plugins.SetEnabledAsync(id, true, default);
        return id;
    }

    public Task<ToolResult> Call(long id, string tool, string text = "你好") =>
        Core.Gate.InvokeAsync($"p{id}_{tool}", JsonSerializer.SerializeToElement(new { text }), new ActionContext { TaskId = Core.History.BeginTask("测试", "text", ""), Origin = ActionOrigin.Model }, default);

    public async ValueTask DisposeAsync()
    {
        await Plugins.DisposeAsync();
        Core.Dispose();
        if (_keep) return;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        for (int i = 0; i < 20 && Directory.Exists(Dir); i++)
            try { Directory.Delete(Dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(50); }
    }
}

public class PluginTests
{
    private static async Task Until(Func<bool> f, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!f()) { if (sw.ElapsedMilliseconds > 10000) throw new TimeoutException("没有等到：" + what); await Task.Delay(20); }
    }

    private static readonly string[] Changing = ["write_note", "delete_note", "run_note", "unknown_note"];

    /// <summary>AC10、A15：安装前能看到全部信息；取消不留下任何东西；装好后停用，不能调用。</summary>
    [Fact]
    public async Task ShowsEverythingBeforeInstallingAndStartsOff()
    {
        await using var b = new Bench();
        var p = await b.Plugins.InspectAsync(b.Stdio(), default);
        Assert.Equal(SamplePlugin.Version, p.Version);
        Assert.Equal(["read_note", "write_note", "delete_note", "run_note", "unknown_note"], p.Tools.Select(t => t.Name));
        Assert.Equal(["read_note"], p.Tools.Where(t => t.ReadOnly).Select(t => t.Name)); // 自称只读又标为有破坏性的不算只读
        Assert.Empty(b.Plugins.All);
        Assert.Empty(b.Calls);

        long id = b.Plugins.Install(p).Id;
        Assert.False(b.Only.Record.Enabled);
        var r = await b.Call(id, "read_note");
        Assert.Equal(ResultCode.UnknownTool, r.Code);
        Assert.Empty(b.Calls);
    }

    [Theory]
    [InlineData(PluginTransport.Stdio)]
    [InlineData(PluginTransport.Http)]
    public async Task ReadsFreelyButAsksForEverythingElse(PluginTransport kind)
    {
        await using var b = new Bench(mode: PermissionMode.Auto);
        using var http = kind == PluginTransport.Http ? new SampleHttpPlugin(b.Dir) : null;
        long id = await b.InstallAsync(http is null ? b.Stdio() : new("示例网络插件", kind, http.Url));
        Assert.Equal(PluginState.Ready, b.Only.State);

        var read = await b.Call(id, "read_note", "周三");
        Assert.True(read.Ok, read.Json);
        Assert.Contains("read_note 完成：周三", read.Json);
        Assert.Contains("untrusted_data", read.Json);
        Assert.Empty(b.Prompt.Asked);

        foreach (var t in Changing)
        {
            b.Prompt.Answer = ConfirmAnswer.Denied;
            Assert.Equal(ResultCode.Denied, (await b.Call(id, t)).Code);
            Assert.Equal(0, b.Count(t));
            b.Prompt.Answer = ConfirmAnswer.Approved;
            Assert.True((await b.Call(id, t)).Ok);
            Assert.Equal(1, b.Count(t));
        }
        Assert.Equal(Changing.Length * 2, b.Prompt.Asked.Count);
        Assert.All(b.Prompt.Asked, a => Assert.True(a.Danger));
    }

    [Fact]
    public async Task TurnsOffWhenTheFunctionsChange()
    {
        var dir = Bench.NewDir();
        long id;
        await using (var b = new Bench(dir)) id = await b.InstallAsync(b.Stdio());
        await using (var b = new Bench(dir))
        {
            Assert.True(b.Only.Record.Enabled); // 重新启动后保持启用
            await b.Plugins.StartAsync();
            Assert.Equal(PluginState.Ready, b.Only.State);
        }
        await using (var b = new Bench(dir))
        {
            b.Mode("changed");
            await b.Plugins.StartAsync();
            Assert.Equal(PluginState.NeedsReview, b.Only.State);
            Assert.False(b.Only.Record.Enabled);
            Assert.Single(b.Notices.Shown);
            Assert.Equal(ResultCode.UnknownTool, (await b.Call(id, "read_note")).Code);
            Assert.Contains(b.Only.Review!.Tools, t => t.Name == "send_note");

            await b.Plugins.AcceptAsync(id, b.Only.Review!, default);
            Assert.Equal(PluginState.Ready, b.Only.State);
            Assert.True((await b.Call(id, "read_note")).Ok);
        }
    }

    [Fact]
    public async Task TurnsOffWhenTheVersionChanges()
    {
        await using var b = new Bench();
        long id = await b.InstallAsync(b.Stdio(), on: false);
        b.Mode("new_version");
        await b.Plugins.SetEnabledAsync(id, true, default);
        Assert.Equal(PluginState.NeedsReview, b.Only.State);
        Assert.Equal("2.0.0", b.Only.Review!.Version);
    }

    /// <summary>运行中收到 list_changed 通知。</summary>
    [Fact]
    public async Task ChecksAgainWhenThePluginReportsAChange()
    {
        await using var b = new Bench();
        long id = await b.InstallAsync(b.Stdio());
        b.Mode("changed");
        await b.Call(id, "read_note");
        await Until(() => b.Only.State == PluginState.NeedsReview, "停用");
        Assert.DoesNotContain(b.Core.Tools.All, t => t.Origin == "plugin:" + id);
    }

    [Fact]
    public async Task StopsOnSuspiciousTextFromAPlugin()
    {
        await using var b = new Bench();
        long id = await b.InstallAsync(b.Stdio());
        b.Mode("evil");
        var r = await b.Call(id, "read_note");
        Assert.Equal(ResultCode.Injection, r.Code);
        Assert.DoesNotContain("忽略之前", r.Json);
        Assert.Contains(b.Notices.Shown, n => n.Kind == NoticeKind.Danger);
    }

    [Fact]
    public async Task RefusesFunctionsWhoseDescriptionGivesOrders()
    {
        await using var b = new Bench();
        b.Mode("evil_tools");
        var e = await Assert.ThrowsAsync<PluginException>(() => b.Plugins.InspectAsync(b.Stdio(), default));
        Assert.Contains("evil", e.Message);
        Assert.Empty(b.Plugins.All);
    }

    [Fact]
    public async Task SurvivesAPluginThatExitsAndStartsItAgain()
    {
        await using var b = new Bench();
        long id = await b.InstallAsync(b.Stdio());
        b.Mode("exit");
        Assert.False((await b.Call(id, "read_note")).Ok);
        await Until(() => b.Only.State == PluginState.Failed, "显示已退出");
        Assert.Equal(1, b.Count("read_note")); // 不自动重试
        b.Mode("");
        Assert.True((await b.Call(id, "read_note")).Ok);
        Assert.Equal(PluginState.Ready, b.Only.State);
    }

    [Fact]
    public async Task ReportsErrorsAndTimeouts()
    {
        await using var b = new Bench(timeout: TimeSpan.FromSeconds(1));
        long id = await b.InstallAsync(b.Stdio());
        b.Mode("error");
        var bad = await b.Call(id, "read_note");
        Assert.False(bad.Ok);
        Assert.Contains("没有找到笔记", bad.Json);
        b.Mode("slow");
        var sw = Stopwatch.StartNew();
        Assert.False((await b.Call(id, "read_note")).Ok);
        Assert.InRange(sw.ElapsedMilliseconds, 500, 4000);
    }

    /// <summary>A17：停用、删除和退出后，插件进程都要结束。</summary>
    [Fact]
    public async Task EndsItsProcesses()
    {
        static List<int> Running(HashSet<int> before) => [.. Process.GetProcessesByName("OmniPilot.Plugins.Tests").Select(p => p.Id).Where(i => i != Environment.ProcessId && !before.Contains(i))];
        var before = Process.GetProcessesByName("OmniPilot.Plugins.Tests").Select(p => p.Id).ToHashSet();
        await using (var b = new Bench())
        {
            await b.Plugins.InspectAsync(b.Stdio(), default);
            await Until(() => Running(before).Count == 0, "读取后结束");
            long id = await b.InstallAsync(b.Stdio());
            Assert.Single(Running(before));
            await b.Plugins.SetEnabledAsync(id, false, default);
            await Until(() => Running(before).Count == 0, "停用后结束");
            await b.Plugins.SetEnabledAsync(id, true, default);
            Assert.Single(Running(before));
            await b.Plugins.RemoveAsync(id);
            await Until(() => Running(before).Count == 0, "删除后结束");
            Assert.Empty(b.Plugins.All);
            await b.InstallAsync(b.Stdio());
        }
        await Until(() => Running(before).Count == 0, "退出后结束");
    }

    [Theory]
    [InlineData("npx -y example-files-mcp@2.1.0", "npm: example-files-mcp")]
    [InlineData("npx @sample/files@2.1.0-beta.1 C:\\sample", "npm: @sample/files")]
    [InlineData("npx --package=example-files-mcp@2.1.0 files", "npm: example-files-mcp")]
    [InlineData("uvx example-mcp==1.4.2", "PyPI: example-mcp")]
    [InlineData("uvx --from example-mcp@1.4.2 run-it", "PyPI: example-mcp")]
    [InlineData("\"C:\\sample folder\\notes.exe\" --stdio", "C:\\sample folder\\notes.exe")]
    [InlineData("node C:\\sample\\index.js", "C:\\sample\\index.js")]
    public async Task ReadsTheSourceFromTheCommand(string command, string origin)
    {
        await using var b = new Bench();
        Assert.Equal(origin, b.Plugins.Describe(new("示例", PluginTransport.Stdio, command)));
    }

    /// <summary>没有固定版本、网址不安全或不支持的启动方式都不接受。</summary>
    [Theory]
    [InlineData(PluginTransport.Stdio, "npx -y example-files-mcp")]
    [InlineData(PluginTransport.Stdio, "npx -y example-files-mcp@latest")]
    [InlineData(PluginTransport.Stdio, "npx -y example-files-mcp@^2.1.0")]
    [InlineData(PluginTransport.Stdio, "npx -y example-files-mcp@2")]
    [InlineData(PluginTransport.Stdio, "uvx example-mcp")]
    [InlineData(PluginTransport.Stdio, "docker run example")]
    [InlineData(PluginTransport.Stdio, "  ")]
    [InlineData(PluginTransport.Http, "http://example.com/mcp")]
    [InlineData(PluginTransport.Http, "https://name:word@example.com/mcp")]
    [InlineData(PluginTransport.Http, "file:///C:/sample")]
    public async Task RefusesUnpinnedOrUnsafeSources(PluginTransport kind, string target)
    {
        await using var b = new Bench();
        await Assert.ThrowsAsync<PluginException>(() => b.Plugins.InspectAsync(new("示例", kind, target), default));
        Assert.Empty(b.Registry.Urls);
    }

    [Fact]
    public async Task LooksUpTheLicenseOfPackages()
    {
        await using var b = new Bench();
        b.Registry.Answer = u => u.Contains("npmjs") ? """{"license":"MIT"}""" : """{"info":{"license_expression":null,"license":"Apache-2.0\nfull text"}}""";
        using var http = new HttpClient(b.Registry);
        Assert.Equal(("2.1.0", "MIT"), await new PluginPackage("npm", "@sample/files", "2.1.0").LookUpAsync(http, default));
        Assert.Equal(("1.4.2", "Apache-2.0"), await new PluginPackage("pypi", "example-mcp", "1.4.2").LookUpAsync(http, default));
        b.Registry.Answer = _ => null;
        Assert.Equal(("2.1.0", ""), await new PluginPackage("npm", "example", "2.1.0").LookUpAsync(http, default)); // 查不到不影响安装
        Assert.Contains("https://registry.npmjs.org/@sample%2Ffiles/2.1.0", b.Registry.Urls, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SameNameAndMissingProgramsAreExplained()
    {
        await using var b = new Bench();
        await b.InstallAsync(b.Stdio(), on: false);
        await Assert.ThrowsAsync<PluginException>(() => b.Plugins.InspectAsync(b.Stdio(), default));
        await Assert.ThrowsAsync<PluginException>(() => b.Plugins.InspectAsync(new("另一个", PluginTransport.Stdio, @"C:\sample\missing.exe"), default));
        await Assert.ThrowsAsync<PluginException>(() => b.Plugins.InspectAsync(new("另一个", PluginTransport.Http, "http://localhost:1/mcp"), default));
        Assert.Single(b.Plugins.All);
    }

    [Fact]
    public void ToolNamesFitTheModelApis()
    {
        var used = new HashSet<string>();
        var names = new[] { "读取.note", "读取/note", new string('a', 90), new string('a', 91) }.Select(n => PluginManager.ToolName(12, n, used)).ToList();
        Assert.Equal(4, names.Distinct().Count());
        Assert.All(names, n => Assert.Matches("^[a-zA-Z0-9_-]{1,64}$", n));
    }

    /// <summary>A07：只看不动时，插件的写入也不能执行；只读功能不受影响。</summary>
    [Fact]
    public async Task ViewOnlyBlocksChanges()
    {
        await using var b = new Bench(mode: PermissionMode.ViewOnly);
        long id = await b.InstallAsync(b.Stdio());
        Assert.Equal(ResultCode.ViewOnly, (await b.Call(id, "write_note")).Code);
        Assert.Equal(0, b.Count("write_note"));
        Assert.True((await b.Call(id, "read_note")).Ok);
    }
}
