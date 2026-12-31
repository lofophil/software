using System.Diagnostics;
using System.Text;
using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Api;
using OmniPilot.Engine.Quota;
using OmniPilot.Engine.Secrets;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;
using static OmniPilot.Engine.Tests.Bench;

namespace OmniPilot.Engine.Tests;

public class CodexTests
{
    private static MockScript Turns(params MockStep[][] turns) => new() { Turns = turns };

    [Fact]
    public async Task StartsWithItsOwnToolsTurnedOff()
    {
        await using var b = new Bench();
        await b.Run("帮我写一句问候");
        var start = b.Codex.Log.Single(l => l.StartsWith("start "));
        foreach (var part in new[] { "features.shell_tool=false", "features.apps=false", "web_search=\"disabled\"", "app-server" }) Assert.Contains(part, start);
        var thread = JsonDocument.Parse(b.Codex.Log.Single(l => l.StartsWith("thread "))[7..]).RootElement;
        Assert.Equal("never", thread.GetProperty("approvalPolicy").GetString());
        Assert.Equal("read-only", thread.GetProperty("sandbox").GetString());
        Assert.Equal(0, thread.GetProperty("environments").GetArrayLength());
        Assert.False(thread.GetProperty("config").GetProperty("mcp_servers").GetProperty("mock_plugin").GetProperty("enabled").GetBoolean());
        var tools = thread.GetProperty("dynamicTools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        foreach (var name in new[] { "observe", "act", "open_app", "open_file", "open_url", "window", "finish" }) Assert.Contains(name, tools);
        // 直接提供工具，不让模型目录把它们收进 exec；两份说明缺一份，真实程序会拒绝
        Assert.True(thread.GetProperty("isolatedDynamicTools").GetBoolean());
        Assert.Contains("finish", thread.GetProperty("baseInstructions").GetString());
        Assert.Contains("tools.", thread.GetProperty("developerInstructions").GetString());
        Assert.DoesNotContain(b.Codex.Log, l => l.StartsWith("invalid "));
    }

    private static string LogText(Bench b)
    {
        using var f = new FileStream(Directory.GetFiles(Path.Combine(b.Dir, "data", "logs"), "omnipilot-*.log").Single(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return new StreamReader(f).ReadToEnd();
    }

    /// <summary>对方不接受，或是不认识这个字段的旧版本：工具仍然可以用，说明里写了怎样在 exec 里调用。</summary>
    [Theory]
    [InlineData("refuse", 2)]
    [InlineData("old", 1)]
    public async Task FallsBackToAnOrdinaryThread(string isolated, int threads)
    {
        await using var b = new Bench(new() { Codex = new() { Isolated = isolated, Turns = [[Probe(1), Step.EndBatch, FinishStep()], [Step.Say("好")]] } });
        Assert.Equal(TaskState.Completed, (await b.Run("帮我把桌面整理好")).Status);
        Assert.Equal([1], b.Done);
        Assert.Equal(threads, b.Codex.Count("thread "));
        await b.Run("帮我写一句问候");
        Assert.Equal(threads, b.Codex.Count("thread ")); // 不重复尝试
        Assert.Contains("exec", LogText(b));
    }

    private static Task<EngineTask> SearchAsync(Bench b) => Task.Run(async () =>
    {
        var t = await b.Engine.Tasks.SubmitAsync(new("明天的天气") { Standalone = true, WebSearch = true, Instructions = "检索", ToolFilter = _ => false });
        return await t!.Completion.WaitAsync(TimeSpan.FromSeconds(15));
    });

    private static readonly (string, string)[] Pages = [("天气预报", "https://example.com/a"), ("气温", "https://example.org/b"), ("别的", "https://example.net/c")];

    /// <summary>AT9-02：来源取自 webSearch 条目，只列答案用到的网页。</summary>
    [Theory]
    [InlineData("明天有雨 [预报](https://example.com/a)，[编的](https://made-up.example/x)。", "", new[] { "天气预报 https://example.com/a" })]
    [InlineData("明天有雨。", "https://example.org/b", new[] { "气温 https://example.org/b" })]
    [InlineData("明天有雨。", "", new[] { "天气预报 https://example.com/a", "气温 https://example.org/b", "别的 https://example.net/c" })]
    [InlineData("明天有雨 [编的](https://made-up.example/x)。", "", new string[0])]
    public async Task SearchReportsItsSources(string answer, string open, string[] sources)
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Search("明天天气", Pages, open), Step.Say(answer)]) });
        var t = await SearchAsync(b);
        Assert.Equal(TaskState.Completed, t.Status);
        Assert.Equal(sources, t.Citations.Select(c => $"{c.Title} {c.Url}"));
        var thread = JsonDocument.Parse(b.Codex.Log.Single(l => l.StartsWith("thread "))[7..]).RootElement;
        Assert.Equal("live", thread.GetProperty("config").GetProperty("web_search").GetString());
        Assert.False(thread.TryGetProperty("isolatedDynamicTools", out _)); // 只用本软件工具的会话不能搜索
    }

    /// <summary>一条消息就能从日志看出原因，但日志里没有对话内容。</summary>
    [Fact]
    public async Task LogShowsItemTypesWithoutTheConversation()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Warning("code mode host is not available at C:\\Users" + "\\someone\\x"), Probe(1), Step.EndBatch, FinishStep()], [Step.Search("私人问题", Pages), Step.Say("私人回答")]) });
        await b.Run("帮我把桌面整理好");
        await SearchAsync(b);
        var log = LogText(b);
        Assert.Contains("直接提供给模型", log);
        Assert.Contains("dynamicToolCall(probe completed)", log);
        Assert.Contains("webSearch(search，网页 3)", log);
        Assert.Contains("code mode host is not available", log);
        foreach (var secret in new[] { "私人问题", "私人回答", "someone", "example.com" }) Assert.DoesNotContain(secret, log);
    }

    [Theory]
    [InlineData("2026-12-30T01:02:03Z ERROR codex_core::session: failed to spawn code mode host", "ERROR codex_core::session: failed to spawn code mode host")]
    [InlineData("\u001b[33m WARN\u001b[0m codex_core: tool \"明天发工资\" failed at C:\\Users" + "\\a\\b.txt 工资", "WARN codex_core: tool … failed at [path] ?")]
    [InlineData("INFO codex_core: hello", null)]
    public void DiagnosticsKeepNoPrivateText(string line, string? kept) => Assert.Equal(kept, OmniPilot.Engine.Codex.CodexDiagnostics.Line(line));

    [Fact]
    public async Task RefusesCommandsAndFileChanges()
    {
        await using var b = new Bench(new() { Codex = Turns([
            Step.Request("item/commandExecution/requestApproval", new { command = "dir" }), Step.Request("item/fileChange/requestApproval", new { }),
            Step.Request("execCommandApproval", new { }), Step.Request("item/permissions/requestApproval", new { }), Step.Say("好")]) });
        await b.Run("帮我写一句问候");
        var answers = b.Codex.Log.Where(l => l.StartsWith("answer ")).ToList();
        Assert.Equal(4, answers.Count);
        Assert.Contains("decline", answers[0]);
        Assert.Contains("decline", answers[1]);
        Assert.Contains("denied", answers[2]);
        Assert.EndsWith("error", answers[3]);
    }

    [Fact]
    public async Task RestartsOnceAfterACrash()
    {
        await using var b = new Bench(new() { Codex = Turns([Probe(1), Step.EndBatch, Step.Exit], [Probe(2), Step.EndBatch, FinishStep()]) });
        Assert.Equal(TaskState.Completed, (await b.Run("帮我把桌面整理好")).Status);
        Assert.Equal([1, 2], b.Done);
        Assert.Equal(2, b.Codex.Count("start "));
    }

    [Fact]
    public async Task PausesAfterTheSecondCrash()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Exit], [Step.Exit], [Step.Say("好")]), Keys = ["openai"] });
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.Paused(t);
        Assert.Equal(TaskState.Paused, t.Status);
        Assert.Empty(b.Api.Requests);
        await b.Engine.Tasks.ResumeAsync(t.Id);
        Assert.Equal(TaskState.Completed, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Status);
    }

    /// <summary>AT6-03：这些故障都不能改用 API。</summary>
    [Theory]
    [InlineData("rateLimitExceeded", 0, 4)]
    [InlineData("serverOverloaded", 0, 4)]
    [InlineData("httpConnectionFailed", 503, 4)]
    [InlineData("responseTooManyFailedAttempts", 429, 4)]
    [InlineData("unauthorized", 0, 1)]
    [InlineData("badRequest", 0, 1)]
    public async Task OtherFailuresNeverSwitch(string error, int status, int requests)
    {
        await using var b = new Bench(new() { Codex = Turns([.. Enumerable.Repeat<MockStep[]>([Step.Fail(error, status)], 8)]), Keys = ["openai"] });
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.Paused(t);
        Assert.Equal(TaskState.Paused, t.Status);
        Assert.False(t.WaitingForSource);
        Assert.Equal((requests, 0), (b.Codex.Turns, b.Api.Requests.Count));
        Assert.Contains(b.Notices.Shown, n => n.Actions.Count == 2);
        Assert.Equal(SourceIds.Codex, b.Engine.Router.State.Active);
    }

    /// <summary>登录失效后，后来的任务用 Codex 做成了（以 finish 结束），右侧不能还写着登录失效。</summary>
    [Fact]
    public async Task LoginProblemIsClearedByTheNextWorkingTask()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Fail("unauthorized", 0, "401 Unauthorized")], [Step.Call("finish", new { success = true, summary = "看过了" })]) });
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        var models = b.Engine.Router.Health(SourceIds.Codex)!.Models.Count;
        var first = (await b.Submit("说说今天的安排"))!;
        await Until.Paused(first);
        Assert.Equal(FailKind.LoginExpired, b.Engine.Router.Health(SourceIds.Codex)!.Problem);
        b.Engine.Tasks.Stop(first.Id);
        var second = await b.Run("说说明天的安排");
        Assert.Equal(TaskState.Completed, second.Status);
        var h = b.Engine.Router.Health(SourceIds.Codex)!;
        Assert.True(h.Ready);
        Assert.Equal("", h.Message);
        Assert.Equal(models, h.Models.Count);
    }

    /// <summary>登录失效时说明怎样处理，不显示“401 Unauthorized”。</summary>
    [Theory]
    [InlineData("unauthorized", 0, "401 Unauthorized")]
    [InlineData("httpConnectionFailed", 401, "unexpected status 401 Unauthorized")]
    [InlineData("other", 0, "401 Unauthorized: token expired")]
    public async Task ExpiredLoginSaysWhatToDo(string error, int status, string raw)
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Fail(error, status, raw)]) });
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.Paused(t);
        Assert.Contains("请在 Codex 中登录", t.Note);
        var shown = t.Note + b.Engine.Router.Health(SourceIds.Codex)!.Message + string.Concat(b.Notices.Shown.Select(n => n.Title + n.Text));
        Assert.DoesNotContain("401", shown);
        Assert.DoesNotContain("nauthorized", shown);
    }

    [Theory]
    [InlineData("none", FailKind.LoginExpired)]
    [InlineData("apiKey", FailKind.LoginExpired)] // 会另外收费，不能当作订阅
    public async Task NeedsASubscriptionLogin(string login, FailKind kind)
    {
        await using var b = new Bench(new() { Codex = new() { Login = login }, Keys = ["openai"] });
        Assert.Equal(kind, (await b.Engine.Router.CheckAsync(SourceIds.Codex, default)).Problem);
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.Paused(t);
        Assert.Equal((0, 0), (b.Codex.Turns, b.Api.Requests.Count));
        b.Codex.Set(new()); // 用户重新登录
        b.Notices.Shown.Last().Actions[0].Run();
        Assert.Equal(TaskState.Completed, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Status);
    }

    [Fact]
    public async Task MissingMethodOrProgramIsExplained()
    {
        await using var b = new Bench(new() { Codex = new() { Missing = ["model/list"] } });
        var h = await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        Assert.Equal(FailKind.Incompatible, h.Problem);
        Assert.Equal("这个版本的 Codex 不支持 OmniPilot 需要的功能（model/list）。请把 Codex 更新到最新版本，再点“重新检查”。", h.Message);
        await using var none = new Bench(new() { CodexPath = null, Codex = new() { Missing = ["config/read"] } });
        Assert.Equal(FailKind.Incompatible, (await none.Engine.Router.CheckAsync(SourceIds.Codex, default)).Problem);
        Assert.Equal(TaskState.Completed, (await none.Run("静音")).Status); // 固定操作仍可用
    }

    /// <summary>AT6-02：登录和额度都正常，到建立会话或开始回答时才发现版本太旧，也用界面语言说明。</summary>
    [Theory]
    [InlineData("thread/start", "zh", "请把 Codex 更新到最新版本")]
    [InlineData("turn/start", "zh", "请把 Codex 更新到最新版本")]
    [InlineData("thread/start", "en", "Update Codex to the latest version")]
    public async Task OldVersionIsExplainedDuringATask(string method, string language, string words)
    {
        await using var b = new Bench(new() { Codex = new() { Missing = [method] }, Keys = ["openai"] });
        b.Core.Text.Language = language;
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.Paused(t);
        var shown = t.Note + string.Concat(b.Notices.Shown.Select(n => n.Text)) + b.Engine.Router.Health(SourceIds.Codex)!.Message;
        Assert.Contains(words, t.Note);
        Assert.Contains(words, b.Notices.Shown.Last().Text);
        Assert.DoesNotContain("unknown variant", shown);
        Assert.Empty(b.Api.Requests); // 不是额度用完，不改用 API
        Assert.Equal(FailKind.Incompatible, b.Engine.Router.Health(SourceIds.Codex)!.Problem);
        b.Codex.Set(new()); // 更新了 Codex，再点“重新检查”
        b.Notices.Shown.Last().Actions[0].Run();
        Assert.Equal(TaskState.Completed, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Status);
    }

    [Fact]
    public async Task UnreadableReplyIsRetried()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Garbage, Step.Hang], [Step.Say("好")]) });
        var t = await b.Run("帮我写一句问候");
        Assert.Equal((TaskState.Completed, "好"), (t.Status, t.Answer));
    }

    [Fact]
    public async Task ProcessEndsWithTheEngine()
    {
        var b = new Bench();
        await b.Run("帮我写一句问候");
        // 只看自己启动的进程，其他测试可能同时在运行
        using var mine = Process.GetProcessById(int.Parse(b.Codex.Log.Single(l => l.StartsWith("pid "))[4..]));
        Assert.False(mine.HasExited);
        await b.DisposeAsync();
        await Until.True(() => mine.HasExited, "Codex 进程退出");
    }

    [Fact]
    public async Task PicturesAreSentWithToolResults()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Call("picture", new { }), Step.EndBatch, Step.Say("看到了")]) });
        await b.Run("总结这张图");
        Assert.Contains(b.Codex.Log, l => l.StartsWith("result picture +image"));
    }
}

