using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Win32;
using OmniPilot.App.Testing;
using OmniPilot.Assist;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Engine;
using OmniPilot.Mocks;
using OmniPilot.UI;

namespace OmniPilot.App.Tests;

/// <summary>从试用版的 OmniPilot.exe 用替身做测试的入口。</summary>
public class StandInConfigTests
{
    private static string Config(string json)
    {
        var f = Path.Combine(UiHost.NewDir(), "standins.json");
        File.WriteAllText(f, json);
        return f;
    }

    [Fact]
    public void OnlyWorksWithAnExplicitDataFolder()
    {
        var f = Config("{}");
        Assert.Equal((null, "", false), StandIns.Read(["--no-listen"]));
        Assert.Equal((null, "", true), StandIns.Read(["--stand-ins", f]));
        Assert.Equal((null, "", true), StandIns.Read(["--data", "--stand-ins", f]));
        var (config, problem, ignored) = StandIns.Read(["--data", "D:/示例/data", "--stand-ins", f]);
        Assert.NotNull(config);
        Assert.Equal(("", false), (problem, ignored));
    }

    [Theory]
    [InlineData("http://127.0.0.1:5005", true)] [InlineData("http://localhost:5005/", true)] [InlineData("https://localhost/mock", true)]
    [InlineData("https://api.openai.com", false)] [InlineData("http://127.0.0.1.example.com", false)] [InlineData("http://localhost.example.com:80", false)]
    [InlineData("http://127.0.0.1@example.com", false)] [InlineData("http://localhost:80@example.com/", false)] [InlineData("http://192.168.1.2:5005", false)]
    [InlineData("http://0.0.0.0:5005", false)] [InlineData("file://localhost/c", false)] [InlineData("localhost:5005", false)] [InlineData("", false)]
    public void ApiAddressMustBeThisComputer(string address, bool allowed)
    {
        Assert.Equal(allowed, StandIns.IsLocal(address));
        var (config, problem, _) = StandIns.Read(["--data", "x", "--stand-ins", Config(JsonSerializer.Serialize(new { api = address }))]);
        Assert.Equal(allowed, config is not null);
        Assert.Equal(allowed, problem.Length == 0);
    }

    [Theory]
    [InlineData("{\"opne\":\"record\"}")] [InlineData("{\"open\":\"yes\"}")] [InlineData("{\"speech\":{\"result\":\"loud\"}}")] [InlineData("{\"voice\":{\"wav\":\"Z:/没有.wav\"}}")] [InlineData("不是 JSON")] [InlineData("null")]
    [InlineData("{\"codex\":{\"missing\":true,\"path\":\"D:/示例/codex.exe\"}}")] [InlineData("{\"codex\":{\"store\":\"real\"}}")] [InlineData("{\"claude\":{\"missing\":true,\"store\":\"real\"}}")]
    public void MistakesAreRefused(string json)
    {
        var (config, problem, _) = StandIns.Read(["--data", "x", "--stand-ins", Config(json)]);
        Assert.Null(config);
        Assert.NotEmpty(problem);
    }

    /// <summary>模拟程序的脚本可以写控件的名称，运行时换成编号。</summary>
    [Fact]
    public void ScriptsCanNameTheElements()
    {
        var refs = new MockRefs();
        var result = JsonSerializer.Serialize(new { ok = true, data = new { observation = 41, untrusted_data = "[3] Text “标题” @1,2,3,4\n[7] Button “点击我” @1,2,3,4\n[8] Button “点击我们” @1,2,3,4" } });
        refs.SeeAll(JsonSerializer.Serialize(new { input = new object[] { new { output = "{}" }, new { output = result } } }));
        refs.See("{\"ok\":true,\"data\":{\"observation\":99}}"); // 没有列出控件的结果不算
        var wrong = new List<string>();
        var args = refs.Fill(Step.Call("act", new { observation = "{obs}", actions = new object[] { new { node = "{node:Button “点击我”}", text = "{普通文字}" }, new { node = "{node:Edit “没有”}" } } }), wrong.Add).Args!.Value;
        Assert.Equal(41, args.GetProperty("observation").GetInt32());
        Assert.Equal((7, "{普通文字}", -1), (args.GetProperty("actions")[0].GetProperty("node").GetInt32(), args.GetProperty("actions")[0].GetProperty("text").GetString(), args.GetProperty("actions")[1].GetProperty("node").GetInt32()));
        Assert.Single(wrong);
    }

