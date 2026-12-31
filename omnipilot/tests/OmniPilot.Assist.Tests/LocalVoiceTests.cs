using System.Collections.Concurrent;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Windows.Threading;
using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;
using Xunit.Abstractions;

namespace OmniPilot.Assist.Tests;

/// <summary>1.1.0：没有语音服务时，由这台电脑识别。</summary>
public class LocalVoiceTests
{
    private static readonly string[] Chatter =
    [
        "他昨天打开记事本就去吃饭了", "我不想打开计算器", "你明天几点到", "这部电影真好看", "嗯", "好的好的", "昨天老板把文件删除了", "先别关机", "不用打开浏览器了", "我妈说晚上吃饺子",
        "哈哈哈", "刚才那个会开了两个小时", "谢谢", "周末去爬山吧", "他说重启就好了", "把门关上", "声音太吵了", "这个菜有点咸", "关上窗户", "打印机没有纸了",
    ];

    /// <summary>一台没有安装 Codex 和 Claude Code 的电脑，已经检查过一次。</summary>
    private static async Task<(VoiceBench V, FakeRecognizer Ear)> Bare(Setup? setup = null, bool available = true)
    {
        var ear = new FakeRecognizer { Available = available };
        var v = new VoiceBench((setup ?? new()) with { Bare = true }, local: ear);
        Assert.Equal(FailKind.NotFound, (await v.B.Engine.Router.CheckAsync(SourceIds.Codex, default)).Problem);
        return (v, ear);
    }

    private static Task Standby(VoiceBench v) => Until.True(() => v.Voice.State == VoiceState.Standby, "待命");

    /// <summary>没有 Codex 时，监听照常启动，基本操作直接执行，声音不离开电脑；闲聊不引起任何操作。</summary>
    [Fact]
    public async Task BasicCommandsWorkWithoutCodex()
    {
        var (v, _) = await Bare();
        await using var __ = v;
        v.Voice.Start();
        await Standby(v);
        Assert.Equal((true, true, true, 0), (v.Voice.Basic, v.Page.LocalOn, v.Page.Open, v.Page.Connects));
        Assert.False(v.Page.Standing); // 短的指令也要听到
        Assert.Equal(LocalVoice.Ready, v.B.Seen.Local);
        Assert.Equal(new SensingState(false, null, true, false), v.B.Core.Sensing.State);

        foreach (var s in Chatter) await v.HearLocal(s);
        await Task.Delay(100);
        Assert.Empty(v.B.Tasks);
        Assert.Empty(v.Voice.Lines);
        Assert.Empty(v.Speaker.Said);
        Assert.Empty(v.B.Launcher.Opened);

        foreach (var s in new[] { "打开记事本", "帮我打开计算器", "音量调到三十五", "搜索明天的天气" }) await v.HearLocal(s);
        await Until.True(() => v.B.Launcher.Opened.Count == 3 && v.B.Volume.Level == 35, "执行");
        Assert.Equal(["app:计算器", "app:记事本"], v.B.Launcher.Opened.Where(x => x.StartsWith("app:")).Order(StringComparer.Ordinal));

        // 说话时浮标显示正在听，全程没有上传，也没有连接语音服务
        await v.Speech(true);
        Assert.Equal(LocalVoice.Hearing, v.B.Seen.Local);
        Assert.False(v.B.Core.Sensing.State.Uploading);
        await v.Speech(false);
        Assert.Equal((0, 0), (v.Page.Connects, v.Links.Count));
        Assert.Empty(v.B.Api.Requests);
    }

