using System.Diagnostics;
using System.Text.Json;
using OmniPilot.Assist;
using OmniPilot.Core;
using OmniPilot.Engine;
using OmniPilot.Engine.Sources;
using OmniPilot.Mocks;

namespace OmniPilot.App.Tests;

/// <summary>
/// 1.1.0 补充第 7 条：完整的 OmniPilot.exe 以普通用户权限运行，电脑上只有微软商店版 Codex，%LOCALAPPDATA%\OpenAI\Codex\bin 不存在。
/// </summary>
public class StoreProcessTests
{
    private static string Exe => Environment.GetEnvironmentVariable("OMNIPILOT_APP_EXE") is { Length: > 0 } published ? Path.GetFullPath(published) : Path.Combine(AppContext.BaseDirectory, "OmniPilot.exe");

    private sealed class Running : IAsyncDisposable
    {
        public readonly string Dir = UiHost.NewDir();
        public readonly MockProgram Codex;
        public Process? Process;
        public string Data => Path.Combine(Dir, "data");
        public string Copies => Path.Combine(Data, "programs", "codex-store");
        public string[] Kept => Directory.Exists(Copies) ? [.. Directory.GetDirectories(Copies).Select(d => Path.GetFileName(d)!)] : [];

        public Running(string store, string chosen, bool real = false)
        {
            OrdinaryUser.Allow(Dir);
            Codex = new(Dir, "codex", new() { Turns = [[Step.Say("一年有 365 天。")], [Step.Say("一天有 24 小时。")]] });
            using (var c = new CoreServices(new CoreOptions { DataDir = Data, ShowOverlay = false, InstallHooks = false }))
            {
                UiHost.Seed(c.Settings);
                c.Settings.Set(AssistKeys.Listen, !real);
                if (chosen.Length > 0) c.Settings.Set(EngineKeys.CodexPath, chosen);
            }
            File.WriteAllText(Path.Combine(Dir, "standins.json"), JsonSerializer.Serialize(new
            {
                codex = real ? (object)new { missing = true, store } : new { missing = true, store, env = Codex.Env }, claude = new { missing = true }, open = "record", speech = new { ms_per_char = 30 },
            }));
        }

        public async Task Start()
        {
            Process = OrdinaryUser.Start(Exe, ["--data", Data, "--stand-ins", Path.Combine(Dir, "standins.json")], new Dictionary<string, string?> { ["OMNIPILOT_DATA"] = null });
            await Until.True(() => All("ready").Count > 0 || Process.HasExited, "启动", 30000);
            Assert.False(Process.HasExited);
            Assert.False(All("ready")[0].GetProperty("admin").GetBoolean(), "没有用普通用户权限运行");
        }

        public List<JsonElement> All(string kind = "")
        {
            var file = Path.Combine(Data, "standins.jsonl");
            if (!File.Exists(file)) return [];
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var all = new StreamReader(f).ReadToEnd();
            return [.. all[..(all.LastIndexOf('\n') + 1)].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).Where(e => kind.Length == 0 || e.GetProperty("kind").GetString() == kind)];
        }

        public string Trace => string.Join("\n", All().Select(e => e.GetRawText())) + "\n" + string.Join("\n", Directory.GetFiles(Path.Combine(Data, "logs")).Select(p => { using var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return new StreamReader(f).ReadToEnd(); }));

        public async Task Wait(Func<bool> done, string what, int ms = 30000)
        {
            for (var sw = Stopwatch.StartNew(); !done(); await Task.Delay(50)) Assert.True(sw.ElapsedMilliseconds < ms, $"没有等到{what}：\n{Trace}");
        }