/// <summary>电脑上有几份程序时选哪一份。全部用测试自己建立的文件夹。</summary>
public class ProgramTests
{
    private sealed class Pc : IDisposable
    {
        public readonly string Dir = Bench.NewDir();
        public ProgramPlaces Places => new(Path.Combine(Dir, "L"), Path.Combine(Dir, "R"), Path.Combine(Dir, "P"), Path.Combine(Dir, "R", "npm") + ";" + Path.Combine(Dir, "bin"));
        public string Local(params string[] p) => Path.Combine([Dir, "L", .. p]);
        public string Roaming(params string[] p) => Path.Combine([Dir, "R", .. p]);

        public string File(string path, int day = 1)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(path, "");
            System.IO.File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc));
            return path;
        }

        public string Npm(string scope, string package, string tail, string name)
        {
            File(Roaming("npm", name + ".cmd"));
            return File(Roaming("npm", "node_modules", scope, package, "vendor", tail, name + ".exe"));
        }

        public void Dispose()
        {
            for (int i = 0; i < 40 && Directory.Exists(Dir); i++)
                try { Directory.Delete(Dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    /// <summary>AT12-01：更新 npm 包时留下的“.codex-随机字符”里也有 codex.exe，但文件不完整。</summary>
    [Fact]
    public void LeftoversOfAnUpdateAreSkipped()
    {
        using var pc = new Pc();
        pc.Npm("@openai", ".codex-Ab12Cd34", "x86_64-pc-windows-msvc", "codex");
        Assert.Empty(ProgramLocator.Codex(null, pc.Places));
        var arm = pc.Npm("@openai", "codex", "aarch64-pc-windows-msvc", "codex");
        var x64 = pc.Npm("@openai", "codex", "x86_64-pc-windows-msvc", "codex");
        Assert.Equal([x64, arm], ProgramLocator.Codex(null, pc.Places));
    }

    [Fact]
    public void TheNewestDesktopVersionComesFirst()
    {
        using var pc = new Pc();
        var npm = pc.Npm("@openai", "codex", "x86_64-pc-windows-msvc", "codex");
        var old = pc.File(pc.Local("OpenAI", "Codex", "bin", "fff0", "codex.exe"), 3);
        var latest = pc.File(pc.Local("OpenAI", "Codex", "bin", "0abc", "codex.exe"), 20);
        pc.File(pc.Local("OpenAI", "Codex", "bin", ".tmp-1", "codex.exe"), 28);
        Directory.CreateDirectory(pc.Local("OpenAI", "Codex", "bin", "empty"));
        var path = pc.File(Path.Combine(pc.Dir, "bin", "codex.exe"));
        Assert.Equal([latest, old, path, npm], ProgramLocator.Codex(null, pc.Places));
        Assert.Equal([npm], ProgramLocator.Codex(npm, pc.Places)); // 用户自己选的只用这一个
        Assert.Empty(ProgramLocator.Codex(pc.Local("no.exe"), pc.Places));
        Assert.Equal(@"%LOCALAPPDATA%\OpenAI\Codex\bin\0abc\codex.exe", ProgramLocator.Short(latest, pc.Places));
    }

    [Fact]
    public void ClaudeCodeOfTheDesktopAppIsFound()
    {
        using var pc = new Pc();
        var npm = pc.Npm("@anthropic-ai", "claude-code", "x64", "claude");
        pc.Npm("@anthropic-ai", ".claude-code-Zz11", "x64", "claude");
        var nine = pc.File(pc.Roaming("Claude", "claude-code", "2.1.9", "claude.exe"), 25);
        var ten = pc.File(pc.Roaming("Claude", "claude-code", "2.1.10", "claude.exe"), 2);
        var store = pc.File(pc.Local("Packages", "Claude_sample", "LocalCache", "Roaming", "Claude", "claude-code", "2.1.8", "claude.exe"));
        var own = pc.File(Path.Combine(pc.Dir, "P", ".local", "bin", "claude.exe"));
        Assert.Equal([ten, nine, store, own, npm], ProgramLocator.Claude(null, pc.Places)); // 按版本号，不按文字顺序
    }

    /// <summary>另一种桌面版：%LOCALAPPDATA%\Claude-Data\claude_发布者\claude-code\版本\编号\claude.exe。几个位置都有时，用版本最新的。</summary>
    [Fact]
    public void ClaudeCodeInTheDataFolderIsFound()
    {
        using var pc = new Pc();
        string Data(params string[] p) => pc.Local(["Claude-Data", "claude_sample", "claude-code", .. p]);
        var own = pc.File(Path.Combine(pc.Dir, "P", ".local", "bin", "claude.exe"), 28);
        var nested = pc.File(Data("2.1.10", "a1b2", "claude.exe"), 3);
        Assert.Equal([nested, own], ProgramLocator.Claude(null, pc.Places));
        var again = pc.File(Data("2.1.10", "c3d4", "claude.exe"), 5);
        var flat = pc.File(Data("2.1.9", "claude.exe"), 20);
        pc.File(Data("2.1.10", ".tmp", "claude.exe"), 27);
        pc.File(Data(".old", "a1b2", "claude.exe"), 27);
        pc.File(pc.Local("Claude-Data", "other", "claude-code", "9.9.9", "a", "claude.exe"), 27);
        var roaming = pc.File(pc.Roaming("Claude", "claude-code", "2.1.11", "claude.exe"));
        var store = pc.File(pc.Local("Packages", "Claude_sample", "LocalCache", "Roaming", "Claude", "claude-code", "2.1.8", "claude.exe"));
        Assert.Equal([roaming, again, nested, flat, store, own], ProgramLocator.Claude(null, pc.Places));
        Assert.Equal(@"%LOCALAPPDATA%\Claude-Data\claude_sample\claude-code\2.1.10\a1b2\claude.exe", ProgramLocator.Short(nested, pc.Places));
    }

    /// <summary>桌面版在运行中更新，原来的版本文件夹没有了：自动换用新的版本，不报告“已退出”。</summary>
    [Fact]
    public async Task AnUpdatedDesktopAppIsFoundAgain()
    {
        using var pc = new Pc();
        string Data(string version) => pc.Local("Claude-Data", "claude_sample", "claude-code", version, "a1b2");
        MockProgram.Install(Data("2.1.10"), "claude.exe");
        await using var b = new Bench(new() { Places = pc.Places, Claude = new() { Turns = [[Step.Say("二")]] } });
        b.Core.Settings.Set(EngineKeys.Source, SourceIds.ClaudeCode);
        Assert.Contains("2.1.10", (await b.Engine.Router.CheckAsync(SourceIds.ClaudeCode, default, true)).Program);
        var next = MockProgram.Install(Data("2.1.11"), "claude.exe");
        await Until.True(() => { try { Directory.Delete(pc.Local("Claude-Data", "claude_sample", "claude-code", "2.1.10"), true); return true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } }, "删除旧版本");
        var t = await b.Run("帮我写一句问候");
        Assert.Equal((TaskState.Completed, "二"), (t.Status, t.Answer));
        Assert.Equal(ProgramLocator.Short(next), b.Engine.Router.Health(SourceIds.ClaudeCode)!.Program);
    }

    private static string[] From(MockProgram m) => [.. m.Log.Where(l => l.StartsWith("from ")).Select(l => l[5..])];

    /// <summary>三种时机报告缺少组件：建立会话时、只写在错误输出、开始回答以后。都要换下一份，把任务做完。</summary>
    [Theory]
    [InlineData("warning", true)]
    [InlineData("stderr", true)]
    [InlineData("warning", false)]
    [InlineData("stderr", false)]
    [InlineData("turn", false)]
    public async Task ACopyWithoutCodeModeIsReplacedByTheNext(string when, bool check)
    {
        using var pc = new Pc();
        MockProgram.Install(pc.Local("OpenAI", "Codex", "bin", "aa"), "codex.exe");
        var second = MockProgram.Install(Path.Combine(pc.Dir, "bin"), "codex.exe");
        await using var b = new Bench(new() { Places = pc.Places, Codex = new() { NoTools = ["aa"], NoToolsWhen = when, Turns = when == "turn" ? [[Step.Wait(3000), Step.Say("我没有可以用的工具")], [Probe(1), Step.EndBatch, FinishStep()]] : [[Probe(1), Step.EndBatch, FinishStep()]] } });
        if (check) Assert.True((await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true)).Ready);
        var t = await b.Run("帮我把桌面整理好");
        Assert.Equal((TaskState.Completed, 1), (t.Status, b.Done.Length));
        Assert.Equal(["aa", "bin"], From(b.Codex));
        var h = await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true);
        Assert.Equal((true, "", ProgramLocator.Short(second)), (h.Ready, h.Note, h.Program));
        // 点“重新检查”会重新启动，才能读到现在登录的账号；已经知道不能用的 aa 不再试
        Assert.Equal(["aa", "bin", "bin"], From(b.Codex));
    }

    [Theory]
    [InlineData("warning")]
    [InlineData("stderr")]
    public async Task WhenNoCopyWorksTheReasonIsShown(string when)
    {
        using var pc = new Pc();
        MockProgram.Install(pc.Local("OpenAI", "Codex", "bin", "aa"), "codex.exe");
        MockProgram.Install(Path.Combine(pc.Dir, "bin"), "codex.exe");
        await using var b = new Bench(new() { Places = pc.Places, Codex = new() { NoTools = ["aa", "bin"], NoToolsWhen = when } });
        var h = await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true);
        Assert.Equal((false, FailKind.Incompatible), (h.Ready, h.Problem));
        Assert.Contains("模型不能使用 OmniPilot 的工具", h.Message);
        var t = (await b.Submit("帮我把桌面整理好"))!;
        await Until.Paused(t);
        Assert.Contains("模型不能使用 OmniPilot 的工具", t.Note);
        Assert.Equal(0, b.Codex.Turns); // 没有发送消息，不消耗额度
    }

    /// <summary>没有报告缺少组件，但工具没有直接提供给模型：先找能直接提供的，都没有时才用，并写明。</summary>
    [Fact]
    public async Task IndirectToolsAreNotReportedAsPassed()
    {
        await using var b = new Bench(new() { Codex = new() { Isolated = "old" } });
        var h = await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true);
        Assert.True(h.Ready);
        Assert.Contains("没有把工具直接提供给模型", h.Note);
    }

    [Fact]
    public async Task AnOldCopyIsReplacedByTheNext()
    {
        using var pc = new Pc();
        MockProgram.Install(pc.Local("OpenAI", "Codex", "bin", "aa"), "codex.exe");
        MockProgram.Install(Path.Combine(pc.Dir, "bin"), "codex.exe");
        await using var b = new Bench(new() { Places = pc.Places, Codex = new() { Missing = ["thread/start"], MissingIn = ["aa"] } });
        Assert.Equal(TaskState.Completed, (await b.Run("帮我写一句问候")).Status);
        Assert.Equal(["aa", "bin"], From(b.Codex));
    }

    /// <summary>在设置中换了位置：没有任务时立即换用，不用重启；有任务时先做完。</summary>
    [Theory]
    [InlineData(SourceIds.Codex, EngineKeys.CodexPath)]
    [InlineData(SourceIds.ClaudeCode, EngineKeys.ClaudePath)]
    public async Task AChangedLocationIsUsedWithoutARestart(string source, string key)
    {
        using var pc = new Pc();
        string one = MockProgram.Install(Path.Combine(pc.Dir, "one"), "a.exe"), two = MockProgram.Install(Path.Combine(pc.Dir, "two"), "a.exe"), three = MockProgram.Install(Path.Combine(pc.Dir, "three"), "a.exe");
        var script = new MockScript { Turns = [[Step.Say("一")], [Probe(1), Step.EndBatch, FinishStep()], [Step.Say("三")]] };
        await using var b = new Bench(new() { Places = pc.Places, Codex = script, Claude = script });
        var mock = source == SourceIds.Codex ? b.Codex : b.Claude;
        b.Core.Settings.Set(key, one);
        b.Core.Settings.Set(EngineKeys.Source, source);
        await b.Engine.Router.CheckAsync(source, default, true);
        await b.Run("帮我写一句问候");
        Assert.Equal("one", From(mock)[^1]);

        b.Core.Settings.Set(key, two);
        var h = await b.Engine.Router.CheckAsync(source, default, true);
        Assert.Equal((true, "", ProgramLocator.Short(two)), (h.Ready, h.Note, h.Program));
        var gate = new TaskCompletionSource();
        b.OnProbe = _ => gate.Task;
        var t = (await b.Submit("帮我把桌面整理好"))!;
        await Until.True(() => b.Done.Length == 1, "开始操作");
        Assert.Equal("two", From(mock)[^1]);

        b.Core.Settings.Set(key, three);
        h = await b.Engine.Router.CheckAsync(source, default, true);
        Assert.Contains("任务结束后", h.Note);
        gate.SetResult();
        Assert.Equal(TaskState.Completed, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(15))).Status); // 没有打断正在做的事
        await b.Run("帮我写一句告别");
        Assert.Equal("three", From(mock)[^1]);
    }
}