    /// <summary>需要模型的命令说明原因，不会没有反应；只说明一次为什么改由这台电脑识别。</summary>
    [Fact]
    public async Task SaysWhyWhenAModelIsNeeded()
    {
        var (v, _) = await Bare();
        await using var __ = v;
        v.Voice.Start();
        await Standby(v);
        await v.HearLocal("帮我把这段文字翻译成英文");
        await Until.True(() => v.Speaker.Said.Count == 1, "说明原因");
        var t = Assert.Single(v.B.Tasks);
        Assert.Equal(TaskState.Unfinished, t.Status);
        Assert.Null(v.B.Engine.Tasks.Foreground); // 没有留下暂停的任务，下一句照常执行
        await v.HearLocal("音量调到二十");
        await Until.True(() => v.B.Volume.Level == 20, "下一句");

        Assert.True(Assert.Single(v.Problems).Basic);
        Assert.Contains("Codex", v.Voice.Limited!.Message);
        v.B.Core.Settings.Set(AssistKeys.Listen, false);
        v.B.Core.Settings.Set(AssistKeys.Listen, true);
        await Standby(v);
        Assert.Single(v.Problems);
    }

    /// <summary>检查完成之前就开始监听：检查出没有 Codex 后自动改用；装好并登录后自动改回，不用重新启动。</summary>
    [Fact]
    public async Task FollowsCodex()
    {
        await using var v = new VoiceBench(new() { Codex = new() { Login = "none" } }, local: new());
        v.Voice.Start();
        await Standby(v);
        Assert.False(v.Voice.Basic);
        Assert.False((await v.B.Engine.Router.CheckAsync(SourceIds.Codex, default)).Ready);
        await v.Voice.Settled();
        Assert.Equal((VoiceState.Standby, true, true), (v.Voice.State, v.Voice.Basic, v.Page.LocalOn));

        v.B.Codex.Set(new());
        Assert.True((await v.B.Engine.Router.CheckAsync(SourceIds.Codex, default, true)).Ready);
        await v.Voice.Settled();
        Assert.Equal((VoiceState.Standby, false, false, false), (v.Voice.State, v.Voice.Basic, v.Page.LocalOn, v.Page.Open));
        Assert.Equal(LocalVoice.None, v.B.Seen.Local);
        Assert.Null(v.Voice.Limited);
        await v.SayTask("音量调到 30%");
        Assert.Equal(1, v.Page.Connects);
    }

    /// <summary>AT8-03：连接被拒绝时说明原因，不使用 API；用户已经打开的对话由这台电脑接着听。</summary>
    [Fact]
    public async Task ARefusedConversationContinuesLocally()
    {
        await using var v = new VoiceBench(new() { Keys = ["openai"] }, local: new()) { Refuse = "Codex 没有接受语音连接：测试" };
        v.B.Core.Settings.Set(AssistKeys.Listen, false);
        v.Voice.StartConversation();
        await Until.True(() => v.Voice is { State: VoiceState.Live, Basic: true }, "本机识别");
        Assert.Equal((VoiceController.LocalSource, false), (v.Voice.Source, v.Voice.Uploading));
        Assert.True(v.Voice.Limited is { CanChoose: true, Message: "Codex 没有接受语音连接：测试" });
        await v.HearLocal("打开计算器");
        await Until.True(() => v.B.Launcher.Opened.Contains("app:计算器"), "打开");
        Assert.Contains(v.Voice.Lines, l => l is { Who: "you", Text: "打开计算器" });
        await v.Advance(32);
        Assert.Equal((VoiceState.Off, false), (v.Voice.State, v.Page.Mic)); // 30 秒没人说话就结束
        Assert.Equal(["codex"], v.Links.Select(l => l.Source));

        // 用户选择后才使用 API
        v.Voice.UseApi();
        await Until.True(() => v.Voice is { State: VoiceState.Live, Basic: false }, "API 语音");
        Assert.Equal("api", v.Link.Source);
        Assert.Null(v.Voice.Limited);
        Assert.False(v.Page.LocalOn);
    }

    /// <summary>选择“只用文字”后，麦克风保持关闭，不能改由本机识别。</summary>
    [Fact]
    public async Task TextOnlyKeepsTheMicrophoneOff()
    {
        var (v, _) = await Bare();
        await using var __ = v;
        v.Voice.Start();
        await Standby(v);
        v.Voice.UseTextOnly();
        await v.Voice.Settled();
        Assert.Equal((VoiceState.Off, false, false), (v.Voice.State, v.Voice.Basic, v.Page.Mic));
        v.Voice.StartConversation();
        await v.Voice.Settled();
        Assert.Equal((VoiceState.Blocked, false), (v.Voice.State, v.Page.Mic));
    }