    /// <summary>只写记录时，能不能操作由模拟的锁屏决定；测试时这台电脑真的锁屏或远程断开，也不影响结果。</summary>
    [Theory]
    [InlineData(SessionSwitchReason.SessionLock, SessionSwitchReason.SessionUnlock)]
    [InlineData(SessionSwitchReason.RemoteDisconnect, SessionSwitchReason.RemoteConnect)]
    public void RecordedDeskFollowsTheSimulatedSession(SessionSwitchReason away, SessionSwitchReason back)
    {
        var sessions = new SessionFeed();
        var desk = new RecordedDesk(sessions);
        Assert.True(desk.Available);
        Assert.Empty(desk.All()); // 不读取真实的窗口
        sessions.Raise(away);
        Assert.False(desk.Available);
        sessions.Raise(back);
        Assert.True(desk.Available);
    }

    [Fact]
    public void MissingFileIsRefused() => Assert.NotEmpty(StandIns.Read(["--data", "x", "--stand-ins", "Z:/没有.json"]).Problem);
}

[Trait("Kind", "Ui")]
public class StandInProcessTests
{
    private static string Exe => Environment.GetEnvironmentVariable("OMNIPILOT_APP_EXE") is { Length: > 0 } published ? Path.GetFullPath(published) : Path.Combine(AppContext.BaseDirectory, "OmniPilot.exe");

    private sealed class Running : IAsyncDisposable
    {
        public readonly string Dir = UiHost.NewDir();
        public readonly MockProgram Codex, Claude;
        public Process? Process;
        public string Data => Path.Combine(Dir, "data");
        private string Records => Path.Combine(Data, "standins.jsonl");

        /// <param name="installed">false：这台电脑上没有 Codex 和 Claude Code。</param>
        public Running(MockScript? script = null, string voice = "codex", object? extra = null, string api = "", bool installed = true)
        {
            (Codex, Claude) = (new(Dir, "codex", script), new(Dir, "claude"));
            using (var c = new CoreServices(new CoreOptions { DataDir = Data, ShowOverlay = false, InstallHooks = false }))
            {
                UiHost.Seed(c.Settings);
                c.Settings.Set(AssistKeys.VoiceSource, voice);
            }
            var config = new Dictionary<string, object?>
            {
                ["codex"] = installed ? new { path = MockProgram.Exe, env = Codex.Env } : new { missing = true, env = Codex.Env },
                ["claude"] = installed ? new { path = MockProgram.Exe, env = Claude.Env } : new { missing = true, env = Claude.Env },
                ["open"] = "record", ["voice"] = extra ?? new { }, ["speech"] = new { ms_per_char = 30 },
            };
            if (api.Length > 0) config["api"] = api;
            File.WriteAllText(Path.Combine(Dir, "standins.json"), JsonSerializer.Serialize(config));
        }

        public Process Launch(params string[] args)
        {
            var si = new ProcessStartInfo(Exe) { UseShellExecute = false };
            foreach (var a in args) si.ArgumentList.Add(a);
            si.Environment["OMNIPILOT_DATA"] = null;
            return Process.Start(si)!;
        }

        public async Task Start()
        {
            Process = Launch("--data", Data, "--stand-ins", Path.Combine(Dir, "standins.json"));
            await Until.True(() => Has("ready") || Process.HasExited, "启动", 30000);
            Assert.False(Process.HasExited);
        }

        public List<JsonElement> All(string kind = "")
        {
            if (!File.Exists(Records)) return [];
            using var f = new FileStream(Records, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var all = new StreamReader(f).ReadToEnd();
            return [.. all[..(all.LastIndexOf('\n') + 1)].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).Where(e => kind.Length == 0 || e.GetProperty("kind").GetString() == kind)];
        }
        public bool Has(string kind) => All(kind).Count > 0;
        public string Trace => string.Join("\n", All().Select(e => e.GetRawText()));
        public void Do(object command) => File.AppendAllText(Path.Combine(Data, "standins.commands.jsonl"), JsonSerializer.Serialize(command) + "\n");
        /// <summary>等到这种记录有 n 条，返回最后一条。</summary>
        public async Task<JsonElement> Wait(string kind, int n = 1, int ms = 15000)
        {
            for (var sw = Stopwatch.StartNew(); All(kind).Count < n; await Task.Delay(50)) Assert.True(sw.ElapsedMilliseconds < ms, $"没有等到 {kind} 第 {n} 条：\n{Trace}");
            return All(kind)[n - 1];
        }

