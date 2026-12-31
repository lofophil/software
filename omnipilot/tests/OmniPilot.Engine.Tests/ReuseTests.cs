using System.Diagnostics;
using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Direct;
using OmniPilot.Mocks;
using Xunit.Abstractions;

namespace OmniPilot.Engine.Tests;

/// <summary>1.1.1 第 2、3、5、8 条：先用已经打开的窗口、磁盘名称、关闭这个文件夹。用假的窗口列表。</summary>
public class ReuseTests
{
    private static DirectRules Rules(Bench b, string drives = "CDE") => new(new FakeApps("记事本", "计算器", "我的电脑"), new FakeFiles(@"C:\sample\报告.docx") { Drives = [.. drives] }, b.Core.Settings, b.Core.Text, _ => null, b.Desk);
    private static string Args(DirectPlan p) => JsonSerializer.Serialize(Assert.Single(p.Steps).Args, CoreJson.Options);

    // ---------- 磁盘 ----------

    [Theory]
    [InlineData("D盘")] [InlineData("D 盘")] [InlineData("d盘")] [InlineData("打开D盘")] [InlineData("打开：D盘")] [InlineData("打开: D 盘")] [InlineData("打开，D盘")] [InlineData("打开，D盘。")] [InlineData("打开 D 盘")]
    [InlineData("我的电脑D盘")] [InlineData("打开我的电脑的D盘")] [InlineData("我的电脑，D盘")] [InlineData("打开我的电脑里的 D 盘")] [InlineData("本地磁盘D")] [InlineData("打开本地磁盘 D")] [InlineData("本地磁盘(D:)")] [InlineData("打开本地磁盘（D:）")]
    [InlineData("磁盘D")] [InlineData("D磁盘")] [InlineData("请帮我打开一下D盘")] [InlineData("把D盘打开")] [InlineData("进入D盘")] [InlineData("D:")] [InlineData(@"D:\")] [InlineData(@"打开 D:\")] [InlineData("打 开 D 盘")]
    [InlineData("D drive")] [InlineData("open D drive")] [InlineData("open the D drive")] [InlineData("open drive D")] [InlineData("Open D: drive please")] [InlineData("local disk D")] [InlineData("show me the D drive")]
    public async Task DrivesOpenDirectly(string said)
    {
        await using var b = new Bench();
        var p = Rules(b).Match(said);
        Assert.NotNull(p);
        Assert.Equal("open_file", Assert.Single(p.Steps).Tool);
        Assert.Equal(@"D:\", JsonDocument.Parse(Args(p)).RootElement.GetProperty("path").GetString());
    }

    [Theory]
    [InlineData("D")] [InlineData("打开D")] [InlineData("open d")] [InlineData("整理D盘")] [InlineData("D盘里有什么")] [InlineData("把文件复制到D盘")] [InlineData("清理 D 盘的垃圾")] [InlineData("打开D盘里的报告")] [InlineData("D盘怎么打不开")] [InlineData("不要打开D盘")] [InlineData("clean the D drive")]
    public async Task OtherWordsAboutDrivesAreNotOpened(string said)
    {
        await using var b = new Bench();
        // 可以按名称找到文件（例如“报告.docx”里有 d），但不能当成磁盘
        Assert.DoesNotMatch(@":\\""", Rules(b).Match(said) is { Steps.Count: > 0 } p ? Args(p) : "");
    }

    /// <summary>每个存在的盘符都能打开；不存在的说明原因。两种都不经过模型。</summary>
    [Fact]
    public async Task ExistingDrivesOpenAndMissingOnesAreExplained()
    {
        await using var b = new Bench();
        var ready = DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => d.Name[0]).ToList();
        Assert.NotEmpty(ready);
        b.Launcher.Run = x => b.Desk.Add("explorer", $"本地磁盘 ({x[..2]})", cls: "CabinetWClass");
        foreach (var d in ready)
        {
            var t = await b.Run($"打开{d}盘");
            Assert.True(t is { Status: TaskState.Completed, Direct: true }, t.Note);
        }
        Assert.Equal(ready.Select(d => d + @":\"), b.Launcher.Opened);
        char none = Enumerable.Range('A', 26).Select(c => (char)c).First(c => DriveInfo.GetDrives().All(d => d.Name[0] != c));
        var failed = await b.Run($"{none} 盘");
        Assert.Equal(TaskState.Unfinished, failed.Status);
        Assert.StartsWith($"这台电脑上没有 {none} 盘。现在有：", failed.Note);
        Assert.Equal((ready.Count, 0), (b.Launcher.Opened.Count, b.Codex.Turns));
    }

    /// <summary>本机语音识别的词表里有每个盘符和“关闭这个文件夹”等说法。</summary>
    [Fact]
    public async Task TheLocalVocabularyHasDrives()
    {
        await using var b = new Bench();
        var zh = Rules(b).Phrases(false);
        foreach (var s in new[] { "C盘", "D盘", "打开E盘", "打开我的电脑D盘", "本地磁盘D", "打开我的电脑", "关闭这个文件夹", "再打开一个记事本", "新建记事本" }) Assert.Contains(s, zh);
        var en = Rules(b).Phrases(true);
        foreach (var s in new[] { "D drive", "open the D drive", "open drive E", "close this folder" }) Assert.Contains(s, en);
    }

    // ---------- 先用已经打开的窗口 ----------

    [Fact]
    public async Task OpensOnceAndOnlyOpensAnotherWhenAsked()
    {
        await using var b = new Bench();
        int n = 0;
        b.Launcher.Run = x => b.Desk.Add(x[4..], $"{x[4..]} {++n}", front: true);
        foreach (var (say, opened) in new[] { ("打开记事本", 1), ("打开计算器", 2), ("打开记事本", 2), ("打开一个记事本", 2), ("再打开一个记事本", 3), ("打开记事本", 3), ("新建记事本", 4), ("open another 记事本", 5), ("打开计算器", 5) })
        {
            var t = await b.Run(say);
            Assert.True(t is { Status: TaskState.Completed, Direct: true }, $"{say}：{t.Note}");
            Assert.True(b.Launcher.Opened.Count == opened, $"{say}：打开了 {b.Launcher.Opened.Count} 次");
            Assert.Contains(say.Contains("计算器") ? "计算器" : "记事本", b.Desk.Foreground()!.Title);
        }
        Assert.Equal(0, b.Codex.Turns);
    }

    /// <summary>有几个窗口时用刚才操作的那个，不是最上层的；最小化的商店应用也认得出。</summary>
    [Fact]
    public async Task TheLastUsedWindowComesFirst()
    {
        await using var b = new Bench();
        b.Desk.Add("记事本", "上面的", front: true);
        var last = b.Desk.Last = b.Desk.Add("记事本", "刚才的");
        b.Desk.Add("ApplicationFrameHost", "计算器", cls: "ApplicationFrameWindow", minimized: true);
        await b.Run("打开记事本");
        Assert.Equal(last.Hwnd, b.Desk.Top);
        await b.Run("打开计算器");
        Assert.Equal("计算器", b.Desk.Foreground()!.Title);
        Assert.Empty(b.Launcher.Opened);
    }

    /// <summary>标题里碰巧有软件名的别的窗口不是它。</summary>
    [Fact]
    public async Task OtherWindowsWithTheNameAreNotUsed()
    {
        await using var b = new Bench();
        b.Desk.Add("chrome", "怎样使用 - 记事本", front: true);
        b.Desk.Add("explorer", "记事本", cls: "CabinetWClass");
        b.Launcher.Run = x => b.Desk.Add("记事本", "无标题", front: true);
        Assert.Equal(TaskState.Completed, (await b.Run("打开记事本")).Status);
        Assert.Single(b.Launcher.Opened);
    }

    // ---------- 我的电脑 ----------

    private static Setup WithThisPc => new() { Apps = new("记事本", "计算器", "我的电脑") { Targets = { ["我的电脑"] = AppIndex.ThisPc } } };

    /// <summary>AT1-02：“此电脑”的窗口在最前面、在后面、最小化时再说一遍，都马上切换过去，不再请求打开。中英文标题和 Windows 11 的标题都认得。</summary>
    [Theory]
    [InlineData("此电脑")] [InlineData("This PC")] [InlineData("此电脑 - 文件资源管理器")] [InlineData("此电脑 和另外 2 个选项卡 - 文件资源管理器")] [InlineData("This PC and 1 more tab - File Explorer")]
    public async Task ThisPcIsReusedWhereverItIs(string title)
    {
        foreach (var where in new[] { "前面", "后面", "最小化" })
        {
            await using var b = new Bench(WithThisPc);
            var other = b.Desk.Add("explorer", "本地磁盘 (D:)", cls: "CabinetWClass", front: true);
            b.Desk.Paths[other.Hwnd] = [@"D:\"];
            var pc = b.Desk.Add("explorer", title, cls: "CabinetWClass", front: where == "前面", minimized: where == "最小化");
            if (!title.Contains("另外") && !title.Contains("more")) b.Desk.Paths[pc.Hwnd] = [AppIndex.ThisPcPath];
            var clock = Stopwatch.StartNew();
            var t = await b.Run("打开我的电脑");
            Assert.True(t is { Status: TaskState.Completed, Direct: true }, $"{where}：{t.Note}");
            Assert.True(clock.ElapsedMilliseconds < 1500, $"{where}：{clock.ElapsedMilliseconds} 毫秒");
            Assert.Empty(b.Launcher.Opened);
            Assert.Equal(pc.Hwnd, b.Desk.Top);
        }
    }

    /// <summary>D 盘、名称相同的普通文件夹、网页和别的软件都不是“此电脑”；说“再打开一个”时仍然新开。</summary>
    [Fact]
    public async Task OtherWindowsAreNotThisPc()
    {
        await using var b = new Bench(WithThisPc);
        var d = b.Desk.Add("explorer", "本地磁盘 (D:)", cls: "CabinetWClass", front: true);
        b.Desk.Paths[d.Hwnd] = [@"D:\"];
        var same = b.Desk.Add("explorer", "此电脑", cls: "CabinetWClass"); // 磁盘里名称相同的文件夹
        b.Desk.Paths[same.Hwnd] = [@"D:\资料\此电脑"];
        b.Desk.Add("explorer", "此电脑的备份", cls: "CabinetWClass");
        b.Desk.Add("explorer", "此电脑", cls: "#32770");
        b.Desk.Add("chrome", "此电脑", cls: "Chrome_WidgetWin_1");
        b.Launcher.Run = _ => b.Desk.Add("explorer", "This PC", cls: "CabinetWClass");
        Assert.Equal(TaskState.Completed, (await b.Run("打开我的电脑")).Status);
        Assert.Equal([AppIndex.ThisPc], b.Launcher.Opened);
        Assert.Equal("This PC", b.Desk.Foreground()!.Title);
        Assert.Equal(TaskState.Completed, (await b.Run("打开我的电脑")).Status);
        Assert.Single(b.Launcher.Opened);
        Assert.Equal(TaskState.Completed, (await b.Run("再打开一个我的电脑")).Status);
        Assert.Equal(2, b.Launcher.Opened.Count);
    }

    /// <summary>Windows 11：“此电脑”在另一个标签页里，切换到那个标签页。</summary>
    [Fact]
    public async Task ThisPcInAnotherTab()
    {
        await using var b = new Bench(WithThisPc);
        var w = b.Desk.Add("explorer", "下载和另外 1 个选项卡 - 文件资源管理器", cls: "CabinetWClass", front: true);
        (b.Desk.Paths[w.Hwnd], b.Desk.Tabs[w.Hwnd]) = ([@"C:\sample\下载", AppIndex.ThisPcPath], ["下载", "此电脑"]);
        Assert.Equal(TaskState.Completed, (await b.Run("打开我的电脑")).Status);
        Assert.Empty(b.Launcher.Opened);
        Assert.Equal("此电脑", b.Desk.Foreground()!.Title);
    }

    /// <summary>开始菜单里的“This PC”也要用同一个入口，否则会当成软件，认不出已经打开的窗口。真实的软件列表，只读取。</summary>
    [Fact]
    public void TheStartMenuEntryIsTheSameThisPc()
    {
        Assert.True(AppIndex.IsThisPc("This PC", "Microsoft.Windows.Computer"));
        Assert.True(AppIndex.IsThisPc("Dieser PC", "Microsoft.Windows.Computer"));
        Assert.False(AppIndex.IsThisPc("File Explorer", "Microsoft.Windows.Explorer"));
        Assert.False(AppIndex.IsThisPc("PC Manager", "Example.PCManager"));
        IAppIndex apps = new AppIndex();
        foreach (var name in new[] { "我的电脑", "此电脑", "This PC", "my computer" })
            Assert.Equal(AppIndex.ThisPc, Assert.Single(apps.Find(name, out _)).Target);
    }

    private static async Task<(int Opened, string Front)> Show(FakeDesk desk, OpenTarget what, Action? open = null)
    {
        int n = 0;
        var o = new WindowOpener(desk, new TextCatalog()) { Limit = TimeSpan.FromMilliseconds(400), Reuse = TimeSpan.FromSeconds(9), Steady = TimeSpan.FromMilliseconds(100), Settle = TimeSpan.FromMilliseconds(10) };
        await o.OpenAsync(what, () => { n++; open?.Invoke(); return 0; }, default);
        return (n, desk.Foreground()?.Title ?? "");
    }

    /// <summary>文件：“旧报告”“报告 (2)”不是“报告”；还有同名文件时看标题分不清，正常打开。</summary>
    [Fact]
    public async Task FilesAreOnlyReusedWhenCertain()
    {
        var desk = new FakeDesk();
        desk.Add("winword", "旧报告.docx - Word");
        desk.Add("winword", "报告 (2).docx - Word");
        var file = new FileTarget(@"C:\sample\报告.docx", false) { Program = "winword", Unique = true };
        Assert.Equal(1, (await Show(desk, file)).Opened);
        desk.Add("winword", "报告.docx [兼容模式] - Word");
        Assert.Equal((0, "报告.docx [兼容模式] - Word"), await Show(desk, file));
        Assert.Equal(1, (await Show(desk, file with { Unique = false })).Opened);
    }

    /// <summary>文件夹按路径核对；Windows 11 的标题和标签页也认得出。</summary>
    [Fact]
    public async Task FoldersAndWindows11Tabs()
    {
        var desk = new FakeDesk();
        var other = desk.Add("explorer", "资料", cls: "CabinetWClass");
        desk.Paths[other.Hwnd] = [@"C:\别处\资料"];
        var folder = new FileTarget(@"C:\sample\资料", true, "资料") { Program = "explorer" };
        Assert.Equal(1, (await Show(desk, folder)).Opened); // 只是名称相同
        var mine = desk.Add("explorer", "资料 - 文件资源管理器", cls: "CabinetWClass");
        desk.Paths[mine.Hwnd] = [@"C:\sample\资料"];
        Assert.Equal((0, mine.Title), await Show(desk, folder));
        desk.Remove(mine);
        var tabs = desk.Add("explorer", "下载和另外 1 个选项卡 - 文件资源管理器", cls: "CabinetWClass");
        (desk.Paths[tabs.Hwnd], desk.Tabs[tabs.Hwnd]) = ([@"C:\sample\下载", @"C:\sample\资料"], ["下载", "资料"]);
        Assert.Equal((0, "资料"), await Show(desk, folder));
        // 记事本的另一个标签页
        var pad = desk.Add("Notepad", "别的.txt - Notepad");
        desk.Tabs[pad.Hwnd] = ["别的.txt", "记录.txt"];
        Assert.Equal((0, "记录.txt"), await Show(desk, new FileTarget(@"C:\sample\记录.txt", false) { Program = "Notepad", Unique = true }));
        // 新开的标签页只会改变标题
        Assert.Equal((0, "记录.txt"), await Show(desk, new AppTarget(["记事本", "Notepad"], "Microsoft.WindowsNotepad_x!App")));
    }

    // ---------- 记录 ----------

    [Theory]
    [InlineData("记录今天天气不太好", "今天天气不太好")] [InlineData("记录一下今天天气不太好。", "今天天气不太好")] [InlineData("帮我记下明天九点开会，带上报告", "明天九点开会，带上报告")]
    [InlineData("记录：这个窗口很好用吗？", "这个窗口很好用吗？")] [InlineData("写下来 买牛奶", "买牛奶")] [InlineData("输入你好", "你好")] [InlineData("在记事本里写今天天气不太好", "今天天气不太好")] [InlineData("write down buy some milk", "buy some milk")]
    public async Task NotesGoToTheOpenNotepad(string said, string text)
    {
        await using var b = new Bench();
        Assert.False(Rules(b).Match(said) is { Steps: [{ Tool: "note" }] }); // 没有记事本时交给模型
        b.Desk.Last = b.Desk.Add("notepad", "无标题 - 记事本");
        b.Desk.Add("chrome", "网页", front: true);
        var p = Rules(b).Match(said);
        Assert.Equal("note", Assert.Single(p!.Steps).Tool);
        Assert.Equal(text, JsonDocument.Parse(Args(p)).RootElement.GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("记录这个网页的标题")] [InlineData("记录今天的天气")] [InlineData("写一首诗")] [InlineData("在记事本里写一首关于春天的诗")] [InlineData("记录在哪里")] [InlineData("记录下来")] [InlineData("输入法设置")] [InlineData("记录片推荐")] [InlineData("write a poem")] [InlineData("记录一下屏幕上的内容，然后保存")]
    public async Task ThingsToLookUpOrComposeGoToTheModel(string said)
    {
        await using var b = new Bench();
        b.Desk.Last = b.Desk.Add("notepad", "无标题 - 记事本", front: true);
        Assert.False(Rules(b).Match(said) is { Steps: [{ Tool: "note" }] });
    }

    /// <summary>AT1-02：先打开记事本，再打开计算器，“记录”仍写进刚才的记事本；“输入”的规则不变，写到当前窗口。记事本关闭以后才交给模型。</summary>
    [Fact]
    public async Task OpeningOtherThingsDoesNotLoseTheNotepad()
    {
        await using var b = new Bench(new() { Apps = new("记事本", "计算器") });
        b.Launcher.Run = x => b.Desk.Add(x.EndsWith("记事本") ? "notepad" : "计算器", x.EndsWith("记事本") ? "无标题 - 记事本" : "计算器");
        foreach (var s in new[] { "打开记事本", "打开计算器" }) Assert.Equal(TaskState.Completed, (await b.Run(s)).Status);
        Assert.Equal("计算器", b.Desk.Foreground()!.Title);
        foreach (var s in new[] { "记录今天天气不太好", "记下明天开会" }) Assert.Equal("note", Assert.Single(Rules(b).Match(s)!.Steps).Tool);
        Assert.Equal("act", Assert.Single(Rules(b).Match("输入 12")!.Steps).Tool);
        b.Desk.Remove(b.Desk.Pad!);
        b.Desk.Pad = null;
        Assert.Null(Rules(b).Match("记录今天天气不太好"));
    }

    // ---------- 关闭这个文件夹 ----------

    [Theory]
    [InlineData("关闭这个文件夹")] [InlineData("关闭文件夹")] [InlineData("把这个文件夹关掉")] [InlineData("关掉当前文件夹")] [InlineData("关闭刚才打开的文件夹")] [InlineData("close this folder")]
    public async Task ThisFolderIsTheExplorerWindow(string said)
    {
        await using var b = new Bench();
        Assert.Null(Rules(b).Match(said)); // 没有打开的文件夹
        b.Desk.Add("winword", "合同 - Word", front: true);
        Assert.Null(Rules(b).Match(said)); // 不会关掉别的软件
        var folder = b.Desk.Add("explorer", "下载", cls: "CabinetWClass");
        var behind = Args(Rules(b).Match(said)!);
        Assert.Contains("\"window\":\"下载\"", behind);
        b.Desk.Last = folder;
        var p = Rules(b).Match(said)!;
        Assert.Equal("window", Assert.Single(p.Steps).Tool);
        Assert.Contains("\"action\":\"close\"", Args(p));
        Assert.Contains("\"tab\":true", Args(p));
        Assert.DoesNotContain("\"window\"", Args(p));
    }

    [Theory]
    [InlineData("把灯关掉")] [InlineData("把门关上")] [InlineData("把合同关掉")]
    public async Task OtherThingsAreNotClosed(string said)
    {
        await using var b = new Bench();
        b.Desk.Add("winword", "合同 - Word", front: true);
        Assert.Null(Rules(b).Match(said));
    }
}

/// <summary>在真实桌面上：记事本、计算器和自己建立的文件夹。需要已解锁的桌面，不能和其他桌面测试同时运行。</summary>
[Trait("Kind", "Desktop")]
public class ReuseDesktopTests(ITestOutputHelper output)
{
    private static List<WindowRef> Windows(string process) => [.. WindowService.TopLevel().Where(w => w.Process.Equals(process, StringComparison.OrdinalIgnoreCase) && w.Title.Length > 0)];

    /// <summary>打开记事本，接着说“记录今天天气不太好”：只有一个记事本，内容正确。再说“打开记事本”不新开，“再打开一个记事本”才新开。</summary>
    [Fact]
    public async Task OneNotepadWithTheRightText()
    {
        Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");
        var before = Windows("notepad").Select(w => w.Hwnd).ToHashSet();
        Assert.True(before.Count == 0, "已经有打开的记事本，为了不改动它，本测试没有执行");
        List<WindowRef> Mine() => [.. Windows("notepad").Where(w => !before.Contains(w.Hwnd))];
        await using var b = new Bench(new() { RealApps = true });
        try
        {
            async Task Do(string say, int count)
            {
                var t = await b.Run(say);
                output.WriteLine($"{say}：{t.Status} {t.Note}");
                foreach (var s in b.Core.History.Steps(t.Id)) output.WriteLine($"  {s.Tool} {s.State} {s.Note}");
                if (t.Status != TaskState.Completed) output.WriteLine($"  前台 {WindowService.Foreground()}，内容：{string.Join("｜", await Task.WhenAll(Mine().Select(w => Text(b, w))))}");
                Assert.Equal((TaskState.Completed, true), (t.Status, t.Direct));
                Assert.Equal(count, Mine().Count);
            }
            await Do("打开记事本", 1);
            var pad = Mine()[0];
            await Do("记录今天天气不太好", 1);
            Assert.Equal("今天天气不太好", await Text(b, pad));
            await Do("打开记事本", 1);
            await Do("记录明天开会", 1);
            Assert.Equal("今天天气不太好\n明天开会", (await Text(b, pad)).ReplaceLineEndings("\n"));
            await Do("再打开一个记事本", 2);
            await Do("记录第二个", 2);
            Assert.Equal("第二个", await Text(b, Mine().Single(w => w.Hwnd != pad.Hwnd)));
            Assert.Equal(0, b.Codex.Turns);
        }
        finally { foreach (var w in Mine()) { using var p = Process.GetProcessById(w.Pid); p.Kill(); p.WaitForExit(3000); } }
    }

    /// <summary>AT1-02：打开记事本，再打开计算器，“记录……”写进刚才的记事本，计算器还在，没有用模型。</summary>
    [Fact]
    public async Task NotesAfterOpeningTheCalculator()
    {
        Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");
        string[] calc = ["win32calc", "CalculatorApp", "calc", "ApplicationFrameHost"];
        List<WindowRef> All() => [.. Windows("notepad").Concat(calc.SelectMany(Windows))];
        var before = All().Select(w => w.Hwnd).ToHashSet();
        Assert.True(before.Count == 0, "已经有打开的记事本或计算器，为了不改动它，本测试没有执行");
        await using var b = new Bench(new() { RealApps = true });
        try
        {
            foreach (var say in new[] { "打开记事本", "打开计算器", "记录今天天气不太好" })
            {
                var t = await b.Run(say);
                output.WriteLine($"{say}：{t.Status} {t.Note}");
                Assert.Equal((TaskState.Completed, true), (t.Status, t.Direct));
            }
            Assert.Equal("今天天气不太好", await Text(b, Assert.Single(Windows("notepad"))));
            Assert.Equal(2, All().Count);
            Assert.Equal(0, b.Codex.Turns);
        }
        finally { foreach (var w in All()) { using var p = Process.GetProcessById(w.Pid); p.Kill(); p.WaitForExit(3000); } }
    }

    /// <summary>AT1-02：“我的电脑”已经打开，在最前面、在后面、最小化时再说一遍，都在 1 秒左右成功，只有一个窗口；同时开着别的文件夹也不认错。说“再打开一个”才新开。</summary>
    [Fact]
    public async Task ThisPcOpensOnlyOnce()
    {
        Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");
        static bool Folder(WindowRef w) => w.ClassName is "CabinetWClass" or "ExploreWClass";
        var before = Windows("explorer").Where(Folder).Select(w => w.Hwnd).ToHashSet();
        List<WindowRef> New() => [.. Windows("explorer").Where(w => Folder(w) && !before.Contains(w.Hwnd))];
        await using var b = new Bench(new() { RealApps = true });
        List<WindowRef> Pcs() => [.. New().Where(w => w.Title is "This PC" or "此电脑" || w.Title.StartsWith("此电脑") || w.Title.StartsWith("This PC"))];
        Assert.DoesNotContain(Windows("explorer"), w => Folder(w) && (w.Title.StartsWith("此电脑") || w.Title.StartsWith("This PC")));
        var dir = Directory.CreateDirectory(Path.Combine(b.Dir, "示例文件夹-" + Guid.NewGuid().ToString("N")[..6])).FullName;
        var odd = Directory.CreateDirectory(Path.Combine(b.Dir, "示例 文件夹, 甲-" + Guid.NewGuid().ToString("N")[..6])).FullName;
        async Task Say(string what, string say, int pcs)
        {
            var clock = Stopwatch.StartNew();
            var t = await b.Run(say);
            output.WriteLine($"{what}：{say} {clock.ElapsedMilliseconds} 毫秒 {t.Status} {t.Note}");
            Assert.True(t is { Status: TaskState.Completed, Direct: true }, $"{what}：{t.Note}");
            if (what != "第一次" && !say.StartsWith("再")) Assert.True(clock.ElapsedMilliseconds < 1500, $"{what}：{clock.ElapsedMilliseconds} 毫秒");
            Assert.True(Pcs().Count == pcs, $"{what}：有 {Pcs().Count} 个窗口");
            Assert.Contains(WindowService.Foreground()!.Hwnd, Pcs().Select(w => w.Hwnd));
        }
        try
        {
            await Say("第一次", "打开我的电脑", 1);
            await Say("在最前面", "打开我的电脑", 1);
            Assert.Equal(TaskState.Completed, (await b.Run("打开 " + dir)).Status);
            Assert.Equal(Path.GetFileName(dir), WindowService.Foreground()!.Title);
            await Say("在后面", "打开我的电脑", 1);
            WindowService.Show(Pcs()[0], "minimize");
            await Task.Delay(400);
            await Say("最小化", "open this pc", 1);
            await Say("新开", "再打开一个我的电脑", 2);
            Assert.Equal(0, b.Codex.Turns);
            // 普通文件夹也一样，名称里可以有空格和逗号
            var id = b.Core.History.BeginTask("测试", "text", "");
            b.Core.Stop.Arm(id);
            foreach (var path in new[] { dir, odd })
                foreach (var (another, count) in new[] { (false, 1), (true, 2) })
                {
                    var r = await b.Core.Gate.InvokeAsync("open_file", JsonSerializer.SerializeToElement(new { path, @new = another }), new() { TaskId = id, Origin = ActionOrigin.Direct }, default);
                    int have = New().Count(w => w.Title == Path.GetFileName(path));
                    output.WriteLine($"文件夹 {Path.GetFileName(path)}，新开 {another}：{have} 个窗口 {r.Json}");
                    Assert.True(r.Ok, r.Json);
                    Assert.Equal(count, have);
                }
        }
        finally
        {
            foreach (var w in New()) WindowService.RequestClose(w);
            for (int i = 0; i < 50 && New().Count > 0; i++) await Task.Delay(60);
        }
    }

    private static async Task<string> Text(Bench b, WindowRef w)
    {
        var a = new FlaUI.UIA3.UIA3Automation();
        using (a) return await Task.Run(() => a.FromHandle(w.Hwnd).FindAllDescendants().First(e => e.Patterns.Value.IsSupported && !e.Patterns.Value.Pattern.IsReadOnly.ValueOrDefault).Patterns.Value.Pattern.Value.Value);
    }

    /// <summary>自己建立的文件夹：打开两次只有一个窗口，“关闭这个文件夹”关掉它并算完成，浮标上没有“没有完成”。</summary>
    [Fact]
    public async Task ClosesTheFolderAndSaysDone()
    {
        Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");
        await using var b = new Bench(new() { RealApps = true });
        var dir = Directory.CreateDirectory(Path.Combine(b.Dir, "示例文件夹-" + Guid.NewGuid().ToString("N")[..6])).FullName;
        List<WindowRef> Mine() => [.. Windows("explorer").Where(w => w.Title.Contains(Path.GetFileName(dir)))];
        for (int i = 0; i < 2; i++)
        {
            var t = await b.Run("打开 " + dir);
            Assert.True(t.Status == TaskState.Completed, t.Note);
            Assert.Single(Mine());
        }
        var closed = await b.Run("关闭这个文件夹");
        output.WriteLine($"{closed.Status} {closed.Note}");
        Assert.Equal((TaskState.Completed, true), (closed.Status, closed.Direct));
        Assert.Empty(Mine());
        Assert.Empty(b.Floater.Problems);
        Assert.Equal(0, b.Codex.Turns);
    }
}