    /// <summary>这台电脑没有安装语音识别：说明两个原因和怎样安装；装好后再试就能用。</summary>
    [Fact]
    public async Task ExplainsHowToInstallRecognition()
    {
        var (v, ear) = await Bare(available: false);
        await using var __ = v;
        v.Refuse = "没有找到 Codex";
        v.Voice.StartConversation();
        await Until.True(() => v.Voice.State == VoiceState.Blocked, "说明原因");
        Assert.Contains("没有找到 Codex", v.Voice.Problem!.Message);
        Assert.Contains("没有安装 Windows 语音识别", v.Voice.Problem.Message);
        ear.Available = true;
        v.Voice.Retry();
        await Until.True(() => v.Voice is { State: VoiceState.Live, Basic: true }, "再试一次");
        Assert.Null(v.Voice.Problem);
    }

    /// <summary>关机仍然要确认。听写的、把握不大的“确认”不算，清楚的“确认”有效；“取消”放宽。</summary>
    [Fact]
    public async Task ShutdownNeedsAClearConfirmation()
    {
        var confirm = new RealPrompt();
        var (v, ear) = await Bare(new() { Confirm = confirm });
        await using var __ = v;
        v.Voice.Start();
        await Standby(v);
        await v.HearLocal("关机");
        await Until.True(() => confirm.Waiting, "确认卡");
        Assert.Empty(v.B.Power.Calls);
        await v.Advance(10); // 测试的时间要晚于确认卡出现的真实时间
        ear.Results["含糊"] = new("确认", 0.65);
        ear.Results["听写"] = new("确认", 0.95, false);
        foreach (var s in new[] { "含糊", "听写" }) await v.HearLocal(s);
        Assert.Contains("确认", ear.Heard.Last().Words);
        Assert.Equal((true, 0), (confirm.Waiting, v.B.Power.Calls.Count));
        await v.HearLocal("确认");
        await Until.True(() => v.B.Power.Calls.Contains("shutdown"), "关机");

        await v.HearLocal("重启电脑");
        await Until.True(() => confirm.Waiting, "第二张确认卡");
        await v.Advance(10);
        ear.Results["不清楚的取消"] = new("取消", 0.5, false);
        await v.HearLocal("不清楚的取消");
        await Until.True(() => !confirm.Waiting, "取消");
        Assert.DoesNotContain("restart", v.B.Power.Calls);
    }

    /// <summary>按住说话：关闭监听时也能用，按住时才打开麦克风，中间停顿算同一句，说完就结束。</summary>
    [Fact]
    public async Task HoldToTalkWorks()
    {
        var (v, ear) = await Bare();
        await using var __ = v;
        v.B.Core.Settings.Set(AssistKeys.Listen, false);
        v.Voice.Press();
        await Until.True(() => v.Voice.State == VoiceState.Live, "按住");
        Assert.Equal((true, true, true), (v.Page.LocalOn, v.Page.Whole, v.Page.Open));
        Assert.Equal(LocalVoice.Hearing, v.B.Seen.Local);
        await v.Advance(2);
        v.Voice.Release();
        await v.Voice.Settled();
        Assert.False(v.Page.Open);
        v.Page.Raise(new("take") { Data = "打开计算器" });
        await Until.True(() => v.B.Launcher.Opened.Contains("app:计算器"), "打开");
        await Until.True(() => v.Voice.State == VoiceState.Off, "结束");
        Assert.False(v.Page.Mic);

        // 没有听懂时要说出来
        ear.Results["杂音"] = LocalText.Nothing;
        v.Voice.Press();
        await Until.True(() => v.Voice.State == VoiceState.Live, "再次按住");
        await v.Advance(1);
        v.Voice.Release();
        await v.Voice.Settled();
        v.Page.Raise(new("take") { Data = "杂音" });
        await Until.True(() => v.Speaker.Said.Count == 1, "说明");
        Assert.Contains("基本操作", v.Speaker.Said.Single());
    }