        /// <summary>正在使用这个版本的副本。</summary>
        public Task Uses(string version) => Wait(() => All("codex") is [.., var h] && h.GetProperty("ready").GetBoolean() && h.GetProperty("program").GetString()!.Contains(@"programs\codex-store\" + version + "-"), "使用 " + version);

        public async Task Ask(string question, string answer)
        {
            await Wait(() => All("microphone").Count > 0, "麦克风");
            File.AppendAllText(Path.Combine(Data, "standins.commands.jsonl"), JsonSerializer.Serialize(new { @do = "hear", text = question }) + "\n");
            await Wait(() => All().Any(e => e.GetProperty("kind").GetString()!.EndsWith("speech_start") && e.GetProperty("text").GetString()!.Contains(answer)), "回答");
        }

        public async ValueTask DisposeAsync()
        {
            if (Process is { HasExited: false }) { Process.Kill(true); await Process.WaitForExitAsync(); }
            Process?.Dispose();
            await UiHost.DeleteDir(Dir);
        }
    }

    private static async Task<int> Run(string exe, params string[] args)
    {
        using var p = OrdinaryUser.Start(exe, args);
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        return p.ExitCode;
    }

    /// <summary>没有 bin 文件夹时自动找到；选安装文件夹；选界面程序；运行中商店版更新。都能回答问题，更新后换用新副本并删除旧的。</summary>
    [Theory]
    [Trait("Kind", "Ui")]
    [InlineData("nothing")]
    [InlineData("folder")]
    [InlineData("gui")]
    [InlineData("update")]
    public async Task AnOrdinaryUserCanUseTheStoreVersion(string how)
    {
        var dir = UiHost.NewDir();
        OrdinaryUser.Allow(dir);
        using var store = new StoreApp(dir);
        try
        {
            var p = store.Install("26.1218.14179.0", Exe);
            // 先确认模拟的权限和真实的一样：不能列出 WindowsApps，不能启动里面的程序
            var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            Assert.NotEqual(0, await Run(cmd, "/c", "dir", Path.GetDirectoryName(p.Folder)!));
            Assert.Equal(5, Assert.Throws<System.ComponentModel.Win32Exception>(() => OrdinaryUser.Start(Path.Combine(p.Folder, "app", "resources", "codex.exe"), ["auth", "status"])).NativeErrorCode);

            await using var r = new Running(store.ListFile, how switch { "folder" => p.Folder, "gui" => Path.Combine(p.Folder, "app", "Codex.exe"), _ => "" });
            await r.Start();
            await r.Uses("26.1218.14179.0");
            await r.Ask("一年有多少天？", "365");
            Assert.Single(r.Kept);
            Assert.All(r.Codex.Log.Where(l => l.StartsWith("from ")), l => Assert.StartsWith("from 26.1218.14179.0-", l));
            if (how != "update") return;

            store.Install("26.1225.1.0", Exe);
            await r.Ask("一天有多少小时？", "24");
            await r.Uses("26.1225.1.0");
            await r.Wait(() => r.Kept is [var only] && only.StartsWith("26.1225.1.0-"), "删除旧副本");
        }
        finally { store.Dispose(); await UiHost.DeleteDir(dir); }
    }

    /// <summary>
    /// 这台电脑上真实的微软商店版 Codex。只启动 app-server，读取登录、额度和模型，不发送消息，不启动语音。没有安装时失败，所以不在平常的测试中运行。
    /// </summary>
    [Theory]
    [Trait("Kind", "Real")]
    [InlineData("nothing")]
    [InlineData("folder")]
    [InlineData("gui")]
    [InlineData("update")]
    public async Task TheRealStoreVersionStarts(string how)
    {
        var p = ProgramPlaces.Current.Store!("OpenAI.Codex")?.FirstOrDefault();
        Assert.True(p is not null, "这台电脑没有安装微软商店版 Codex");
        await using var r = new Running("real", how switch { "folder" => p.Folder, "gui" => Path.Combine(p.Folder, "app", "Codex.exe"), _ => "" }, real: true);
        if (how == "update") // 不能让商店真的更新：放一个旧版本的副本，看它有没有被换掉
        {
            var old = Directory.CreateDirectory(Path.Combine(r.Copies, "26.1.0.0-000000000000")).FullName;
            File.WriteAllText(Path.Combine(old, "codex.exe"), "旧的");
        }
        await r.Start();
        await r.Uses(p.Version.ToString());
        if (how == "update") await r.Wait(() => r.Kept is [var only] && only.StartsWith(p.Version + "-"), "删除旧副本");
        Assert.Contains("codex-code-mode-host.exe", Directory.GetFiles(Path.Combine(r.Copies, r.Kept.Single())).Select(Path.GetFileName));
    }
}