public class QuotaTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 5, 8, 0, 0, TimeSpan.Zero);
    private static MockScript Script(int five = 10, int week = 20, int hours = 3, bool reached = false, params MockStep[][] turns) => new()
    { FiveUsed = five, WeekUsed = week, FiveResets = Start.AddHours(hours).ToUnixTimeSeconds(), WeekResets = Start.AddDays(3).ToUnixTimeSeconds(), Reached = reached, Turns = turns };

    /// <summary>AT6-01：用完后由 API 接着做，做过的步骤不重做。</summary>
    [Fact]
    public async Task SwitchesToApiAndKeepsFinishedSteps()
    {
        await using var b = new Bench(new()
        {
            Codex = Script(turns: [Probe(1), Step.EndBatch, Step.Fail("usageLimitExceeded")]), Keys = ["openai"],
            Api = [[Probe(2)], [FinishStep()]],
        });
        var t = await b.Run("帮我把桌面整理好");
        Assert.Equal((TaskState.Completed, SourceIds.OpenAi), (t.Status, t.Source));
        Assert.Equal([1, 2], b.Done);
        var body = b.Api.Requests[0].Body;
        Assert.Contains("帮我把桌面整理好", body);
        Assert.Contains("已经做完并检查过的步骤", body);
        Assert.Contains(b.Notices.Shown, n => n.Text.Contains("OpenAI API") && n.Text.EndsWith("费用上限：本次 $1.00，今天 $5.00。"));
        Assert.True(b.Engine.Router.State.Backup);
        // 历史中写明在哪两步之间换的；它不是操作，不交给新的来源
        Assert.Equal(["probe", "source", "probe", "finish"], b.Core.History.Steps(t.Id).Select(s => s.Tool).Where(x => x != "observe"));
        var moved = b.Core.History.Steps(t.Id).Single(s => s.Tool == TaskCenter.SourceStep);
        Assert.Equal((SourceIds.OpenAi, SourceIds.Codex), (moved.Target, moved.ArgsRedacted));
        Assert.DoesNotContain("- source", body);
        Assert.Equal(SourceIds.OpenAi, b.Core.History.Get(t.Id)!.Source);
    }

    [Fact]
    public async Task SwitchNoticeSaysWhenThereIsNoLimit()
    {
        await using var b = new Bench(new() { Codex = Script(turns: [Step.Fail("usageLimitExceeded")]), Keys = ["openai"] });
        b.Core.Settings.Set(EngineKeys.LimitTask, 0.0);
        b.Core.Settings.Set(EngineKeys.LimitDay, 2.5);
        b.Core.Text.Language = "en";
        await b.Run("帮我写一句问候");
        Assert.Contains(b.Notices.Shown, n => n.Text.EndsWith(" Cost limits: no limit for this task, $2.50 for today."));
    }

    /// <summary>AT6-05：要看图片而模型不能看：不能显示“已完成”，要说明原因和怎样处理。</summary>
    [Theory]
    [InlineData("qwen3.8-flash", false)]
    [InlineData("qwen3.7-plus", true)]
    public async Task AModelThatCannotSeePicturesIsNotReportedAsDone(string model, bool sees)
    {
        await using var b = new Bench(new() { Keys = ["qwen"], Api = [[Step.Call("picture", new { })], [Step.Say(sees ? "画了一只猫。" : "我看不到图片。")]] });
        b.Core.Settings.Set(EngineKeys.Source, "api");
        b.Core.Settings.Set(EngineKeys.ApiProvider, "qwen");
        b.Core.Settings.Set(EngineKeys.ApiModel("qwen", ModelTier.Fast), model);
        var t = await b.Run("看一下示例窗口的画面里画了什么");
        Assert.Equal(sees ? TaskState.Completed : TaskState.Unfinished, t.Status);
        if (sees) { Assert.Equal("", t.Note); return; }
        Assert.Contains("qwen3.8-flash 不能看图片", t.Note);
        Assert.Contains("换用能看图片的模型", t.Note);
        Assert.False(t.AnswerOnly);
        Assert.Contains("换用能看图片的模型", b.Core.History.Get(t.Id)!.ResultMd);
    }

    private static void UseQwen(Bench b, string model)
    {
        b.Core.Settings.Set(EngineKeys.Source, "api");
        b.Core.Settings.Set(EngineKeys.ApiProvider, "qwen");
        b.Core.Settings.Set(EngineKeys.ApiModel("qwen", ModelTier.Fast), model);
    }

    /// <summary>只给出控件信息、没有图片的观察工具。</summary>
    private static void AddControls(Bench b) => b.Core.Tools.Add(new("controls", "测试", System.Text.Json.JsonDocument.Parse("""{"type":"object"}""").RootElement, Risk.ReadOnly, "test",
        (_, _, _) => Task.FromResult(ToolResult.Success(new { untrusted_data = "按钮“确定”" }))) { UsesScreen = false });

    /// <summary>AT6-05：必须看画面，模型却没有请求截图：没有用工具，或只看了控件信息。不管它怎样回答，都不算完成。</summary>
    [Theory]
    [InlineData("看一下“示例”窗口的画面里画了什么", "", "我看不到图片。")]
    [InlineData("看一下“示例”窗口的画面里画了什么", "", "画了一只猫。")]
    [InlineData("看一下“示例”窗口的画面里画了什么", "controls", "窗口里有一个确定按钮。")]
    [InlineData("这张图片里有几个人？", "controls", "很抱歉，我无法查看图片内容。")]
    [InlineData("帮我瞧瞧桌面上那只猫", "", "作为文本模型，我无法直接查看屏幕截图。")] // 原话看不出来，按模型的回答判断
    [InlineData("what is in this picture?", "", "It shows a cat.")]
    [InlineData("看一下画面里画了什么", "finish", "画了一只猫")]
    [InlineData("看一下画面里画了什么", "failed", "没有看到")]
    public async Task ModelsWithoutSightNeverFinishPictureWork(string text, string tool, string said)
    {
        MockStep[] last = [Step.Say(said)];
        await using var b = new Bench(new() { Keys = ["qwen"], Api = tool switch
        {
            "" => [last],
            "controls" => [[Step.Call("controls", new { })], last],
            _ => [[Step.Call("finish", new { success = tool == "finish", summary = said })]],
        } });
        AddControls(b);
        UseQwen(b, "qwen3.8-flash");
        var t = await b.Run(text);
        Assert.Equal(TaskState.Unfinished, t.Status);
        Assert.Contains("qwen3.8-flash 不能看图片", t.Note);
        Assert.Contains("换用能看图片的模型", t.Note);
        Assert.False(t.AnswerOnly);
        var h = b.Core.History.Get(t.Id)!;
        Assert.Equal(TaskState.Unfinished, h.Status);
        Assert.Contains("换用能看图片的模型", h.ResultMd);
    }

    /// <summary>原话就要求看画面时，做过操作、检查也通过了，仍然不能证明看过画面。</summary>
    [Fact]
    public async Task PictureWorkIsNotDoneEvenIfAnActionWasChecked()
    {
        await using var b = new Bench(new() { Keys = ["qwen"], Api = [[Probe(1)], [FinishStep()]] });
        UseQwen(b, "qwen3.8-flash");
        var t = await b.Run("把画面里的文字写到记事本里");
        Assert.Equal((TaskState.Unfinished, 1), (t.Status, b.Done.Length));
        Assert.Contains("不能看图片", t.Note);
    }

    /// <summary>不需要看画面的要求不受影响；能看图片的模型也不受影响。</summary>
    [Theory]
    [InlineData("qwen3.8-flash", "1 加 1 等于几？", "2")]
    [InlineData("qwen3.8-flash", "网页看不到图片怎么办？", "网页看不到图片，可能是网络不好。")]
    [InlineData("qwen3.8-flash", "你能看图片吗？", "我不能看图片。")]
    [InlineData("qwen3.8-flash", "翻译成英文：这张图片里有什么", "What is in this picture?")]
    [InlineData("qwen3.7-plus", "看一下画面里画了什么", "画了一只猫。")]
    public async Task OtherWorkIsStillDone(string model, string text, string said)
    {
        await using var b = new Bench(new() { Keys = ["qwen"], Api = [[Step.Say(said)]] });
        UseQwen(b, model);
        var t = await b.Run(text);
        Assert.Equal((TaskState.Completed, "", said), (t.Status, t.Note, t.Answer));
    }

    /// <summary>订阅来源也一样：Codex 报告所用模型只接受文字。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task CodexModelsWithoutSightAreTheSame(bool vision, bool picture)
    {
        MockStep[] say = [Step.Say("画了一只猫。")];
        await using var b = new Bench(new() { Codex = new() { Vision = vision, Turns = [picture ? [Step.Call("picture", new { }), Step.EndBatch, .. say] : say] } });
        var t = await b.Run(picture ? "帮我写一句问候" : "看一下画面里画了什么");
        Assert.Equal(vision ? TaskState.Completed : TaskState.Unfinished, t.Status);
        Assert.Equal(!vision, t.Note.Contains("Luna 不能看图片"));
    }

    /// <summary>转到后台的看图要求：后台的模型也不能看图片时，后台任务不算完成；能看时正常完成。</summary>
    [Theory]
    [InlineData("qwen3.8-max", TaskState.Unfinished)]
    [InlineData("qwen4-max", TaskState.Completed)]
    public async Task PictureWorkInTheBackgroundIsJudgedByItsOwnModel(string strong, TaskState expected)
    {
        await using var b = new Bench(new() { Keys = ["qwen"], Api = [[Step.Call("use_strong_model", new { task = "说明内容" })], [Step.Say("好的")], [Step.Say("好的")]] });
        UseQwen(b, "qwen3.8-flash");
        b.Core.Settings.Set(EngineKeys.ApiModel("qwen", ModelTier.Strong), strong);
        Assert.Equal(TaskState.Completed, (await b.Run("这张图片里有什么？")).Status);
        var back = b.Engine.Tasks.Recent.Single(t => t.Delegated);
        Assert.Equal(expected, (await back.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Status);
        Assert.Equal(expected == TaskState.Unfinished, back.Note.Contains(strong + " 不能看图片"));
    }

    /// <summary>没有图片也按检查结果做成了的操作，仍然算完成。</summary>
    [Fact]
    public async Task WorkVerifiedWithoutThePictureIsDone()
    {
        await using var b = new Bench(new() { Keys = ["qwen"], Api = [[Step.Call("picture", new { })], [Probe(1)], [FinishStep()]] });
        b.Core.Settings.Set(EngineKeys.Source, "api");
        b.Core.Settings.Set(EngineKeys.ApiProvider, "qwen");
        b.Core.Settings.Set(EngineKeys.ApiModel("qwen", ModelTier.Fast), "qwen3.8-flash");
        Assert.Equal(TaskState.Completed, (await b.Run("帮我把桌面整理好")).Status);
    }

    /// <summary>AT6-02：保留线。剩余小于等于保留比例时切换。</summary>
    [Theory]
    [InlineData(20, 79, SourceIds.Codex)]
    [InlineData(20, 80, SourceIds.OpenAi)]
    [InlineData(1, 98, SourceIds.Codex)]
    [InlineData(1, 99, SourceIds.OpenAi)]
    [InlineData(0, 99, SourceIds.Codex)]
    [InlineData(0, 100, SourceIds.OpenAi)]
    public async Task ReserveLine(double reserve, int used, string source)
    {
        await using var b = new Bench(new() { Codex = Script(used), Keys = ["openai"] });
        b.Core.Settings.Set(EngineKeys.Reserve, reserve);
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        Assert.Equal(source, (await b.Run("帮我写一句问候")).Source);
        Assert.Equal(source == SourceIds.Codex ? (1, 0) : (0, 1), (b.Codex.Turns, b.Api.Requests.Count));
    }

    [Fact]
    public async Task SwitchesOnlyBetweenActions()
    {
        await using var b = new Bench(new()
        {
            Codex = Script(50, turns: [Probe(1), Step.EndBatch, Step.Limits(85, 20), Probe(2)]), Keys = ["claude"],
            Api = [[Probe(3)], [FinishStep()]],
        });
        b.Core.Settings.Set(EngineKeys.Reserve, 20.0);
        b.Core.Settings.Set(EngineKeys.ApiProvider, "claude");
        var t = await b.Run("帮我把桌面整理好");
        Assert.Equal((TaskState.Completed, SourceIds.Claude), (t.Status, t.Source));
        Assert.Equal([1, 3], b.Done); // 第 2 个动作没有由 Codex 执行
    }

    /// <summary>AT6-04：到重置时间后读到恢复才切回；等待时不发送模型请求。</summary>
    [Fact]
    public async Task SwitchesBackAfterTheResetIsConfirmed()
    {
        var time = new ManualTime(Start);
        await using var b = new Bench(new() { Time = time, Codex = Script(100, reached: true), Keys = ["openai"] });
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        Assert.Equal(SourceIds.OpenAi, b.Engine.Router.State.Active);
        int reads = b.Codex.Count("rpc account/rateLimits/read");
        time.Advance(TimeSpan.FromHours(3));
        await Task.Delay(200);
        Assert.Equal(reads, b.Codex.Count("rpc account/rateLimits/read")); // 还没到重置后 1 分钟
        time.Advance(TimeSpan.FromMinutes(2));
        await Until.True(() => b.Codex.Count("rpc account/rateLimits/read") > reads, "读取额度");
        await Task.Delay(200);
        Assert.Equal(SourceIds.OpenAi, b.Engine.Router.State.Active); // 读到仍然用完，不切回
        b.Codex.Set(Script(0, hours: 8));
        time.Advance(TimeSpan.FromMinutes(6));
        await Until.True(() => b.Engine.Router.State.Active == SourceIds.Codex, "切回 Codex");
        Assert.Equal((0, 0), (b.Codex.Turns, b.Api.Requests.Count));
        Assert.Contains(b.Notices.Shown, n => n.Text.Contains("已切回"));
    }

    [Fact]
    public async Task WeeklyLimitKeepsTheApi()
    {
        var time = new ManualTime(Start);
        await using var b = new Bench(new() { Time = time, Codex = Script(100, 100, reached: true), Keys = ["openai"] });
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        b.Codex.Set(Script(0, 100, 8, true)); // 5 小时额度恢复了，每周的没有
        time.Advance(TimeSpan.FromHours(4));
        await Task.Delay(300);
        Assert.Equal(SourceIds.OpenAi, b.Engine.Router.State.Active);
    }

    /// <summary>AT6-05：没有密钥时等待，填写后自动继续。</summary>
    [Fact]
    public async Task WaitsWithoutAKeyThenContinues()
    {
        await using var b = new Bench(new() { Codex = Script(turns: [Step.Fail("usageLimitExceeded")]) });
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.True(() => t.WaitingForSource, "等待额度");
        Assert.Equal((TaskState.Paused, WaitReason.NoKey), (t.Status, b.Engine.Router.State.Waiting));
        Assert.NotNull(b.Engine.Router.State.ResetsAt);
        Assert.Empty(b.Api.Requests);
        b.Vault.Save("openai", MemoryVault.Sample);
        Assert.Equal((TaskState.Completed, SourceIds.OpenAi), ((await t.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Status, t.Source));
    }

    [Fact]
    public async Task ApiTurnedOffWaitsForTheReset()
    {
        var time = new ManualTime(Start);
        await using var b = new Bench(new() { Time = time, Codex = Script(turns: [Step.Limits(100, 20), Step.Fail("usageLimitExceeded")]), Keys = ["openai"] });
        b.Core.Settings.Set(EngineKeys.ApiEnabled, false);
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.True(() => t.WaitingForSource, "等待额度");
        time.Advance(TimeSpan.FromHours(4));
        Assert.Equal(SourceIds.Codex, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Source);
        Assert.Empty(b.Api.Requests);
    }

    /// <summary>额度在 API 做到一半时恢复：下一个动作之前切回。</summary>
    [Fact]
    public async Task SwitchesBackDuringATask()
    {
        var time = new ManualTime(Start);
        await using var b = new Bench(new()
        {
            Time = time, Keys = ["openai"], Codex = Script(100, reached: true, turns: [Probe(3), Step.EndBatch, FinishStep()]),
            Api = [[Probe(1)], [Probe(2)]],
        });
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        b.OnProbe = async n =>
        {
            if (n != 1) return;
            b.Codex.Set(Script(0, hours: 8, turns: [Probe(3), Step.EndBatch, FinishStep()]));
            time.Advance(TimeSpan.FromHours(4));
            await Until.True(() => b.Engine.Router.State.Active == SourceIds.Codex, "切回");
        };
        var t = await b.Run("帮我把桌面整理好");
        Assert.Equal((TaskState.Completed, SourceIds.Codex), (t.Status, t.Source));
        Assert.Equal([1, 3], b.Done);
    }

    /// <summary>Codex 和 Claude Code 手动选择，重新启动后保留。</summary>
    [Fact]
    public async Task ChosenSourceIsKeptAndNeverSwapsSubscriptions()
    {
        var dir = NewDir();
        await using (var b = new Bench(new() { Dir = dir })) b.Core.Settings.Set(EngineKeys.Source, SourceIds.ClaudeCode);
        await using var again = new Bench(new()
        { Dir = dir, Keys = ["openai"], Claude = new() { Turns = [[Step.Fail("rate_limit", (int)DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds(), "You've hit your session limit")]] } });
        Assert.Equal(SourceIds.ClaudeCode, again.Engine.Router.State.Active);
        Assert.Equal(SourceIds.OpenAi, (await again.Run("帮我写一句问候")).Source);
        Assert.Equal(0, again.Codex.Turns); // 不会自动改用 Codex
        again.Core.Settings.Set(EngineKeys.Source, SourceIds.Codex);
        Assert.Equal(SourceIds.Codex, (await again.Run("总结一下")).Source);
    }

    /// <summary>对方说用完之后，重新检查读到还有额度：马上可以用，不等原来的重置时间。暂停的任务也接着做。</summary>
    [Fact]
    public async Task CheckingAgainUsesTheLatestLimits()
    {
        await using var b = new Bench(new() { Time = new ManualTime(Start), Codex = Script(38, turns: [[Step.Fail("usageLimitExceeded")], [Step.Say("好")], [Step.Say("好")]]) });
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.True(() => t.WaitingForSource, "等待额度");
        Assert.Equal("", b.Engine.Router.State.Active);
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true);
        Assert.Equal(62, b.Engine.Router.Limits(SourceIds.Codex).Single(l => l.Kind == "5h").RemainingPercent);
        Assert.Equal((SourceIds.Codex, false), (b.Engine.Router.State.Active, b.Engine.Router.State.Backup));
        Assert.Equal((TaskState.Completed, SourceIds.Codex), ((await t.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Status, t.Source));
        Assert.Equal(TaskState.Completed, (await b.Run("总结一下")).Status);
        Assert.Empty(b.Core.Settings.Get(EngineKeys.Exhausted, new Dictionary<string, long>())); // 重新启动后也不再算用完
    }

    /// <summary>检查由测试决定何时返回；读到的额度总是还有 62%。</summary>
    private sealed class SlowCheck : ISubscriptionSource
    {
        public TaskCompletionSource Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Id => SourceIds.Codex;
        public bool CanSearch => false;
        public IReadOnlyList<LimitWindow> Limits => [new("5h", 62, Start.AddHours(3))];
        public event Action? LimitsChanged { add { } remove { } }
        public async Task<SourceHealth> CheckAsync(CancellationToken ct) { await Reply.Task.WaitAsync(ct); return new(true, null, ""); }
        public bool? HasRoom(double reservePercent) => true;
        public Task<bool> HasRecoveredAsync(double reservePercent, DateTimeOffset? resetsAt, CancellationToken ct) => Task.FromResult(false);
        public IAsyncEnumerable<ModelEvent> RunAsync(ModelRequest r, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> SteerAsync(string session, UserInput more, CancellationToken ct) => Task.FromResult(false);
        public bool HasSession(string session) => false;
        public void CloseSession(string session) { }
        public Task PrepareAsync(ModelRequest template, CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>检查还没有返回，额度就用完了：检查带回的是以前的额度，不能当作已经恢复。之后由用户再检查的才算。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACheckStartedBeforeTheLimitWasHitDoesNotClearIt(bool byUser)
    {
        await using var b = new Bench(new());
        var source = new SlowCheck();
        await using var router = new SourceRouter([source], b.Core.Settings, b.Vault, b.Notices, b.Core.Text, new ManualTime(Start));
        var early = router.CheckAsync(SourceIds.Codex, default, byUser);
        router.Exhausted(SourceIds.Codex, Start.AddHours(3));
        source.Reply.SetResult();
        await early;
        Assert.Equal(("", true), (router.State.Active, router.State.Backup));
        await router.CheckAsync(SourceIds.Codex, default); // 自动检查不推翻对方刚给出的回答
        Assert.Equal(("", true), (router.State.Active, router.State.Backup));
        // 重新启动后，自动检查可以更新上次留下的记录
        await using (var next = new SourceRouter([source], b.Core.Settings, b.Vault, b.Notices, b.Core.Text, new ManualTime(Start)))
        {
            Assert.Equal("", next.State.Active);
            await next.CheckAsync(SourceIds.Codex, default);
            Assert.Equal(SourceIds.Codex, next.State.Active);
        }
        await router.CheckAsync(SourceIds.Codex, default, true);
        Assert.Equal((SourceIds.Codex, false), (router.State.Active, router.State.Backup));
    }

    [Fact]
    public async Task CheckingAgainWhileStillUsedUpKeepsWaiting()
    {
        await using var b = new Bench(new() { Time = new ManualTime(Start), Codex = Script(100, reached: true) });
        b.Engine.Router.Exhausted(SourceIds.Codex, Start.AddHours(1));
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true);
        Assert.Equal(("", Start.AddHours(3)), (b.Engine.Router.State.Active, b.Engine.Router.State.ResetsAt)); // 用新读到的重置时间
        // Claude Code 的登录检查不返回额度，不能因此当作已经恢复
        b.Engine.Router.Exhausted(SourceIds.ClaudeCode, Start.AddHours(1));
        await b.Engine.Router.CheckAsync(SourceIds.ClaudeCode, default, true);
        b.Core.Settings.Set(EngineKeys.Source, SourceIds.ClaudeCode);
        Assert.Equal("", b.Engine.Router.State.Active);
    }

    /// <summary>到保留比例时额度还没有用完，要分开说。</summary>
    [Theory]
    [InlineData(85, true, true)]
    [InlineData(85, false, true)]
    [InlineData(100, true, false)]
    [InlineData(100, false, false)]
    public async Task ReserveIsNotCalledUsedUp(int used, bool key, bool reserved)
    {
        await using var b = new Bench(new() { Codex = Script(used), Keys = key ? ["openai"] : [] });
        b.Core.Settings.Set(EngineKeys.Reserve, 20.0);
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        var n = b.Notices.Shown.Last();
        Assert.Equal(reserved, b.Engine.Router.State.Reserved);
        Assert.Equal(reserved, n.Text.Contains("保留比例"));
        Assert.Equal(!reserved, (n.Title + n.Text).Contains("用完"));
        if (key) return;
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.True(() => t.WaitingForSource, "等待额度");
        Assert.Equal(reserved, t.Note.Contains("保留比例"));
    }

    /// <summary>别的线程看到任务在等额度时，暂停状态和原因也必须已经写好。写原因时要读时区，正好在这时查看。</summary>
    [Fact]
    public async Task WaitingIsNeverSeenWithoutItsReason()
    {
        var time = new ManualTime(Start);
        await using var b = new Bench(new() { Time = time, Codex = Script(85) });
        b.Core.Settings.Set(EngineKeys.Reserve, 20.0);
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        var seen = new System.Collections.Concurrent.ConcurrentQueue<(bool Waiting, TaskState Status, string Note)>();
        time.ZoneRead = () => { foreach (var x in b.Engine.Tasks.Recent) seen.Enqueue((x.WaitingForSource, x.Status, x.Note)); };
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.True(() => t.WaitingForSource, "等待额度");
        Assert.Equal(TaskState.Paused, t.Status);
        Assert.Contains("保留比例", t.Note);
        Assert.NotEmpty(seen);
        Assert.DoesNotContain(seen, s => s.Waiting && (s.Status != TaskState.Paused || s.Note.Length == 0));
    }

    [Fact]
    public async Task ExhaustedStateSurvivesARestart()
    {
        var dir = NewDir();
        await using (var b = new Bench(new() { Dir = dir, Keys = ["openai"] })) b.Engine.Router.Exhausted(SourceIds.ClaudeCode, DateTimeOffset.UtcNow.AddHours(2));
        await using var again = new Bench(new() { Dir = dir, Keys = ["openai"] });
        again.Core.Settings.Set(EngineKeys.Source, SourceIds.ClaudeCode);
        Assert.Equal(SourceIds.OpenAi, again.Engine.Router.State.Active);
    }
}

public class BudgetTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 30, 8, 0, 0, TimeSpan.Zero);
    private static void Spend(Bench b, long task, double usd, DateTimeOffset at, string source = SourceIds.OpenAi) => b.Core.History.AddUsage(new(task, source, "m", 0, 0, 0, 0, usd, at));

    /// <summary>AT7-01：0.99 + 0.02 超过每次 1 美元；4.99 + 0.02 超过每天 5 美元。</summary>
    [Fact]
    public async Task DefaultLimits()
    {
        var time = new ManualTime(Start);
        await using var b = new Bench(new() { Time = time });
        long a = b.Core.History.BeginTask("a", "text", ""), c = b.Core.History.BeginTask("c", "text", "");
        Spend(b, a, 0.99, Start);
        Assert.Null(b.Engine.Budget.TryReserve(a, 0.02, out var over));
        Assert.Equal("task", over);
        using (var ok = b.Engine.Budget.TryReserve(a, 0.01, out _)) Assert.NotNull(ok);
        Spend(b, 999, 4.00, Start, SourceIds.DeepSeek); // 换一家不能绕过
        Assert.Null(b.Engine.Budget.TryReserve(c, 0.02, out over));
        Assert.Equal("day", over);
        time.Advance(TimeSpan.FromDays(1));
        using (var next = b.Engine.Budget.TryReserve(c, 0.02, out _)) Assert.NotNull(next); // 第二天可以继续
        b.Core.Settings.Set(EngineKeys.LimitMonth, 5.0);
        Assert.Null(b.Engine.Budget.TryReserve(c, 0.02, out over));
        Assert.Equal("month", over);
        time.Advance(TimeSpan.FromDays(1));
        using var february = b.Engine.Budget.TryReserve(c, 0.02, out _);
        Assert.NotNull(february);
    }

    [Fact]
    public async Task ReservationsCountTogether()
    {
        await using var b = new Bench();
        using var one = b.Engine.Budget.TryReserve(1, 0.6, out _);
        Assert.Null(b.Engine.Budget.TryReserve(1, 0.6, out _));
        one!.Commit(SourceIds.OpenAi, "m", 1, 0, 1, 0.1);
        using var two = b.Engine.Budget.TryReserve(1, 0.6, out _);
        Assert.NotNull(two);
        Assert.Equal(0.1, b.Engine.Budget.Read(1).Task, 6);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(double.NaN)]
    public async Task NegativeReservationsAreRejected(double usd)
    {
        await using var b = new Bench();
        Assert.Throws<ArgumentOutOfRangeException>(() => b.Engine.Budget.TryReserve(1, usd, out _));
        using var all = b.Engine.Budget.TryReserve(1, 1, out _);
        Assert.NotNull(all);
        Assert.Null(b.Engine.Budget.TryReserve(1, 0.01, out _)); // 没有留下能抵消上限的预留
    }

    [Fact]
    public async Task OverTheLimitNothingIsSent()
    {
        await using var b = new Bench(new() { Keys = ["openai"] });
        b.Core.Settings.Set(EngineKeys.Source, "api");
        b.Core.Settings.Set(EngineKeys.LimitTask, 0.0001);
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.Paused(t);
        Assert.Empty(b.Api.Requests);
        b.Core.Settings.Set(EngineKeys.LimitTask, 1.0);
        await b.Engine.Tasks.ResumeAsync(t.Id);
        Assert.Equal(TaskState.Completed, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Status);
    }

    [Fact]
    public async Task ModelWithoutPriceIsNotCalled()
    {
        await using var b = new Bench(new() { Keys = ["openai"] });
        b.Core.Settings.Set(EngineKeys.Source, "api");
        b.Core.Settings.Set(EngineKeys.ApiModel("openai", ModelTier.Fast), "unknown-model");
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.Paused(t);
        Assert.Contains("unknown-model", t.Note);
        Assert.Empty(b.Api.Requests);
        b.Core.Settings.Set(EngineKeys.Prices, new Dictionary<string, Price> { ["openai/unknown-model"] = new(1, 0.1, 2) });
        await b.Engine.Tasks.ResumeAsync(t.Id);
        Assert.Equal(TaskState.Completed, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Status);
    }

    [Fact]
    public void LongInputUsesTheHigherPrice()
    {
        var p = new Price(1, 0.1, 5) { Write = 2, LongAbove = 100, Long = new(3, 0.3, 9) };
        Assert.Equal((50 * 1 + 30 * 0.1 + 20 * 2 + 10 * 5) / 1e6, p.Cost(100, 30, 20, 10), 12);
        Assert.Equal((101 * 3 + 10 * 9) / 1e6, p.Cost(101, 0, 0, 10), 12);
        Assert.Equal((100 * 2 + 10 * 5) / 1e6, p.Worst(100, 10), 12);
    }
}

public class ApiTests
{
    private static Bench Make(string provider, params MockStep[][] replies)
    {
        var b = new Bench(new() { Keys = [provider], Api = replies });
        b.Core.Settings.Set(EngineKeys.Source, "api");
        b.Core.Settings.Set(EngineKeys.ApiProvider, provider);
        return b;
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("claude")]
    [InlineData("qwen")]
    [InlineData("deepseek")]
    public async Task EachProviderRunsTools(string provider)
    {
        await using var b = Make(provider, [Step.Say("我来做"), Probe(1), Step.Wait(800), Probe(2)], [Step.Call("picture", new { })], [FinishStep("整理好了")]);
        var t = await b.Run("帮我把桌面整理好");
        Assert.Equal((TaskState.Completed, "api:" + provider), (t.Status, t.Source));
        Assert.Equal([1, 2], b.Done);
        Assert.True(b.Probes.ToArray() is var p && p[1].At - p[0].At > 600, "第一个动作要先执行");
        var r = b.Api.Requests;
        Assert.Equal(3, r.Count);
        Assert.All(r, x => Assert.Equal(provider, x.Provider));
        Assert.Equal(MemoryVault.Sample, provider == "claude" ? r[0].Headers["x-api-key"] : r[0].Headers["Authorization"]["Bearer ".Length..]);
        Assert.DoesNotContain(MemoryVault.Sample, r[0].Body);
        Assert.Contains("AQID", r[2].Body); // 截图随工具结果发出
        Assert.Equal(EngineKeys.DefaultApiModel(provider, ModelTier.Fast), r[0].Json.GetProperty("model").GetString());
        Assert.True(b.Engine.Budget.Read(t.Id).Task > 0);
        Assert.Equal(b.Core.History.UsdForTask(t.Id, "api:" + provider), b.Core.History.Get(t.Id)!.Usd, 9);
    }

    [Theory]
    [InlineData("openai", "insufficient_quota", 429, 1)]
    [InlineData("openai", "rate_limit_exceeded", 429, 4)]
    [InlineData("claude", "authentication_error", 401, 1)]
    [InlineData("claude", "overloaded_error", 529, 4)]
    [InlineData("deepseek", "insufficient_balance", 402, 1)]
    [InlineData("qwen", "Arrearage", 400, 1)]
    public async Task FailuresDoNotChangeTheProvider(string provider, string code, int status, int requests)
    {
        await using var b = Make(provider, [.. Enumerable.Repeat<MockStep[]>([Step.Fail(code, status, "bad key " + MemoryVault.Sample)], 8)]);
        foreach (var p in new[] { "openai", "claude", "qwen", "deepseek" }) b.Vault.Save(p, MemoryVault.Sample);
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.Paused(t);
        Assert.Equal(requests, b.Api.Requests.Count);
        Assert.All(b.Api.Requests, r => Assert.Equal(provider, r.Provider));
        Assert.Equal(0, b.Codex.Turns);
        Assert.DoesNotContain(MemoryVault.Sample, t.Note + string.Concat(b.Notices.Shown.Select(n => n.Text)));
    }

    [Fact]
    public async Task CutReplyIsChargedByEstimateAndRetried()
    {
        await using var b = Make("openai", [Step.Say("一半"), Step.Exit], [Step.Say("完整的回答")]);
        var t = await b.Run("帮我写一句问候");
        Assert.Equal((TaskState.Completed, "完整的回答"), (t.Status, t.Answer));
        Assert.Equal(2, b.Api.Requests.Count);
        using var c = b.Core.Db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM usage WHERE usd>0";
        Assert.Equal(2L, cmd.ExecuteScalar());
    }

    [Fact]
    public async Task OldPicturesAreDropped()
    {
        await using var b = Make("claude", [Step.Call("picture", new { })], [Step.Call("picture", new { })], [Step.Call("picture", new { })], [Step.Say("好")]);
        await b.Run("总结这些图");
        Assert.Equal(2, b.Api.Requests[^1].Body.Split("AQID").Length - 1);
    }

    /// <summary>
    /// 带图请求连续失败后重试成功，再一直做到上限。失败的图片如果还算在估算里，预留就会变成负数，花费会超过上限。
    /// </summary>
    [Theory]
    [InlineData("openai")]
    [InlineData("claude")]
    public async Task FailedPictureRequestsDoNotRaiseTheLimit(string provider)
    {
        const double limit = 1;
        var fail = new[] { Step.Fail("server_error", 500) };
        // 用量不超过请求前的估算（输出最多 16000），否则测的就不是估算了
        var work = Enumerable.Range(1, 58).Select(i => new[] { Probe(i), Step.Usage(3_000, 15_000) });
        await using var b = Make(provider, [fail, fail, .. work]);
        b.Core.Settings.Set(EngineKeys.LimitTask, limit);
        b.Core.Settings.Set(EngineKeys.ApiModel(provider, ModelTier.Fast), EngineKeys.DefaultApiModel(provider, ModelTier.Strong));
        var picture = new byte[2_000_000];
        new Random(1).NextBytes(picture);
        var t = (await b.Engine.Tasks.SubmitAsync(new("帮我把桌面整理好") { Images = [picture] }))!;
        await Until.True(() => t.Ended || t.Status == TaskState.Paused, "到达上限", 60000);
        Assert.Equal(TaskState.Paused, t.Status); // 到上限后停下问用户
        Assert.True(b.Done.Length > 0, "失败后没有重试成功");
        var spent = b.Engine.Budget.Read(t.Id).Task;
        Assert.InRange(spent, 0.3, limit);
        // 重试时图片只发送一份
        var sent = Convert.ToBase64String(picture)[..60];
        Assert.All(b.Api.Requests, r => Assert.Equal(2, r.Body.Split(sent).Length));
    }

    /// <summary>AT7-03：密钥不出现在数据文件夹的任何文件中。</summary>
    [Fact]
    public async Task KeyIsNeverWrittenToDisk()
    {
        await using var b = Make("deepseek", [Step.Fail("authentication_error", 401, "key " + MemoryVault.Sample)]);
        var t = (await b.Submit("我的密钥是 " + MemoryVault.Sample))!;
        await Until.Paused(t);
        b.Engine.Tasks.Stop(t.Id);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        foreach (var f in Directory.GetFiles(Path.Combine(b.Dir, "data"), "*", SearchOption.AllDirectories))
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var m = new MemoryStream();
            s.CopyTo(m);
            Assert.DoesNotContain(MemoryVault.Sample, Encoding.UTF8.GetString(m.ToArray()));
        }
    }

    [Theory]
    [InlineData("", "https://dashscope.aliyuncs.com/")]
    [InlineData("ws-123", "https://ws-123.cn-beijing.maas.aliyuncs.com/")]
    [InlineData("evil.example.com/", "https://dashscope.aliyuncs.com/")] // 不符合格式时用官方地址
    public async Task QwenAddressCannotPointElsewhere(string workspace, string start)
    {
        await using var b = new Bench();
        b.Core.Settings.Set(EngineKeys.QwenWorkspace, workspace);
        Assert.StartsWith(start, ApiSource.Official("qwen", b.Core.Settings).AbsoluteUri);
    }

    /// <summary>用专用名称写入一个假密钥，读回后删除。</summary>
    [Fact]
    public void WindowsCredentialRoundTrip()
    {
        var v = new KeyVault("OmniPilot.Test." + Guid.NewGuid().ToString("N")[..8] + "/");
        try
        {
            Assert.Null(v.Read("openai"));
            v.Save("openai", MemoryVault.Sample);
            Assert.Equal(MemoryVault.Sample, v.Read("openai"));
            Assert.Throws<ArgumentException>(() => v.Save("openai", "有中文 的密钥"));
        }
        finally { v.Delete("openai"); }
        Assert.False(v.Has("openai"));
    }
}