        public async ValueTask DisposeAsync()
        {
            if (Process is { HasExited: false }) { Process.Kill(); await Process.WaitForExitAsync(); }
            Process?.Dispose();
            await UiHost.DeleteDir(Dir);
        }
    }

    /// <summary>说话、浏览器、音量、关机确认和朗读都只留下记录；锁屏后不再听，解锁后恢复。</summary>
    [Fact]
    public async Task VoiceBrowserPowerAndLockAreRecordedOnly()
    {
        await using var r = new Running(new MockScript { Turns = [[Step.Say("一年有 365 天。")]] });
        await r.Start();
        await r.Wait("microphone");

        r.Do(new { @do = "hear", text = "音量调到 30" });
        Assert.Equal(30, (await r.Wait("volume")).GetProperty("level").GetInt32());
        Assert.True((await r.Wait("upload")).GetProperty("on").GetBoolean());

        r.Do(new { @do = "hear", text = "关机" });
        await Task.Delay(6000); // 危险的话要停顿 3.6 秒才算说完，然后出现确认卡
        Assert.False(r.Has("shutdown")); // 没有确认前不执行
        r.Do(new { @do = "hear", text = "确认" });
        await r.Wait("shutdown");

        int spoken = r.All("session_speech_start").Count + r.All("speech_start").Count;
        r.Do(new { @do = "hear", text = "一年有多少天？" });
        for (var sw = Stopwatch.StartNew(); !r.All().Any(e => e.GetProperty("kind").GetString()!.EndsWith("speech_start") && e.GetProperty("text").GetString()!.Contains("365")); await Task.Delay(50))
            Assert.True(sw.ElapsedMilliseconds < 15000, $"没有说出答案（之前 {spoken} 条）：\n{r.Trace}");

        // 替身不打开窗口，软件会等 12 秒再报告没有看到；放在最后，这时锁屏正好停止它
        r.Do(new { @do = "hear", text = "打开 example.com" });
        Assert.StartsWith("https://example.com", (await r.Wait("url")).GetProperty("url").GetString());

        r.Do(new { @do = "lock" });
        for (var sw = Stopwatch.StartNew(); r.All("upload")[^1].GetProperty("on").GetBoolean(); await Task.Delay(20)) Assert.True(sw.ElapsedMilliseconds < 5000, r.Trace);
        var locked = r.All("command").Last(e => e.GetProperty("line").GetString()!.Contains("lock")).GetProperty("ms").GetInt64();
        Assert.InRange(r.All("upload")[^1].GetProperty("ms").GetInt64() - locked, 0, 1000);
        r.Do(new { @do = "hear", text = "音量调到 60" });
        await r.Wait("not_heard");
        int on = r.All("microphone").Count;
        r.Do(new { @do = "unlock" });
        await r.Wait("microphone", on + 1);
        r.Do(new { @do = "hear", text = "音量调到 70" });
        await Until.True(() => r.All("volume").Any(e => e.TryGetProperty("level", out var l) && l.GetInt32() == 70), "解锁后仍能听到");
        Assert.DoesNotContain(r.All("volume"), e => e.TryGetProperty("level", out var l) && l.GetInt32() == 60); // 锁屏时说的没有执行
        Assert.Single(r.All("shutdown"));
        Assert.False(r.Has("command_error"));
    }

    /// <summary>1.1.1 第 1 条，完整程序：定稿和转交迟到时，一句话只打开一次；真的再说一遍仍然执行。</summary>
    [Fact]
    public async Task LateTextOpensOnlyOnce()
    {
        await using var r = new Running(new MockScript());
        await r.Start();
        await r.Wait("microphone");
        int finals = 0, opened = 0;
        async Task Hear(string text, int final, int handoff, string words)
        {
            r.Do(new { @do = "hear", text, final_delay = final, delegate_delay = handoff, delegate_text = words });
            await r.Wait("heard_final", ++finals);
            await r.Wait("heard_delegate", finals);
            await r.Wait("app", ++opened);
            await Task.Delay(1500);
            Assert.True(r.All("app").Count == opened, $"“{text}”打开了 {r.All("app").Count - opened + 1} 次：\n{r.Trace}");
        }
        await Hear("打开记事本", 500, 5000, "Open Notepad");
        await Hear("打开计算器", 2000, 1000, "启动 Windows 计算器应用");
        await Hear("打开我的电脑", 5000, 2000, "在文件资源管理器中打开“此电脑”");
        await Hear("打开我的电脑", 1000, 500, "在文件资源管理器中打开“此电脑”");
        Assert.False(r.Has("command_error"), r.Trace);
    }