    /// <summary>只装了 Claude Code 时，说的话由这台电脑识别，由 Claude Code 回答；旁人的提问不处理。</summary>
    [Fact]
    public async Task ClaudeCodeAloneAnswersSpokenQuestions()
    {
        var (v, ear) = await Bare(new() { Claude = new() { Turns = [[Step.Say("可以叫季度回顾。")]] } });
        await using var __ = v;
        v.B.Core.Settings.Set(EngineKeys.Source, SourceIds.ClaudeCode);
        Assert.True((await v.B.Engine.Router.CheckAsync(SourceIds.ClaudeCode, default)).Ready);
        v.Voice.Start();
        await Standby(v);
        ear.Results["听写"] = new("给这个会议想一个标题", 0.3, false);
        await v.HearLocal("听写");
        await v.HearLocal("你明天几点到");
        await Task.Delay(200);
        Assert.Empty(v.B.Tasks);

        v.Voice.StartConversation();
        await Until.True(() => v.Voice.State == VoiceState.Live, "对话");
        await v.HearLocal("听写");
        await Until.True(() => v.Speaker.Said.Contains("可以叫季度回顾。"), "回答");
        Assert.Equal(SourceIds.ClaudeCode, Assert.Single(v.B.Tasks).Source);
        Assert.Empty(v.Links);
    }

    /// <summary>朗读时听到的自己的声音不当作要求；“停止”和别的指令照常有效。按住说话会先打断朗读，这时说的话有效。</summary>
    [Fact]
    public async Task ItsOwnVoiceIsIgnored()
    {
        var (v, ear) = await Bare();
        await using var __ = v;
        ear.Results["听写"] = new("把文件保存到桌面", 0.6, false);
        v.Speaker.Long = true;
        v.Voice.Start();
        await Standby(v);
        async Task Reading(int n)
        {
            v.Voice.StartConversation();
            await Until.True(() => v.Voice.State == VoiceState.Live, "对话");
            await v.HearLocal("今天天气怎么样"); // 没有模型，读出能做什么，里面有“打开记事本”
            await Until.True(() => v.Speaker.Said.Count == n && v.B.Floater.Speaking, "朗读");
            Assert.Contains("打开记事本", v.Speaker.Said.Last());
        }
        await Reading(1);
        await v.HearLocal("打开记事本");
        await v.HearLocal("听写");
        Assert.Empty(v.B.Tasks);
        await v.HearLocal("音量调到二十");
        await Until.True(() => v.B.Volume.Level == 20 && v.Speaker.Stopped == 1, "插话");
        v.Voice.EndConversation();
        await v.Advance(35);

        await Reading(2);
        await v.HearLocal("停止");
        await Until.True(() => v.Speaker.Stopped == 2, "停止朗读");
        v.Voice.EndConversation();
        await v.Advance(35);

        await Reading(3);
        v.Voice.EndConversation();
        await v.Voice.Settled();
        Assert.True(v.B.Floater.Speaking);
        v.Voice.Press();
        await Until.True(() => v.Speaker.Stopped == 3 && v.Voice.State == VoiceState.Live, "打断");
        await v.Advance(2);
        v.Voice.Release();
        await v.Voice.Settled();
        v.Page.Raise(new("take") { Data = "打开计算器" });
        await Until.True(() => v.B.Launcher.Opened.Contains("app:计算器"), "打断以后说的");
        await Standby(v); // 回到监听
        Assert.True(v.Page is { Open: true, LocalOn: true, Whole: false });
    }