public class ClaudeCodeTests
{
    private static Bench Make(params MockStep[][] turns) => Make(new MockScript { Turns = turns });
    private static Bench Make(MockScript s)
    {
        var b = new Bench(new() { Claude = s, Keys = ["openai"] });
        b.Core.Settings.Set(EngineKeys.Source, SourceIds.ClaudeCode);
        return b;
    }

    [Fact]
    public async Task UsesOnlyOmniPilotTools()
    {
        await using var b = Make([Step.Say("我来做"), Probe(1, true), Probe(2), Step.EndBatch, Probe(3), Step.Call("picture", new { }), Step.EndBatch, FinishStep("整理好了")]);
        var t = await b.Run("帮我把桌面整理好");
        Assert.Equal((TaskState.Completed, SourceIds.ClaudeCode), (t.Status, t.Source));
        Assert.Equal([1, 3], b.Done);
        Assert.Contains(b.Claude.Log, l => l.StartsWith("result picture +image"));
        // 预建的会话可能是另一个进程，每一个都要检查
        var starts = b.Claude.Log.Where(l => l.StartsWith("start ")).ToList();
        Assert.InRange(starts.Count, 1, 2);
        Assert.All(starts, start =>
        {
            Assert.Contains("--strict-mcp-config", start);
            Assert.Contains("--permission-mode dontAsk", start);
            Assert.Contains("${OMNIPILOT_MCP_TOKEN}", start); // 口令不出现在命令行中
        });
        Assert.Equal((0, 0), (b.Codex.Turns, b.Api.Requests.Count));
    }

