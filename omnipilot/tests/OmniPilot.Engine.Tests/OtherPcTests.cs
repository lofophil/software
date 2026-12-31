using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;
using static OmniPilot.Engine.Tests.Bench;

namespace OmniPilot.Engine.Tests;

/// <summary>另一台电脑：程序装在别的位置，登录的是别的账号，或者只装了一种，甚至都没有装。文件夹都由测试建立。</summary>
public class OtherPcTests
{
    private sealed class Pc : IDisposable
    {
        public readonly string Dir = NewDir();
        public ProgramPlaces Places => new(Path.Combine(Dir, "L"), Path.Combine(Dir, "R"), Path.Combine(Dir, "P"), "");
        public string At(params string[] p) => Path.Combine([Dir, .. p]);
        public string Put(params string[] p)
        {
            var path = At(p);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
            return path;
        }
        /// <summary>有窗口的程序，代替桌面版的界面程序。只读取它的文件头，不会启动。</summary>
        public string PutWindowed(params string[] p)
        {
            var path = Put(p);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "OmniPilot.TestWindow.exe"), path, true);
            return path;
        }
        public void Dispose()
        {
            for (int i = 0; i < 40 && Directory.Exists(Dir); i++)
                try { Directory.Delete(Dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    private static string[] StoreBin(params string[] tail) => ["L", "Packages", "OpenAI.Codex_sample", "LocalCache", "Local", "OpenAI", "Codex", "bin", .. tail];

    // ---------- 自动查找 ----------

    [Fact]
    public void CodexOfTheStoreAppIsFound()
    {
        using var pc = new Pc();
        var exe = pc.Put(StoreBin("0abc", "codex.exe"));
        pc.Put("L", "Packages", "Other.App_sample", "LocalCache", "Local", "OpenAI", "Codex", "bin", "0abc", "codex.exe");
        Assert.Equal([exe], ProgramLocator.Codex(null, pc.Places));
    }

    [Theory]
    [InlineData(@"L\OpenAI\Codex\bin\codex.exe")]
    [InlineData(@"L\Programs\OpenAI\Codex\bin\codex.exe")]
    [InlineData(@"P\.codex\packages\standalone\current\bin\codex.exe")]
    [InlineData(@"P\.vscode\extensions\openai.chatgpt-26.1.2-win32-x64\bin\windows-x86_64\codex.exe")]
    [InlineData(@"L\Microsoft\WinGet\Links\codex.exe")]
    [InlineData(@"L\Microsoft\WindowsApps\codex.exe")]
    public void OtherInstallersAreFound(string path)
    {
        using var pc = new Pc();
        Assert.Equal([pc.Put(path.Split('\\'))], ProgramLocator.Codex(null, pc.Places));
    }

    /// <summary>桌面版的界面程序也叫 Codex.exe，用后台参数启动它只会多出一个窗口。</summary>
    [Fact]
    public void TheWindowedProgramIsNotUsed()
    {
        using var pc = new Pc();
        pc.PutWindowed("L", "Programs", "OpenAI", "Codex", "bin", "Codex.exe");
        Assert.Empty(ProgramLocator.Codex(null, pc.Places));
        var real = pc.Put("R", "npm", "codex.exe");
        Assert.Equal([real], ProgramLocator.Codex(null, pc.Places));
    }

    // ---------- 手动选择 ----------

    [Fact]
    public void AFolderCanBeChosen()
    {
        using var pc = new Pc();
        var desktop = pc.Put("L", "OpenAI", "Codex", "bin", "0abc", "codex.exe");
        var npm = pc.Put("X", "npm", "node_modules", "@openai", "codex", "node_modules", "@openai", "codex-win32-x64", "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe");
        var cmd = pc.Put("X", "npm", "codex.cmd");
        Assert.Equal([desktop], ProgramLocator.Codex(pc.At("L", "OpenAI", "Codex"), pc.Places));
        Assert.Equal([desktop], ProgramLocator.Codex(pc.At("L", "OpenAI", "Codex", "bin", "0abc") + "\\", pc.Places));
        Assert.Equal([npm], ProgramLocator.Codex("\"" + pc.At("X", "npm") + "\"", pc.Places)); // 从资源管理器复制的路径带引号
        Assert.Equal([npm], ProgramLocator.Codex(cmd, pc.Places)); // 脚本换成包里真正的程序
        Directory.CreateDirectory(pc.At("empty"));
        Assert.Empty(ProgramLocator.Codex(pc.At("empty"), pc.Places)); // 选的地方没有，就不悄悄换成别的
    }

    /// <summary>商店版的安装文件夹不允许别的软件启动里面的程序：改用桌面版自己放在用户文件夹里的那一份。</summary>
    [Fact]
    public void ChoosingTheDesktopAppUsesItsOwnCopy()
    {
        using var pc = new Pc();
        var blocked = pc.Put("WindowsApps", "OpenAI.Codex_26.1.0.0_x64__sample", "app", "resources", "codex.exe");
        var gui = pc.PutWindowed("WindowsApps", "OpenAI.Codex_26.1.0.0_x64__sample", "app", "Codex.exe");
        var copy = pc.Put(StoreBin("0abc", "codex.exe"));
        foreach (var chosen in new[] { pc.At("WindowsApps", "OpenAI.Codex_26.1.0.0_x64__sample"), gui, blocked })
            Assert.Equal([copy, blocked], ProgramLocator.Codex(chosen, pc.Places));
    }

    /// <summary>桌面版更新后编号文件夹换了名字，手动选过的位置仍然有效。</summary>
    [Fact]
    public void AChosenVersionThatWasUpdatedIsFollowed()
    {
        using var pc = new Pc();
        var now = pc.Put(StoreBin("new", "codex.exe"));
        Assert.Equal([now], ProgramLocator.Codex(pc.At(StoreBin("old", "codex.exe")), pc.Places));
    }

    [Fact]
    public async Task AChosenFolderWorks()
    {
        using var pc = new Pc();
        MockProgram.Install(pc.At("Codex", "bin", "0abc"), "codex.exe");
        await using var b = new Bench(new() { Places = pc.Places });
        b.Core.Settings.Set(EngineKeys.CodexPath, pc.At("Codex"));
        Assert.True((await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true)).Ready);
        Assert.Equal(TaskState.Completed, (await b.Run("帮我写一句问候")).Status);
    }

    // ---------- 账号 ----------

    /// <summary>软件运行着时，用户在 Codex 里登录，或换成另一个账号：点“重新检查”后要用新的。</summary>
    [Theory]
    [InlineData("none", false)]
    [InlineData("chatgpt", true)]
    public async Task CheckingAgainSeesTheNewLogin(string before, bool ready)
    {
        await using var b = new Bench(new() { Codex = new() { Login = before, FiveUsed = 90 } });
        Assert.Equal(ready, (await b.Engine.Router.CheckAsync(SourceIds.Codex, default)).Ready);
        b.Codex.Set(new() { Email = "second@example.org", Plan = "pro", FiveUsed = 25 });
        var h = await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true);
        Assert.Equal((true, "pro"), (h.Ready, h.Plan));
        Assert.Equal(75, b.Engine.Router.Limits(SourceIds.Codex).Single(l => l.Kind == "5h").RemainingPercent);
        Assert.Equal(TaskState.Completed, (await b.Run("帮我写一句问候")).Status);
    }

    /// <summary>额度暂时读不到（例如网络不稳，或这种套餐不提供），登录是好的：仍然可以使用。</summary>
    [Fact]
    public async Task UnreadableLimitsDoNotBlockCodex()
    {
        await using var b = new Bench(new() { Codex = new() { LimitsError = "failed to fetch codex rate limits: error sending request" } });
        var h = await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        Assert.True(h.Ready);
        Assert.Contains("额度", h.Note);
        Assert.Empty(b.Engine.Router.Limits(SourceIds.Codex));
        Assert.Equal(TaskState.Completed, (await b.Run("帮我写一句问候")).Status);
    }

    /// <summary>读额度要联网。网络不通时可能一直没有回答，不能因此说已经登录的 Codex 没有响应。</summary>
    [Fact]
    public async Task SilentLimitsDoNotBlockCodex()
    {
        await using var b = new Bench(new() { Codex = new() { LimitsSilent = true } });
        var h = await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true);
        Assert.True(h.Ready, h.Message);
        Assert.Contains("额度", h.Note);
        Assert.Equal(TaskState.Completed, (await b.Run("帮我写一句问候")).Status);
    }

    /// <summary>登录失效后，用户在 Codex 里重新登录，没有点“重新检查”，直接再说一次也要能用。</summary>
    [Fact]
    public async Task LoggingInAgainIsNoticedByTheNextTask()
    {
        await using var b = new Bench(new() { Codex = new() { Login = "none" } });
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.Paused(t);
        b.Engine.Tasks.Stop(t.Id);
        b.Codex.Set(new());
        Assert.Equal(TaskState.Completed, (await b.Run("帮我写一句问候")).Status);
    }

    [Theory]
    [InlineData(SourceIds.Codex)]
    [InlineData(SourceIds.ClaudeCode)]
    public async Task OnlyPartOfTheAccountIsShownAndNothingIsSaved(string id)
    {
        await using var b = new Bench();
        b.Core.Settings.Set(EngineKeys.Source, id);
        var h = await b.Engine.Router.CheckAsync(id, default, true);
        Assert.Equal("ex***@example.com", h.Account);
        foreach (var f in Directory.GetFiles(Path.Combine(b.Dir, "data"), "*", SearchOption.AllDirectories))
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Assert.DoesNotContain("example@example", new StreamReader(s, System.Text.Encoding.Latin1).ReadToEnd());
        }
    }

    /// <summary>原来的账号用完了额度，换一个账号后不用再等；同一个账号仍然要等。</summary>
    [Theory]
    [InlineData(SourceIds.Codex)]
    [InlineData(SourceIds.ClaudeCode)]
    public async Task AnotherAccountDoesNotInheritTheUsedUpLimit(string id)
    {
        // 读不到额度，所以只能靠账号判断
        MockScript With(string email) => new() { LimitsError = "failed to fetch codex rate limits: offline", Email = email };
        await using var b = new Bench(new() { Codex = With("first@example.com"), Claude = With("first@example.com") });
        b.Core.Settings.Set(EngineKeys.Source, id);
        await b.Engine.Router.CheckAsync(id, default, true);
        b.Engine.Router.Exhausted(id, DateTimeOffset.UtcNow.AddHours(3));
        await b.Engine.Router.CheckAsync(id, default, true);
        Assert.Equal("", b.Engine.Router.State.Active);
        (id == SourceIds.Codex ? b.Codex : b.Claude).Set(With("second@example.com"));
        await b.Engine.Router.CheckAsync(id, default, true);
        Assert.Equal(id, b.Engine.Router.State.Active);
    }

    // ---------- 只装了一种，或都没有装 ----------

    private static void Install(Pc pc, string id)
    {
        if (id == SourceIds.Codex) MockProgram.Install(pc.At("L", "OpenAI", "Codex", "bin", "0abc"), "codex.exe");
        else MockProgram.Install(pc.At("R", "Claude", "claude-code", "2.1.10"), "claude.exe");
    }

    [Theory]
    [InlineData(SourceIds.Codex)]
    [InlineData(SourceIds.ClaudeCode)]
    public async Task EachSubscriptionWorksWithoutTheOther(string id)
    {
        using var pc = new Pc();
        Install(pc, id);
        await using var b = new Bench(new() { Places = pc.Places });
        b.Core.Settings.Set(EngineKeys.Source, id);
        var other = id == SourceIds.Codex ? SourceIds.ClaudeCode : SourceIds.Codex;
        Assert.Equal(FailKind.NotFound, (await b.Engine.Router.CheckAsync(other, default, true)).Problem);
        Assert.True((await b.Engine.Router.CheckAsync(id, default, true)).Ready);
        Assert.True(b.Engine.Router.Usable);
        var t = await b.Run("帮我写一句问候");
        Assert.Equal((TaskState.Completed, id), (t.Status, t.Source));
    }

    [Theory]
    [InlineData(true, "", SourceIds.ClaudeCode)]
    [InlineData(true, SourceIds.Codex, SourceIds.Codex)] // 用户自己选过的不改
    [InlineData(false, "", SourceIds.Codex)]
    public async Task TheFirstStartUsesWhatIsInstalled(bool claude, string chosen, string expected)
    {
        using var pc = new Pc();
        if (claude) Install(pc, SourceIds.ClaudeCode);
        await using var b = new Bench(new() { Places = pc.Places, Keys = ["openai"] });
        if (chosen.Length > 0) b.Core.Settings.Set(EngineKeys.Source, chosen);
        await b.Engine.StartAsync(default);
        Assert.Equal(expected, b.Engine.Router.State.Active); // 有密钥也不会自己改用收费的 API
        Assert.Equal(expected == SourceIds.ClaudeCode ? 1 : 0, b.Notices.Shown.Count(n => n.Title.Contains("Claude Code")));
        await Until.True(() => b.Engine.Router.Health(expected) is not null, "检查完");
        Assert.Equal(expected == SourceIds.ClaudeCode, b.Engine.Router.Usable);
    }

    /// <summary>选好位置后不用再点“重新检查”。</summary>
    [Fact]
    public async Task ChoosingAPlaceChecksItAtOnce()
    {
        using var pc = new Pc();
        await using var b = new Bench(new() { Places = pc.Places });
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        Assert.False(b.Engine.Router.Usable);
        MockProgram.Install(pc.At("Mine"), "codex.exe");
        b.Core.Settings.Set(EngineKeys.CodexPath, pc.At("Mine"));
        await Until.True(() => b.Engine.Router.Usable, "自动检查");
        Assert.True(b.Engine.Router.Health(SourceIds.Codex)!.Ready);
    }

    [Fact]
    public async Task TheReasonSaysWhatToDo()
    {
        using var pc = new Pc();
        await using var b = new Bench(new() { Places = pc.Places });
        async Task<string> Why(string path) { b.Core.Settings.Set(EngineKeys.CodexPath, path); return (await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true)).Message; }
        Assert.Contains("安装官方 Codex", await Why(""));
        Directory.CreateDirectory(pc.At("empty"));
        Assert.Contains("你选择的位置", await Why(pc.At("empty")));
        Directory.CreateDirectory(pc.At("L", "Packages", "OpenAI.Codex_sample"));
        Assert.Contains("打开一次 Codex 桌面版", await Why(""));
        // 安装文件夹里的那一份不能启动时，说的是同一件事
        pc.Put("WindowsApps", "OpenAI.Codex_1", "app", "resources", "codex.exe");
        Assert.Contains("打开一次 Codex 桌面版", await Why(pc.At("WindowsApps", "OpenAI.Codex_1")));
        Assert.Equal(FailKind.NotFound, b.Engine.Router.Health(SourceIds.Codex)!.Problem);
    }

    // ---------- 没有模型时的语音 ----------

    /// <summary>给本机语音识别的词表：每一句都真的能直接执行。</summary>
    [Fact]
    public async Task EveryLocalPhraseIsADirectCommand()
    {
        await using var b = new Bench();
        b.Desk.Add("explorer", "示例文件夹", front: true, cls: "CabinetWClass"); // “关闭这个文件夹”要有打开的文件夹
        foreach (var (english, some) in new[] { (false, new[] { "静音", "打开记事本", "复制", "粘贴到这里", "音量调到百分之五十", "关机", "把窗口放到左边" }), (true, ["mute", "open Google Chrome", "copy this", "set the volume to 50 percent", "restart the computer"]) })
        {
            var all = b.Engine.Direct.Phrases(english);
            foreach (var s in some) Assert.Contains(s, all);
            Assert.True(all.Count >= 40, $"只有 {all.Count} 句"); // 固定的说法没有因为不匹配而被去掉
            Assert.All(all, s => Assert.NotEmpty(b.Engine.Direct.Match(s)!.Steps));
        }
    }

    [Theory]
    [InlineData("音量调到五十", 50)]
    [InlineData("音量调到百分之二十五", 25)]
    [InlineData("音量调到十", 10)]
    [InlineData("音量调到一百", 100)]
    [InlineData("音量调到九", 9)]
    [InlineData("音量调到二百", -1)]
    [InlineData("音量调到十十", -1)]
    public async Task SpokenNumbersAreUnderstood(string said, int value)
    {
        await using var b = new Bench();
        var plan = b.Engine.Direct.Match(said);
        if (value < 0) Assert.Null(plan);
        else Assert.Contains($"\"value\":{value}}}", System.Text.Json.JsonSerializer.Serialize(plan!.Steps[0].Args));
    }

    [Fact]
    public void AnAppWhoseNameStartsWithFileIsOpened()
    {
        using var pc = new Pc();
        using var core = new OmniPilot.Core.CoreServices(new() { DataDir = pc.At("data"), ShowOverlay = false, InstallHooks = false });
        var rules = new OmniPilot.Engine.Direct.DirectRules(new FakeApps("文件资源管理器", "报告"), new FakeFiles(@"C:\sample\报告.docx"), core.Settings, core.Text);
        Assert.Equal("open_app", rules.Match("打开文件资源管理器")!.Steps[0].Tool);
        Assert.Equal("open_file", rules.Match("打开文件报告")!.Steps[0].Tool); // 说明了是文件
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    [Theory]
    [InlineData("打开记事本")]
    [InlineData("打开 记事本 ，")]
    [InlineData("帮我把音量调小一点吧，谢谢。")]
    [InlineData("复制选中的内容")]
    [InlineData("复制一下这段文字")]
    [InlineData("粘贴到这里")]
    [InlineData("电脑关机")]
    [InlineData("把电脑重启一下")]
    public async Task SpokenBasicsNeedNoModel(string said)
    {
        using var pc = new Pc();
        await using var b = new Bench(new() { Places = pc.Places });
        Assert.NotNull(b.Engine.Direct.Match(said));
        Assert.Equal(0, b.Codex.Count("start "));
    }

    /// <summary>没有模型就判断不了旁人的话：不能每听到一句就弹出提示，也不能留下一个暂停的任务，把后面的话都接过去。</summary>
    [Fact]
    public async Task WithoutAModelOnlyClearCommandsAreAnswered()
    {
        using var pc = new Pc();
        await using var b = new Bench(new() { Places = pc.Places });
        Assert.Equal(FailKind.NotFound, (await b.Engine.Router.CheckAsync(SourceIds.Codex, default)).Problem);
        Assert.Null(await b.Submit("明天下午三点在公司门口见", InputChannel.Voice));
        Assert.Null(await b.Submit("今天天气怎么样", InputChannel.Voice));
        Assert.Empty(b.Notices.Shown);
        var t = (await b.Submit("帮我把这个文件重命名成报告", InputChannel.Voice))!;
        await Until.Paused(t);
        Assert.Equal(TaskState.Unfinished, t.Status);
        Assert.Contains("没有找到 Codex", t.Note);
        Assert.Contains("基本操作", t.Note);
        Assert.Empty(b.Engine.Tasks.Active);
        Assert.Equal(TaskState.Completed, (await b.Run("静音", InputChannel.Voice)).Status);
        Assert.True(b.Volume.Muted);
    }
}