    /// <summary>订阅语音被拒绝时，不选择就没有 API 请求。</summary>
    [Fact]
    public async Task RefusedVoiceSendsNothingToTheApi()
    {
        using var api = new MockApi();
        await using var r = new Running(extra: new { refuse = "模拟的原因" }, api: new Uri(api.Base("openai"), "/").ToString());
        await r.Start();
        await r.Wait("microphone");
        r.Do(new { @do = "hear", text = "打开记事本" });
        await r.Wait("not_heard");
        await Task.Delay(1000);
        Assert.Empty(api.Requests);
        Assert.False(r.Has("app"));
    }

    /// <summary>完整程序：断网时改用本机识别，命令照常执行；网络恢复、过一段时间后改回语音服务。</summary>
    [Fact]
    public async Task OfflineVoiceComesBackByItself()
    {
        await using var r = new Running(extra: new { local = true, refuse = "网络不通", offline = true });
        await r.Start();
        await r.Wait("microphone");
        r.Do(new { @do = "hear", text = "音量调到三十五" });
        await Until.True(() => r.All("local_voice").Any(e => e.GetProperty("on").GetBoolean()), "改用本机识别", 20000);
        r.Do(new { @do = "hear", text = "音量调到四十" });
        await Until.True(() => r.All("volume").Any(e => e.TryGetProperty("level", out var l) && l.GetInt32() == 40), "本机识别执行", 20000);
        r.Do(new { @do = "refuse", text = "" });
        r.Do(new { @do = "time", value = 400 });
        await Until.True(() => !r.All("local_voice")[^1].GetProperty("on").GetBoolean(), "改回语音服务", 20000);
        r.Do(new { @do = "hear", text = "音量调到二十" });
        await Until.True(() => r.All("volume").Any(e => e.TryGetProperty("level", out var l) && l.GetInt32() == 20), "语音服务执行", 20000);
        Assert.True(r.Has("session_live"), r.Trace);
        Assert.False(r.Has("command_error"), r.Trace);
    }

    /// <summary>1.1.0 第 4 条，完整程序：没有 Codex、Claude Code 和密钥，说出的基本操作照样执行，关机仍要确认；声音没有离开电脑，没有 API 请求。</summary>
    [Fact]
    public async Task SpeakingWorksWithoutCodexOrAnyModel()
    {
        using var api = new MockApi();
        await using var r = new Running(extra: new { local = true }, api: new Uri(api.Base("openai"), "/").ToString(), installed: false);
        await r.Start();
        await r.Wait("microphone");
        await r.Wait("local_voice");

        r.Do(new { @do = "hear", text = "音量调到三十五" });
        Assert.Equal(35, (await r.Wait("volume")).GetProperty("level").GetInt32());
        r.Do(new { @do = "hear", text = "明天下午三点在公司门口见" }); // 旁人的闲话
        r.Do(new { @do = "hear", text = "关机" });
        await Task.Delay(5000);
        Assert.False(r.Has("shutdown"), r.Trace);
        r.Do(new { @do = "hear", text = "确认" });
        await r.Wait("shutdown");
        Assert.DoesNotContain(r.All("upload"), e => e.GetProperty("on").GetBoolean());
        Assert.False(r.Has("session_start"), r.Trace);
        Assert.Empty(api.Requests);
        Assert.Equal(0, r.Codex.Count("start"));
        Assert.Equal(0, r.Claude.Count("start"));
        Assert.False(r.Has("command_error"));
    }