    /// <summary>每次调用是单独的请求。前面的晚到 1.5 秒，也要按模型给出的顺序执行。</summary>
    [Fact]
    public async Task KeepsTheOrderWhenACallArrivesLate()
    {
        await using var b = Make([Step.Late(Probe(1), 1500), Probe(2), Probe(3), Step.EndBatch, FinishStep("整理好了")]);
        var t = await b.Run("帮我把桌面整理好");
        Assert.Equal([1, 2, 3], b.Done);
        Assert.Equal(TaskState.Completed, t.Status);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("apiKey")]
    public async Task NeedsASubscriptionLogin(string login)
    {
        await using var b = Make(new MockScript { Login = login });
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.Paused(t);
        Assert.Equal((0, 0), (b.Claude.Turns, b.Api.Requests.Count));
    }

    [Theory]
    [InlineData("authentication_failed", "请在 Claude Code 中登录")]
    [InlineData("billing_error", "账号现在不能使用")]
    public async Task AccountProblemsSayWhatToDo(string error, string shown)
    {
        await using var b = Make([Step.Fail(error, 0, "API Error: 401 Unauthorized")]);
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.Paused(t);
        Assert.Contains(shown, t.Note);
        Assert.DoesNotContain("401", t.Note + string.Concat(b.Notices.Shown.Select(n => n.Text)));
    }

    [Fact]
    public async Task ShowsBothLimitsAndDoesNotSwitchOnRateLimits()
    {
        await using var b = Make([Step.Limits(30, 45), Step.Say("好")], [Step.Fail("overloaded")], [Step.Say("好")]);
        await b.Run("帮我写一句问候");
        var l = b.Engine.Router.Limits(SourceIds.ClaudeCode);
        Assert.Equal(70, l.Single(x => x.Kind == "5h").RemainingPercent, 3);
        Assert.Equal(55, l.Single(x => x.Kind == "week").RemainingPercent, 3);
        Assert.Equal(SourceIds.ClaudeCode, (await b.Run("总结一下")).Source);
        Assert.Empty(b.Api.Requests);
    }

    [Fact]
    public async Task StopThenAskAgain()
    {
        await using var b = Make([Step.Say("前面的话"), Step.Hang], [Step.Say("新的回答")]);
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.True(() => t.Answer.Length > 3, "开始回答");
        b.Core.Stop.Stop(StopReason.StopButton);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        var next = await b.Run("总结一下");
        Assert.Equal((TaskState.Completed, "新的回答"), (next.Status, next.Answer));
        Assert.Equal(1, b.Claude.Count("interrupt"));
    }
}