    /// <summary>锁屏立即关闭麦克风，正在识别的话作废；解锁后回到监听。</summary>
    [Fact]
    public async Task LockingStopsListening()
    {
        var (v, _) = await Bare();
        await using var __ = v;
        v.Voice.Start();
        await Standby(v);
        v.B.Core.Stop.Stop(StopReason.SessionLocked);
        await v.Voice.Settled();
        Assert.Equal((VoiceState.Off, false, LocalVoice.None), (v.Voice.State, v.Page.Mic, v.B.Seen.Local));
        v.Page.Raise(new("take") { Data = "打开计算器" });
        await v.Voice.Settled();
        v.Voice.Unlocked();
        await Standby(v);
        Assert.Empty(v.B.Launcher.Opened);
        await v.HearLocal("打开记事本");
        await Until.True(() => v.B.Launcher.Opened.Contains("app:记事本"), "解锁后");
    }

    [Fact]
    public async Task SpokenTextCanBeUsedInsteadOfACommand()
    {
        var (v, ear) = await Bare();
        await using var __ = v;
        ear.Results["听写"] = new("今天天气很好", 0.2, false);
        var text = v.Voice.DictateAsync(default);
        await Until.True(() => v.Voice.State == VoiceState.Live, "开始");
        await v.HearLocal("听写");
        Assert.Equal("今天天气很好", await text.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(v.B.Tasks);
    }

    /// <summary>完整测试用的替身也能代替本机识别。</summary>
    [Fact]
    public async Task TheStandInCanActAsThisPc()
    {
        var records = new ConcurrentQueue<string>();
        await using var b = new Bench(new() { Bare = true });
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        var page = new VoiceStandIn((k, _) => records.Enqueue(k)) { LocalRecognizer = true };
        using var voice = new VoiceController(b.Engine, page, (s, _) => page.Create(s, b.Core.Text, null), new FakeSpeaker(), TimeProvider.System, page);
        voice.Start();
        await Until.True(() => voice.State == VoiceState.Standby, "待命");
        Assert.True(await page.HearAsync("打开记事本", true, true));
        await Until.True(() => b.Launcher.Opened.Contains("app:记事本"), "打开");
        Assert.DoesNotContain("upload", records);
        Assert.DoesNotContain("session_start", records);
    }

    /// <summary>AT8-03：真实的窗口。说明原因，继续可用，也能选其他方式；两种语言都没有截断。</summary>
    [Theory]
    [InlineData("light", "zh")]
    [InlineData("dark", "en")]
    public Task TheWindowExplainsAndOffersChoices(string theme, string language) => UiHost.Run(new() { Bare = true, Keys = ["openai"] }, async (b, a) =>
    {
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        a.Voice.StartConversation();
        await Until.True(() => a.Voice is { State: VoiceState.Live, Basic: true }, "本机识别");
        var w = a.Window<VoiceWindow>();
        async Task Look(string name)
        {
            w.Flush();
            await UiHost.Layout(w);
            UiHost.Shot(w, $"{name}-{language}-{theme}");
            UiHost.CheckReadable(w);
            if (language == "en") Assert.DoesNotContain(UiHost.Words(w), s => s.Any(c => c is >= '一' and <= '鿿'));
            foreach (var x in UiHost.All<System.Windows.Controls.Button>(w).Where(x => x.Content is string))
            {
                var need = new System.Windows.Controls.TextBlock { Text = (string)x.Content, FontSize = x.FontSize, FontFamily = x.FontFamily, FontWeight = x.FontWeight };
                need.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(need.DesiredSize.Width <= x.ActualWidth + 0.5, $"“{x.Content}”显示不全");
            }
        }
        await Look("voice-local");
        var t = b.Core.Text;
        Assert.Contains(t["assist.voice.local.basic"], UiHost.Words(w));
        Assert.Contains(t["assist.voice.local.ready"], UiHost.Words(w));
        Assert.Contains(t["assist.voice.local.live"], UiHost.Words(w));
        Assert.Contains(b.Notices.Shown, n => n.Title == t["assist.voice.local.title"]);
        Assert.Contains(t["assist.voice.local.idle"], UiHost.Words(w));

        UiHost.Click(w.BasicChoose);
        await Look("voice-local-choose");
        // 没有模型时不能说“文字任务不受影响”“继续使用订阅额度”
        Assert.Contains(t["assist.voice.local.text_basic"], UiHost.Words(w));
        Assert.Contains(t["assist.voice.local.text_note"], UiHost.Words(w));
        Assert.DoesNotContain(t["assist.voice.text_works"], UiHost.Words(w));
        Assert.DoesNotContain(t["assist.voice.choose_text_note"], UiHost.Words(w));
        Assert.Contains(UiHost.Words(w), s => s.Contains("$0.05"));
        UiHost.Click(w.Back);
        await Look("voice-local");
        Assert.Contains(t["assist.voice.local.basic"], UiHost.Words(w));
        Assert.Empty(b.Api.Requests);
    }, new() { Page = new FakePage(), Recognizer = new FakeRecognizer(), Hotkeys = false }, theme, language);
}

/// <summary>真实的 Windows 语音识别。声音由 Windows 朗读生成，不用麦克风和扬声器。需要装有中文识别和朗读。</summary>
[Trait("Kind", "Speech")]
public class RealRecognitionTests(ITestOutputHelper output)
{
    internal const string Female = "Microsoft Huihui Desktop", Male = "Microsoft Kangkang";