    /// <summary>
    /// 和测试步骤的用法相同，全部从外部进行：OmniPilot.exe 使用替身，另一个 OmniPilot.exe 是测试窗口，模拟 Codex 按脚本先看窗口再操作。
    /// 说一句话，按钮正好点一次，文字输入正确；“删除”没有确认时不执行。
    /// </summary>
    [Fact]
    [Trait("Kind", "Desktop")]
    public async Task ScriptedCodexOperatesTheTestWindow()
    {
        var title = "替身测试 " + Guid.NewGuid().ToString("N")[..4];
        var observe = Step.Call("observe", new { window = title });
        await using var r = new Running(new MockScript
        {
            Turns =
            [
                // 说的话判断不了是不是命令时，模型要先确认
                [Step.Call("confirm_command", new { is_command = true }), observe, Step.EndBatch,
                    Step.Call("act", new { observation = "{obs}", actions = new object[] { new { type = "click", node = "{node:Button “点击我”}" }, new { type = "type", node = "{node:Edit “搜索”}", text = "天气" } } }), Step.EndBatch,
                    Step.Call("finish", new { success = true, summary = "点好了", checks = new[] { new { kind = "text_present", value = "点击次数：1", window = title } } })],
                [Step.Call("confirm_command", new { is_command = true }), observe, Step.EndBatch, Step.Call("act", new { observation = "{obs}", actions = new[] { new { type = "click", node = "{node:Button “删除”}" } } }), Step.EndBatch],
            ],
        });
        using (var c = new CoreServices(new CoreOptions { DataDir = r.Data, ShowOverlay = false, InstallHooks = false })) c.Permission = PermissionMode.Auto;
        await r.Start();
        await r.Wait("microphone");
        var log = Path.Combine(r.Dir, "window.log");
        string Lines() { if (!File.Exists(log)) return ""; using var f = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return new StreamReader(f).ReadToEnd(); }
        using var w = r.Launch("--test-window", "--title", title, "--log", log);
        try
        {
            await Until.True(() => Lines().Contains("ready"), "测试窗口", 15000);
            r.Do(new { @do = "hear", text = $"在{title}里点击“点击我”，再在搜索框输入天气" });
            await Until.True(() => r.Codex.Log.Any(l => l.StartsWith("result finish")), "做完：\n" + r.Trace, 30000);
            Assert.True(Lines().Contains("click:1"), string.Join("\n", r.Codex.Log) + "\n" + r.Trace);
            Assert.DoesNotContain("click:2", Lines());
            Assert.Contains("\"ok\":true", r.Codex.Log.First(l => l.StartsWith("result finish")));
            Assert.Equal(0, r.Codex.Count("invalid"));

            await Task.Delay(1500);
            r.Do(new { @do = "hear", text = $"点击{title}里的删除" });
            await Until.True(() => r.Codex.Count("call act") == 2, "请求删除：\n" + r.Trace, 30000);
            await Task.Delay(2500);
            r.Do(new { @do = "hear", text = "不要" });
            await Until.True(() => r.Codex.Count("result act") == 2, "拒绝：\n" + r.Trace, 30000);
            Assert.DoesNotContain("action:", Lines());
        }
        finally { if (!w.HasExited) { w.Kill(); await w.WaitForExitAsync(); } }
    }

    /// <summary>WAV 文件代替麦克风：真实的语音页面从文件中听到声音，才开始连接。</summary>
    [Fact]
    [Trait("Kind", "Page")]
    public async Task WavFileIsHeardInsteadOfTheMicrophone()
    {
        var wav = Path.Combine(UiHost.NewDir(), "voice.wav");
        WriteVoice(wav);
        await using var r = new Running(extra: new { wav });
        await r.Start();
        await r.Wait("microphone", ms: 30000);
        Assert.True(r.All("microphone")[0].GetProperty("on").GetBoolean(), r.Trace);
        await r.Wait("sound", ms: 20000);
        await r.Wait("session_live");
        Assert.True(r.All("upload")[0].GetProperty("ms").GetInt64() >= r.All("sound")[0].GetProperty("ms").GetInt64() - 100, r.Trace); // 没有人说话前不上传
        r.Do(new { @do = "hear", text = "音量调到 40" });
        Assert.Equal(40, (await r.Wait("volume")).GetProperty("level").GetInt32());
    }

