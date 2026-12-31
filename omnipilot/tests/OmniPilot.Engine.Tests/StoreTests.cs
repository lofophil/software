using System.ComponentModel;
using System.Diagnostics;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Sources;
using OmniPilot.Mocks;
using static OmniPilot.Engine.Tests.Bench;

namespace OmniPilot.Engine.Tests;

/// <summary>微软商店版 Codex：从系统查询位置，复制出来再启动。安装文件夹由测试建立，权限和真实的一样。</summary>
public class StoreTests
{
    private static readonly string Gui = Path.Combine(AppContext.BaseDirectory, "OmniPilot.TestWindow.exe");

    private sealed class Pc : IDisposable
    {
        public readonly string Dir = NewDir();
        public readonly StoreApp Store;
        /// <summary>签名检查的结果，默认都是 OpenAI 的。</summary>
        public Func<string, string?> Publisher = _ => "OpenAI OpCo, LLC";
        public bool Broken;
        public Pc() => Store = new(Dir);
        public ProgramPlaces Places => new(At("L"), At("R"), At("P"), "") { Store = p => Broken ? null : Store.Find(p), Publisher = f => Publisher(f) };
        public string At(params string[] p) => Path.Combine([Dir, .. p]);
        public string Copies => At("copies");
        public StoreCopies Copier() => new(Copies, f => Publisher(f));
        public string[] Kept => Directory.Exists(Copies) ? [.. Directory.GetDirectories(Copies).Select(d => Path.GetFileName(d)!)] : [];
        public void Dispose()
        {
            Store.Dispose();
            for (int i = 0; i < 60 && Directory.Exists(Dir); i++)
                try { Directory.Delete(Dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    private static string Cli(StorePackage p) => Path.Combine(p.Folder, "app", "resources", "codex.exe");

    // ---------- 查找 ----------

    /// <summary>第 2 条：从系统查到位置；用命令程序，不用界面程序。普通用户不能列出 WindowsApps，见 App.Tests 的 StoreProcessTests。</summary>
    [Fact]
    public void TheStoreIsAskedInsteadOfListingTheFolder()
    {
        using var pc = new Pc();
        var p = pc.Store.Install("26.1218.14179.0", Gui);
        Assert.Equal([Cli(p)], ProgramLocator.Codex(null, pc.Places));
        Assert.Equal(new Version(26, 1218, 14179, 0), p.Version);
    }

    /// <summary>第 4 条：选安装文件夹、它的上级或下级、界面程序、命令程序、组件，或更新前的旧位置，结果都一样。</summary>
    [Fact]
    public void AnythingChosenInTheStoreFolderLeadsToTheInstalledVersion()
    {
        using var pc = new Pc();
        var old = pc.Store.Install("26.1201.1.0", Gui).Folder;
        var p = pc.Store.Install("26.1218.14179.0", Gui);
        foreach (var chosen in new[] { p.Folder, p.Folder + "\\", Path.GetDirectoryName(p.Folder)!, Path.Combine(p.Folder, "app"), Path.Combine(p.Folder, "app", "Codex.exe"), Cli(p),
            Path.Combine(p.Folder, "app", "resources", "codex-command-runner.exe"), $"\"{p.Folder}\"", old, Path.Combine(old, "app", "Codex.exe") })
            Assert.Equal([Cli(p)], ProgramLocator.Codex(chosen, pc.Places));
        Assert.Empty(ProgramLocator.Codex(pc.At("WindowsApps", "Other.App_1.0.0.0_x64__sample"), pc.Places)); // 选的是别的软件
        Assert.Empty(ProgramLocator.Claude(p.Folder, pc.Places));
    }

    /// <summary>商店应用在用户文件夹里的入口没有内容，选它时也用商店版的命令程序。</summary>
    [Fact]
    public void TheAppAliasLeadsToTheInstalledVersion()
    {
        using var pc = new Pc();
        var p = pc.Store.Install("26.1218.14179.0", Gui);
        var alias = pc.At("L", "Microsoft", "WindowsApps", "codex.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(alias)!);
        File.WriteAllText(alias, "");
        Assert.Equal([Cli(p)], ProgramLocator.Codex(alias, pc.Places));
        Assert.Equal([Cli(p)], ProgramLocator.Codex(null, pc.Places));
        pc.Store.Uninstall();
        Assert.Equal([alias], ProgramLocator.Codex(null, pc.Places));
    }

    /// <summary>真实的 Windows 接口：没有安装的返回空的；系统自带的应用能查到位置。</summary>
    [Fact]
    public void TheWindowsInterfaceWorks()
    {
        Assert.Empty(StoreApps.Find("OmniPilot.NoSuchApp_8wekyb3d8bbwe")!);
        var some = new[] { "windows.immersivecontrolpanel_cw5n1h2txyewy", "Microsoft.Windows.ShellExperienceHost_cw5n1h2txyewy", "Microsoft.AAD.BrokerPlugin_cw5n1h2txyewy" }.SelectMany(f => StoreApps.Find(f) ?? []).ToList();
        Assert.NotEmpty(some);
        Assert.All(some, p => Assert.True(Directory.Exists(p.Folder) && p.Version > new Version(1, 0), p.ToString()));
    }

    // ---------- 复制 ----------

    [Fact]
    public void OnlyTheProgramAndItsPartsAreCopied()
    {
        using var pc = new Pc();
        var p = pc.Store.Install("26.1218.14179.0", Gui);
        Assert.Equal(5, Assert.Throws<Win32Exception>(() => Process.Start(new ProcessStartInfo(Cli(p)) { UseShellExecute = false })).NativeErrorCode); // 和真实的一样：拒绝访问
        var before = Directory.GetFiles(p.Folder, "*", SearchOption.AllDirectories).ToDictionary(f => f, f => (File.GetLastWriteTimeUtc(f), Convert.ToHexString(File.ReadAllBytes(f)).GetHashCode()));
        var exe = pc.Copier().Get(Cli(p));
        Assert.StartsWith("26.1218.14179.0-", Path.GetFileName(Path.GetDirectoryName(exe)));
        Assert.Equal([.. StoreApp.Parts.Append("files.json").Order(StringComparer.Ordinal)], Directory.GetFiles(Path.GetDirectoryName(exe)!).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        Assert.Equal(File.ReadAllBytes(Cli(p)), File.ReadAllBytes(exe));
        Assert.Equal(before, Directory.GetFiles(p.Folder, "*", SearchOption.AllDirectories).ToDictionary(f => f, f => (File.GetLastWriteTimeUtc(f), Convert.ToHexString(File.ReadAllBytes(f)).GetHashCode()))); // 没有改商店版
        var written = File.GetLastWriteTimeUtc(exe);
        Assert.Equal(exe, pc.Copier().Get(Cli(p)));
        Assert.Equal(written, File.GetLastWriteTimeUtc(exe)); // 第二次不再复制
        Assert.Single(pc.Kept);
    }

    /// <summary>副本被改过、少了组件，或多出一个 dll：不使用，重新复制。</summary>
    [Theory]
    [InlineData("changed")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("list")]
    public void ADamagedCopyIsMadeAgain(string how)
    {
        using var pc = new Pc();
        var p = pc.Store.Install("26.1218.14179.0", Gui);
        var exe = pc.Copier().Get(Cli(p));
        var dir = Path.GetDirectoryName(exe)!;
        switch (how)
        {
            case "changed": using (var f = File.OpenWrite(exe)) { f.Position = f.Length / 2; f.WriteByte(0x5A); f.WriteByte(0xA5); f.WriteByte(0x11); } break;
            case "missing": File.Delete(Path.Combine(dir, StoreApp.Parts[1])); break;
            case "extra": File.WriteAllText(Path.Combine(dir, "version.dll"), "别人放的"); break;
            case "list": File.WriteAllText(Path.Combine(dir, "files.json"), "{"); break;
        }
        Assert.Equal(exe, pc.Copier().Get(Cli(p)));
        Assert.Equal(File.ReadAllBytes(Cli(p)), File.ReadAllBytes(exe));
        Assert.Equal(5, Directory.GetFiles(dir).Length);
    }

    /// <summary>没有 OpenAI 签名的不启动，也不留下文件；组件没有签名时只跳过它。</summary>
    [Fact]
    public void ProgramsWithoutTheSignatureAreRefused()
    {
        using var pc = new Pc();
        var p = pc.Store.Install("26.1218.14179.0", Gui);
        foreach (var bad in new string?[] { null, "Example Ltd", "OpenAIx Ltd", "Not OpenAI" })
        {
            pc.Publisher = _ => bad;
            Assert.Equal(CopyProblem.Signature, Assert.Throws<CopyException>(() => pc.Copier().Get(Cli(p))).Problem);
            Assert.Empty(pc.Kept);
        }
        // 原来的有签名，复制后的没有
        pc.Publisher = f => f.Contains("WindowsApps") ? "OpenAI" : null;
        Assert.Equal(CopyProblem.Signature, Assert.Throws<CopyException>(() => pc.Copier().Get(Cli(p))).Problem);
        Assert.Empty(pc.Kept);
        pc.Publisher = f => f.EndsWith("command-runner.exe") ? null : "OpenAI, L.L.C.";
        var dir = Path.GetDirectoryName(pc.Copier().Get(Cli(p)))!;
        Assert.False(File.Exists(Path.Combine(dir, "codex-command-runner.exe")));
        Assert.True(File.Exists(Path.Combine(dir, "codex-code-mode-host.exe")));
    }

    /// <summary>更新后删除旧副本；旧的正在运行时一个文件也不删，结束后再删。</summary>
    [Fact]
    public void OldCopiesAreRemovedWhenTheyAreNotRunning()
    {
        using var pc = new Pc();
        var c = pc.Copier();
        var first = c.Get(Cli(pc.Store.Install("26.1218.14179.0", Gui)));
        var p = pc.Store.Install("26.1225.1.0", Gui);
        var second = c.Get(Cli(p));
        Directory.CreateDirectory(Path.Combine(pc.Copies, ".new-12345678"));
        using (File.Open(first, FileMode.Open, FileAccess.Read, FileShare.Read)) // 和正在运行一样，不能删除
        {
            Assert.False(c.Tidy([Cli(p)]));
            Assert.Equal(5, Directory.GetFiles(Path.GetDirectoryName(first)!).Length);
        }
        Assert.True(c.Tidy([Cli(p)]));
        Assert.Equal([Path.GetFileName(Path.GetDirectoryName(second))!], pc.Kept);
    }

    // ---------- 数字签名 ----------

    /// <summary>真实的签名检查：运行测试的程序由 Microsoft 签名；改动一个字节后无效；自己编译的没有签名。</summary>
    [Fact]
    public void WindowsChecksTheSignature()
    {
        using var pc = new Pc();
        var signed = Environment.ProcessPath!;
        Assert.Equal("Microsoft Corporation", Signature.Publisher(signed));
        Assert.False(Signature.IsOpenAi(Signature.Publisher(signed)));
        var changed = pc.At("changed.exe");
        File.Copy(signed, changed);
        Assert.Equal("Microsoft Corporation", Signature.Publisher(changed));
        using (var f = File.OpenWrite(changed)) { f.Position = 0x500; f.WriteByte(0x5A); f.WriteByte(0xA5); f.WriteByte(0x5A); }
        Assert.Null(Signature.Publisher(changed));
        Assert.Null(Signature.Publisher(MockProgram.Exe));
        Assert.Null(Signature.Publisher(pc.At("没有.exe")));
    }

    // ---------- 使用 ----------

    /// <summary>模拟的 codex.exe 只有一个文件，复制到哪里都能运行，和真实的一样；不然下面的测试没有意义。</summary>
    [Fact]
    public async Task TheMockRunsOnItsOwn()
    {
        using var pc = new Pc();
        var mock = new MockProgram(pc.Dir, "alone");
        using var p = ChildProcess.Start(MockProgram.InstallAlone(pc.At("alone"), "codex.exe"), ["auth", "status"], pc.Dir, mock.Env);
        var (o, e) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(p.ExitCode == 0, $"{p.ExitCode}\n{await o}\n{await e}");
        Assert.Single(Directory.GetFiles(pc.At("alone")));
    }

    private static string Log(Bench b) => string.Join('\n', Directory.GetFiles(Path.Combine(b.Dir, "data"), "*.log", SearchOption.AllDirectories).Select(f => { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return new StreamReader(s).ReadToEnd(); })) + "\n" + string.Join('\n', b.Codex.Log);
    private static string Programs(Bench b) => Path.Combine(b.Dir, "data", "programs", "codex-store");
    private static string[] Kept(Bench b) => Directory.Exists(Programs(b)) ? [.. Directory.GetDirectories(Programs(b)).Select(d => Path.GetFileName(d)!)] : [];

    /// <summary>bin 中有可用的程序时用它，不复制；不能用时才复制商店版。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheStoreIsCopiedOnlyWhenTheBinFolderIsNotUsable(bool broken)
    {
        using var pc = new Pc();
        pc.Store.Install("26.1218.14179.0", Gui);
        MockProgram.Install(pc.At("L", "OpenAI", "Codex", "bin", "0abc"), "codex.exe");
        await using var b = new Bench(new() { Places = pc.Places, Codex = new() { Missing = broken ? ["thread/start"] : [], MissingIn = ["0abc"] } });
        var h = await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true);
        Assert.True(h.Ready, h.Message + "\n" + Log(b));
        Assert.Equal(broken, h.Program.Contains("codex-store"));
        Assert.Equal(broken ? 1 : 0, Kept(b).Length);
    }

    /// <summary>软件运行着时商店版更新：下一个任务自动换用新的副本，旧的删除。系统暂时不能查询时不删。</summary>
    [Fact]
    public async Task AStoreUpdateIsFollowedByTheNextTask()
    {
        using var pc = new Pc();
        pc.Store.Install("26.1218.14179.0", Gui);
        await using var b = new Bench(new() { Places = pc.Places });
        Assert.Contains("26.1218.14179.0", (await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true)).Program);
        pc.Store.Install("26.1225.1.0", Gui);
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.True(() => t.Ended || t.Status == TaskState.Paused, "做完");
        Assert.True(t.Status == TaskState.Completed, t.Note + "\n" + Log(b));
        Assert.Contains("26.1225.1.0", b.Engine.Router.Health(SourceIds.Codex)!.Program);
        await Until.True(() => Kept(b) is [var only] && only.StartsWith("26.1225.1.0-"), "删除旧副本");
    }

    [Fact]
    public async Task TheReasonACopyCannotBeMadeIsShown()
    {
        using var pc = new Pc { Publisher = _ => null };
        pc.Store.Install("26.1218.14179.0", Gui);
        await using var b = new Bench(new() { Places = pc.Places });
        var h = await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true);
        Assert.Equal((false, FailKind.NotFound), (h.Ready, h.Problem));
        Assert.Contains("数字签名", h.Message);
        Assert.Equal(0, b.Codex.Count("start"));
        // 有别的可用时换用别的
        MockProgram.Install(pc.At("R", "npm"), "codex.exe");
        Assert.True((await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true)).Ready);
        pc.Broken = true; // 系统不能查询
        Assert.True((await b.Engine.Router.CheckAsync(SourceIds.Codex, default, true)).Ready);
    }
}

/// <summary>第 1、5 条：各种安装方式。</summary>
public class InstallerTests
{
    private sealed class Pc : IDisposable
    {
        public readonly string Dir = NewDir();
        public string Path1 = "";
        public ProgramPlaces Places => new(At("L"), At("R"), At("P"), Path1) { ProgramFiles = At("F"), CodexHome = At("H"), Installed = n => [At("I", n)] };
        public string At(params string[] p) => Path.Combine([Dir, .. p]);
        public string Put(string path, int day = 1)
        {
            var f = Path.Combine(Dir, path);
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllText(f, "");
            File.SetLastWriteTimeUtc(f, new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc));
            return f;
        }
        public void Dispose() { try { Directory.Delete(Dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    private const string CodexNpm = @"codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\codex\codex.exe";

    [Theory]
    [InlineData(@"L\OpenAI\Codex\bin\0abc\codex.exe")] // 桌面版
    [InlineData(@"L\Programs\OpenAI\Codex\bin\codex.exe")] // 官方脚本
    [InlineData(@"H\packages\standalone\current\bin\codex.exe")] // 官方脚本，改过 CODEX_HOME
    [InlineData(@"I\codex\resources\codex.exe")] // 安装程序，位置从“已安装的应用”读取
    [InlineData(@"L\Microsoft\WinGet\Links\codex.exe")]
    [InlineData(@"L\Microsoft\WinGet\Packages\OpenAI.Codex_Microsoft.Winget.Source_8wekyb3d8bbwe\codex-x86_64-pc-windows-msvc.exe")] // 没有开发者模式，没有链接
    [InlineData(@"F\WinGet\Packages\OpenAI.Codex_Microsoft.Winget.Source_8wekyb3d8bbwe\codex.exe")] // 为所有用户安装
    [InlineData(@"L\pnpm\global\5\node_modules\@openai\" + CodexNpm)]
    [InlineData(@"P\.bun\install\global\node_modules\@openai\" + CodexNpm)]
    [InlineData(@"L\Yarn\Data\global\node_modules\@openai\" + CodexNpm)]
    [InlineData(@"L\Volta\tools\image\packages\@openai\" + CodexNpm)]
    [InlineData(@"R\nvm\v24.1.0\node_modules\@openai\" + CodexNpm)]
    [InlineData(@"F\nodejs\node_modules\@openai\" + CodexNpm)]
    [InlineData(@"P\.vscode\extensions\openai.chatgpt-26.1.2-win32-x64\bin\windows-x86_64\codex.exe")]
    [InlineData(@"P\.cursor\extensions\openai.chatgpt-26.1.2-universal\bin\windows-x86_64\codex.exe")]
    [InlineData(@"P\.vscode-oss\extensions\openai.chatgpt-26.1.2\bin\windows-x86_64\codex.exe")]
    public void CodexIsFound(string path)
    {
        using var pc = new Pc();
        Assert.Equal([pc.Put(path)], ProgramLocator.Codex(null, pc.Places));
    }

    [Theory]
    [InlineData(@"R\Claude\claude-code\2.1.10\claude.exe")]
    [InlineData(@"L\Packages\Claude_sample\LocalCache\Roaming\Claude\claude-code\2.1.10\claude.exe")]
    [InlineData(@"P\.local\bin\claude.exe")] // 官方脚本
    [InlineData(@"L\Microsoft\WinGet\Links\claude.exe")]
    [InlineData(@"L\Microsoft\WinGet\Packages\Anthropic.ClaudeCode_Microsoft.Winget.Source_8wekyb3d8bbwe\claude.exe")]
    [InlineData(@"F\WinGet\Links\claude.exe")]
    [InlineData(@"I\claude\claude.exe")]
    [InlineData(@"P\.claude\local\node_modules\@anthropic-ai\claude-code\bin\claude.exe")]
    [InlineData(@"L\pnpm\global\5\node_modules\@anthropic-ai\claude-code\bin\claude.exe")]
    [InlineData(@"P\.bun\install\global\node_modules\@anthropic-ai\claude-code\bin\claude.exe")]
    [InlineData(@"R\fnm\node-versions\v24.1.0\installation\node_modules\@anthropic-ai\claude-code\bin\claude.exe")]
    [InlineData(@"P\.vscode\extensions\anthropic.claude-code-2.1.10-win32-x64\resources\native-binary\claude.exe")]
    [InlineData(@"P\.windsurf\extensions\anthropic.claude-code-2.1.10\resources\native-binary\claude.exe")]
    public void ClaudeCodeIsFound(string path)
    {
        using var pc = new Pc();
        Assert.Equal([pc.Put(path)], ProgramLocator.Claude(null, pc.Places));
    }

    /// <summary>插件更新后旧的文件夹可能还在：用新的。</summary>
    [Fact]
    public void TheNewestExtensionComesFirst()
    {
        using var pc = new Pc();
        var old = pc.Put(@"P\.vscode\extensions\openai.chatgpt-26.1.2\bin\windows-x86_64\codex.exe", 3);
        var now = pc.Put(@"P\.vscode\extensions\openai.chatgpt-26.1.10\bin\windows-x86_64\codex.exe", 9);
        Assert.Equal([now, old], ProgramLocator.Codex(null, pc.Places));
    }

    /// <summary>pnpm 的包是链接，程序包在链接目标的旁边，不在它里面。</summary>
    [Fact]
    public void PnpmLinksAreFollowed()
    {
        using var pc = new Pc();
        var exe = pc.Put(@"L\pnpm\global\5\.pnpm\codex\node_modules\@openai\codex-win32-x64\vendor\codex.exe");
        var real = Directory.CreateDirectory(pc.At("L", "pnpm", "global", "5", ".pnpm", "codex", "node_modules", "@openai", "codex")).FullName;
        Directory.CreateDirectory(pc.At("L", "pnpm", "global", "5", "node_modules", "@openai"));
        Junction(pc.At("L", "pnpm", "global", "5", "node_modules", "@openai", "codex"), real);
        Assert.Equal([exe], ProgramLocator.Codex(null, pc.Places));
    }

    /// <summary>普通用户不能建立符号链接，pnpm 用的是目录联接。</summary>
    private static void Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, ArgumentList = { "/c", "mklink", "/J", link, target } })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    /// <summary>转发用的小程序排在真正的程序后面；只有它时也能用。</summary>
    [Fact]
    public void ShimsComeLast()
    {
        using var pc = new Pc();
        var shim = pc.Put(@"P\.bun\bin\codex.exe");
        pc.Path1 = Path.GetDirectoryName(shim)!;
        Assert.Equal([shim], ProgramLocator.Codex(null, pc.Places));
        var real = pc.Put(@"P\.bun\install\global\node_modules\@openai\" + CodexNpm);
        Assert.Equal([real, shim], ProgramLocator.Codex(null, pc.Places));
    }

    /// <summary>选了放在旁边的组件时，用同一个文件夹中的命令程序。</summary>
    [Fact]
    public void ChoosingAPartUsesTheProgramBesideIt()
    {
        using var pc = new Pc();
        var exe = pc.Put(@"X\codex.exe");
        Assert.Equal([exe], ProgramLocator.Codex(pc.Put(@"X\codex-command-runner.exe"), pc.Places));
        var named = pc.Put(@"Y\codex-x86_64-pc-windows-msvc.exe");
        Assert.Equal([named], ProgramLocator.Codex(named, pc.Places));
        Assert.Equal([named], ProgramLocator.Codex(pc.At("Y"), pc.Places));
    }
}