    /// <summary>16 位、单声道。前后各留 0.3 秒安静。</summary>
    internal static byte[] Say(string voice, string text, int rate = 48000)
    {
        using var tts = new SpeechSynthesizer();
        using var m = new MemoryStream();
        tts.SelectVoice(voice);
        tts.SetOutputToAudioStream(m, new(rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        tts.Speak(text);
        tts.SetOutputToNull();
        var quiet = new byte[rate * 3 / 10 * 2];
        return [.. quiet, .. m.ToArray(), .. quiet];
    }

    /// <summary>指令要听对，旁人的话一句也不能变成操作。</summary>
    [Theory]
    [InlineData(Female)]
    [InlineData(Male)]
    public async Task HearsCommandsAndIgnoresChatter(string voice)
    {
        await using var b = new Bench();
        using var ear = new WindowsRecognizer(b.Engine.Direct.Phrases, () => "zh");
        Assert.True(ear.Available, "这台电脑没有安装 Windows 语音识别");
        string[] commands = ["打开记事本", "打开计算器", "音量调到三十五", "音量调到百分之六十", "音量调到四十", "声音大一点", "向下滚动", "下一页", "复制", "粘贴", "静音", "关闭窗口", "最小化", "关机", "停止", "撤销", "帮我打开记事本"];
        string[] chatter =
        [
            "他昨天打开记事本就去吃饭了", "我不想打开计算器", "你明天几点到", "这部电影真好看", "嗯", "好的好的", "昨天老板把文件删除了", "先别关机", "不用打开浏览器了", "我妈说晚上吃饺子", "哈哈哈", "刚才那个会开了两个小时",
            "谢谢", "周末去爬山吧", "他说重启就好了", "把门关上", "声音太吵了", "这个菜有点咸", "地铁又晚点", "下周三交房租", "我们下一站下车", "关上窗户", "打印机没有纸了", "停车场在哪里", "确实是这样", "去小区门口等我",
        ];
        async Task<LocalText> Hear(string text) => await ear.HearAsync(Convert.ToBase64String(Say(voice, text)), ["停", "停止", "停下"], default);

        int right = 0, all = 0;
        foreach (var s in commands)
        {
            var r = await Hear(s);
            all++;
            if (Utterance.Plain(r.Text) == s) right++; else output.WriteLine($"没有听对：“{s}” → “{r.Text}” {r.Confidence:0.00}");
        }
        foreach (var s in chatter)
        {
            var r = await Hear(s);
            bool acts = r.Text.Length > 0 && (IntentRules.IsStop(r.Text) || b.Engine.Direct.Match(r.Text) is not null || IntentRules.Classify(r.Text, true) == Intent.Command);
            Assert.False(acts, $"“{s}”被当成“{r.Text}”");
        }
        output.WriteLine($"{voice}：指令听对 {right}/{all}，闲聊误操作 0/{chatter.Length}");
        Assert.True(right >= all * 0.9, $"指令只听对 {right}/{all}");
    }

    /// <summary>确认卡的回答只在等待回答时加入词表。</summary>
    [Fact]
    public async Task ExtraWordsCanChange()
    {
        using var ear = new WindowsRecognizer(_ => ["打开记事本"], () => "zh");
        var yes = Convert.ToBase64String(Say(Female, "确认"));
        var with = await ear.HearAsync(yes, ["确认", "取消"], default);
        Assert.Equal(("确认", true), (with.Text, with.Listed));
        Assert.True(with.Confidence >= 0.8);
        Assert.False((await ear.HearAsync(yes, [], default)).Listed);
        Assert.Equal("", (await ear.HearAsync(Convert.ToBase64String(new byte[96000]), ["确认"], default)).Text); // 安静
    }

    [Fact]
    public async Task EveryVolumeIsADirectCommand()
    {
        await using var b = new Bench();
        foreach (var english in new[] { false, true })
            Assert.All(WindowsRecognizer.Volumes(english), s => Assert.NotEmpty(b.Engine.Direct.Match(s)!.Steps));
    }

    /// <summary>降低采样率后，说话的声音不变，高于 8 kHz 的不会混进来。</summary>
    [Theory]
    [InlineData(1000, 0.95, 1.05)]
    [InlineData(12000, 0, 0.05)]
    public void DownsamplingKeepsSpeechOnly(int hz, double min, double max)
    {
        var x = new byte[96000];
        for (int i = 0; i < 48000; i++) BitConverter.TryWriteBytes(x.AsSpan(i * 2), (short)(10000 * Math.Sin(2 * Math.PI * hz * i / 48000)));
        var y = WindowsRecognizer.Downsample(x);
        Assert.Equal(32000, y.Length);
        double sum = 0;
        for (int i = 100; i < 15900; i++) sum += Math.Pow(BitConverter.ToInt16(y, i * 2), 2);
        Assert.InRange(Math.Sqrt(sum / 15800) / (10000 / Math.Sqrt(2)), min, max);
    }
}

/// <summary>真实的页面和真实的识别：声音文件代替麦克风，从“听到”一直到“执行”。</summary>
[Trait("Kind", "Page")]
public class LocalPageTests(ITestOutputHelper output)
{
    /// <summary>真实的识别，另外记下每一句的结果。</summary>
    private sealed class Noted(ILocalRecognizer inner, ConcurrentQueue<string> notes, string dir) : ILocalRecognizer
    {
        private int _n;
        public bool Available => inner.Available;
        public async Task<LocalText> HearAsync(string take, IReadOnlyList<string> words, CancellationToken ct)
        {
            var r = await inner.HearAsync(take, words, ct);
            var pcm = Convert.FromBase64String(take);
            WriteWav(Path.Combine(dir, $"take{++_n}.wav"), pcm);
            notes.Enqueue($"{pcm.Length / 96000.0:0.0} 秒 → “{r.Text}” {r.Confidence:0.00} {(r.Listed ? "词表" : "听写")}");
            return r;
        }
        public void Dispose() => inner.Dispose();
    }

    internal static void WriteWav(string file, byte[] pcm)
    {
        using var w = new BinaryWriter(File.Create(file));
        w.Write("RIFF"u8); w.Write(36 + pcm.Length); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(pcm.Length);
        w.Write(pcm);
    }

    /// <param name="voice">不同的声音，停顿和音量不同。</param>
    [Theory]
    [InlineData(RealRecognitionTests.Female)]
    [InlineData(RealRecognitionTests.Male)]
    public async Task SpokenCommandsAreCarriedOut(string voice)
    {
        Assert.NotNull(WebVoicePage.Runtime());
        var dir = Bench.NewDir();
        var wav = Path.Combine(dir, "voice.wav");
        var quiet = new byte[96000 * 3 / 2];
        string[] says = ["他昨天打开记事本就去吃饭了", "打开计算器", "音量调到三十五", "静音"];
        WriteWav(wav, [.. quiet, .. says.SelectMany(s => (byte[])[.. RealRecognitionTests.Say(voice, s), .. quiet])]);
        await using (var b = new Bench(new() { Bare = true }))
        {
            await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
            await UiHost.On(async (Dispatcher ui) =>
            {
                var page = new WebVoicePage(ui, Path.Combine(dir, "page"), $"--use-fake-device-for-media-stream --use-fake-ui-for-media-stream --use-file-for-fake-audio-capture=\"{wav}%noloop\"");
                var got = new ConcurrentQueue<PageEvent>();
                page.Received += got.Enqueue;
                var notes = new ConcurrentQueue<string>();
                var ear = new Noted(new WindowsRecognizer(b.Engine.Direct.Phrases, () => "zh"), notes, dir);
                using var control = new VoiceController(b.Engine, page, (_, _) => throw new InvalidOperationException("不能连接语音服务"), new FakeSpeaker(), TimeProvider.System, ear);
                control.Start();
                try { await Until.True(() => b.Volume.Muted, "最后一句", 25000); }
                finally { output.WriteLine(string.Join("\n", got.Where(e => e.Type != "level").Select(e => $"{e.Type} {e.On} {e.Error}").Concat(notes))); }
                await Task.Delay(500);
                Assert.Equal(["app:计算器"], b.Launcher.Opened);
                Assert.Equal(35, b.Volume.Level);
                Assert.Equal(says.Length, got.Count(e => e.Type == "take"));
                Assert.DoesNotContain(got, e => e.Type is "offer" or "link");
                // 一句话的声音先到，再报告说完
                var order = got.Where(e => e.Type is "take" || e.Type == "speech").Select(e => e.Type == "take" ? "take" : e.On ? "on" : "off").ToList();
                Assert.Equal(says.SelectMany(_ => new[] { "on", "take", "off" }), order);
            });
        }
        for (int i = 0; i < 20 && Directory.Exists(dir); i++) try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(150); }
    }

    /// <summary>按住说话：停顿不分开，松开后整段交出；没有打开时什么也不交出。</summary>
    [Fact]
    public async Task HoldingKeepsPausesInOneTake()
    {
        var dir = Bench.NewDir();
        var wav = Path.Combine(dir, "voice.wav");
        var pause = new byte[96000];
        WriteWav(wav, [.. pause, .. RealRecognitionTests.Say("Microsoft Huihui Desktop", "打开"), .. pause, .. RealRecognitionTests.Say("Microsoft Huihui Desktop", "计算器")]);
        await UiHost.On(async (Dispatcher ui) =>
        {
            using var page = new WebVoicePage(ui, Path.Combine(dir, "page"), $"--use-fake-device-for-media-stream --use-fake-ui-for-media-stream --use-file-for-fake-audio-capture=\"{wav}\"");
            var got = new ConcurrentQueue<PageEvent>();
            page.Received += got.Enqueue;
            page.Microphone(true);
            await Until.True(() => got.Any(e => e.Type == "mic" && e.On), "麦克风", 20000);
            page.Local(true, true);
            await Until.True(() => got.Any(e => e.Type == "speech" && !e.On), "说完一段");
            await Task.Delay(300);
            Assert.DoesNotContain(got, e => e.Type == "take");
            page.Capture(true, false);
            await Task.Delay(4000);
            Assert.DoesNotContain(got, e => e.Type == "take");
            page.Capture(false, false);
            await Until.True(() => got.Any(e => e.Type == "take"), "松开后");
            // 按住的 4 秒，加上按下前最多 0.6 秒
            Assert.InRange(Convert.FromBase64String(got.Single(e => e.Type == "take").Data).Length / 96000.0, 3.7, 5);
            page.Capture(true, false);
            await Task.Delay(500);
            page.Hang(); // 结束时没说完的话作废
            await Task.Delay(500);
            Assert.Single(got, e => e.Type == "take");
        });
        for (int i = 0; i < 20 && Directory.Exists(dir); i++) try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(150); }
    }
}