    /// <summary>3 秒安静，2 秒类似说话的声音。</summary>
    private static void WriteVoice(string file)
    {
        const int rate = 48000, n = rate * 5;
        using var w = new BinaryWriter(File.Create(file));
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
        double phase = 0;
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / rate, v = 0;
            if (t >= 3)
            {
                phase += (140 + 40 * Math.Sin(t * 5)) / rate; // 音高一直变化，不会被当成噪声去掉
                for (int h = 1; h <= 12; h++) v += Math.Sin(2 * Math.PI * h * phase) / h;
                v *= 0.22 * (0.65 + 0.35 * Math.Sin(t * 23));
            }
            w.Write((short)(Math.Clamp(v, -1, 1) * 32000));
        }
    }

    /// <summary>没有写 --data 时忽略替身。用环境变量指定测试用的文件夹，不碰真实的数据。</summary>
    [Fact]
    public async Task IgnoredWithoutAnExplicitDataFolder()
    {
        await using var r = new Running(voice: "text");
        using (var c = new CoreServices(new CoreOptions { DataDir = r.Data, ShowOverlay = false, InstallHooks = false }))
        {
            c.Settings.Set(EngineKeys.CodexPath, MockProgram.Exe);
            c.Settings.Set(EngineKeys.ClaudePath, MockProgram.Exe);
        }
        var si = new ProcessStartInfo(Exe) { UseShellExecute = false, ArgumentList = { "--no-listen", "--stand-ins", Path.Combine(r.Dir, "standins.json") } };
        foreach (var (k, v) in r.Codex.Env) si.Environment[k] = v;
        si.Environment["OMNIPILOT_DATA"] = r.Data;
        r.Process = Process.Start(si)!;
        await Until.True(() => r.Codex.Count("start") > 0 || r.Process.HasExited, "启动", 30000);
        Assert.False(r.Process.HasExited);
        Assert.False(r.Has("ready"));
        var log = Directory.EnumerateFiles(r.Data, "*.log", SearchOption.AllDirectories).Select(f => { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return new StreamReader(s).ReadToEnd(); });
        Assert.Contains(log, l => l.Contains("忽略 --stand-ins"));
    }

    /// <summary>模拟 API 单独运行：测试步骤用它代替四家 API。</summary>
    [Fact]
    public async Task MockApiRunsOnItsOwn()
    {
        var mock = new MockProgram(UiHost.NewDir(), "api", new() { Turns = [[Step.Say("第一次")], [Step.Say("第二次")]] });
        int port;
        using (var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)) { l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; }
        var si = new ProcessStartInfo(MockProgram.Exe) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, ArgumentList = { "api", port.ToString() } };
        foreach (var (k, v) in mock.Env) si.Environment[k] = v;
        using var p = Process.Start(si)!;
        try
        {
            Assert.Equal("ready", await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            using var http = new HttpClient { DefaultRequestHeaders = { { "x-api-key", "fake-key-for-test" } } };
            async Task<string> Ask(string path) => await (await http.PostAsync($"http://127.0.0.1:{port}/{path}", new StringContent("{}"))).Content.ReadAsStringAsync();
            Assert.Contains("第一次", System.Text.RegularExpressions.Regex.Unescape(await Ask("claude/v1/messages")));
            Assert.Contains("sdp", await Ask("openai/v1/live/sessions")); // 不占用回答
            Assert.Contains("第二次", System.Text.RegularExpressions.Regex.Unescape(await Ask("claude/v1/messages")));
            Assert.Equal(2, mock.Count("request claude fake-key-for-test"));
            Assert.Equal(1, mock.Count("request openai-voice"));
            p.StandardInput.Close();
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { if (!p.HasExited) p.Kill(); }
    }

    [Fact]
    public async Task ForeignApiAddressDoesNotStart()
    {
        await using var r = new Running(api: "https://api.example.com");
        r.Process = r.Launch("--data", r.Data, "--stand-ins", Path.Combine(r.Dir, "standins.json"));
        await r.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(3, r.Process.ExitCode);
        Assert.Contains("127.0.0.1", File.ReadAllText(Path.Combine(r.Data, "standins.error.txt")));
        Assert.Equal(0, r.Codex.Count("start"));
    }

    /// <summary>测试窗口在单独的进程中运行：软件已经运行时也能打开，不会让软件显示主界面，各页都在。</summary>
    [Theory]
    [Trait("Kind", "Desktop")]
    [InlineData("main")] [InlineData("targets")] [InlineData("pay")] [InlineData("article")]
    public async Task TestWindowOpensBesideTheRunningApp(string page)
    {
        await using var r = new Running(voice: "text");
        await r.Start();
        var log = Path.Combine(r.Dir, "window.log");
        using var w = r.Launch("--test-window", "--title", "入口测试 " + page, "--page", page, "--log", log);
        try
        {
            await Until.True(() => WindowService.TopLevel().Any(t => t.Pid == w.Id && t.Title == "入口测试 " + page), "测试窗口", 15000);
            var found = WindowService.TopLevel().First(t => t.Pid == w.Id && t.Title == "入口测试 " + page);
            Assert.False(found.IsOwn);
            Assert.NotEqual(r.Process!.Id, found.Pid);
            Assert.DoesNotContain(WindowService.TopLevel(), t => t.Pid == r.Process.Id && t.Title == "OmniPilot" && t.Bounds.Width > 400);
            Assert.False(r.Process.HasExited);
        }
        finally { if (!w.HasExited) { w.Kill(); await w.WaitForExitAsync(); } }
    }
}
