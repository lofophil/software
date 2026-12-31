using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;
using Xunit.Abstractions;

namespace OmniPilot.Assist.Tests;

/// <summary>名称唤醒：名字的写法、只有叫名字才响应、误唤醒和漏唤醒。</summary>
public class NameTests
{
    private static readonly IReadOnlyList<string> Two = CallName.Parse(CallName.Default);

    [Theory]
    [InlineData("小言、Kevin", "小言|Kevin")] [InlineData("小言,kevin，Kevin;阿言\n助手", "小言|kevin|阿言|助手")] [InlineData("言", "")] [InlineData("", "")] [InlineData(" “小言” ", "小言")] [InlineData("Mary Ann", "Mary Ann")]
    public void NamesCanBeWrittenInSeveralWays(string typed, string names) => Assert.Equal(names, string.Join('|', CallName.Parse(typed)));

    /// <summary>漏唤醒：这些都是在叫它。</summary>
    [Theory]
    [InlineData("小言，打开记事本", "打开记事本")] [InlineData("小言打开记事本", "打开记事本")] [InlineData("小 言 打开记事本", "打开记事本")] [InlineData("嘿，小言！把音量调低一点", "把音量调低一点")] [InlineData("小言", "")] [InlineData("小言在吗？", "")] [InlineData("小言，小言，关闭窗口", "关闭窗口")]
    [InlineData("打开记事本，小言。", "打开记事本")] [InlineData("小言明天会下雨吗", "明天会下雨吗")] [InlineData("Kevin打开计算器", "打开计算器")]
    [InlineData("Kevin, open Notepad", "open Notepad")] [InlineData("hey kevin open notepad", "open notepad")] [InlineData("OK Kevin, what's the weather?", "what's the weather?")] [InlineData("Kevin.", "")] [InlineData("KEVIN did you hear me", "did you hear me")]
    public void CallsAreRecognized(string said, string rest)
    {
        Assert.True(CallName.Called(said, Two, out var left));
        Assert.Equal(rest, left);
    }

    /// <summary>误唤醒：说到这个名字，或者只是像。</summary>
    [Theory]
    [InlineData("小言说他明天不来")] [InlineData("小言的书在桌上")] [InlineData("小言昨天请假了")] [InlineData("小言和我一起去")] [InlineData("我昨天见到小言了")] [InlineData("打开记事本")] [InlineData("小燕子飞走了")] [InlineData("小严打开记事本")] [InlineData("别叫小言")]
    [InlineData("Kevin's car is new")] [InlineData("Kevin said he is late")] [InlineData("Kevin and Mary left")] [InlineData("Kevinson called")] [InlineData("open Notepad")] [InlineData("I met Kevin yesterday")] [InlineData("seven people came")]
    public void OtherWordsAreNotCalls(string said) => Assert.False(CallName.Called(said, Two, out _));

    /// <summary>本机已经听出名字，语音服务把它写成同音的字：也要去掉。</summary>
    [Theory]
    [InlineData("小燕，明天会下雨吗", "明天会下雨吗")] [InlineData("小颜打开记事本", "打开记事本")] [InlineData("小言，明天会下雨吗", "明天会下雨吗")] [InlineData("明天会下雨吗", "明天会下雨吗")]
    public void MisspelledNamesAreRemovedAfterACall(string heard, string rest) => Assert.Equal(rest, CallName.Strip(heard, Two, s => s.StartsWith("打开")));

    // ---------- 只有叫名字才响应 ----------

    private static async Task<(VoiceBench V, FakeRecognizer Ear)> Waiting(Setup? setup = null, bool bare = false)
    {
        var ear = new FakeRecognizer();
        var v = new VoiceBench((setup ?? new()) with { Bare = bare }, local: ear);
        await v.B.Engine.Router.CheckAsync(SourceIds.Codex, default);
        v.B.Core.Settings.Set(AssistKeys.NameOnly, true);
        v.Voice.Start();
        await Until.True(() => v.Voice.State == VoiceState.Standby, "待命");
        return (v, ear);
    }

    /// <summary>默认关闭：直接说命令就执行，和以前一样；带上名字也可以，只执行一次。</summary>
    [Fact]
    public async Task OffByDefault()
    {
        await using var v = new VoiceBench(local: new());
        v.Voice.Start();
        await Until.True(() => v.Voice.State == VoiceState.Standby, "待命");
        Assert.False(v.Voice.Waiting);
        Assert.False(v.Page.LocalOn);
        await v.SayTask("音量调到 30%");
        Assert.Equal(30, v.B.Volume.Level);
        await v.SayTask("小言，音量调到 40%");
        Assert.Equal((40, 2), (v.B.Volume.Level, v.B.Tasks.Count));
        Assert.Equal("音量调到 40%", v.B.Tasks[^1].Text);
    }

    /// <summary>打开以后，没有叫名字的话不执行、不上传、不显示。Codex 已经登录也一样。</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task NothingHappensWithoutTheName(bool bare)
    {
        var (v, _) = await Waiting(bare: bare);
        await using var __ = v;
        Assert.Equal((true, true, LocalVoice.Named), (v.Voice.Waiting, v.Page.LocalOn, v.B.Seen.Local));
        foreach (var s in new[] { "打开记事本", "音量调到五十", "关机", "停止", "明天会下雨吗", "小言说他不来", "我昨天见到小言了", "open Notepad", "Kevin said hello" })
        {
            await v.HearLocal(s);
            Assert.False(v.Page.Sending);
        }
        await v.Advance(2);
        Assert.Empty(v.B.Tasks);
        Assert.Empty(v.B.Launcher.Opened);
        Assert.Empty(v.B.Power.Calls);
        Assert.Empty(v.Links);
        Assert.Empty(v.Voice.Lines);
        Assert.Equal((0, 40, new SensingState(false, null, true, false)), (v.Page.Connects, v.B.Volume.Level, v.B.Core.Sensing.State));
    }

    /// <summary>名字和命令连在一起说：执行一次，名字不在要求里；不使用额度。</summary>
    [Theory]
    [InlineData("小言，打开计算器", "app:计算器")] [InlineData("Kevin打开计算器", "app:计算器")] [InlineData("Kevin, open 计算器", "app:计算器")]
    public async Task NameAndCommandTogether(string said, string opened)
    {
        var (v, _) = await Waiting();
        await using var __ = v;
        await v.HearLocal(said);
        await Until.True(() => !v.B.Launcher.Opened.IsEmpty, "打开");
        await v.Advance(3);
        Assert.Equal([opened], v.B.Launcher.Opened);
        Assert.DoesNotContain("小言", Assert.Single(v.B.Tasks).Text);
        Assert.DoesNotContain("Kevin", v.B.Tasks[0].Text);
        Assert.Equal((0, 0), (v.Page.Connects, v.B.Codex.Turns));
    }

    /// <summary>叫名字以后可以连续说，安静 30 秒后重新待命。</summary>
    [Fact]
    public async Task KeepsListeningForThirtySeconds()
    {
        var (v, _) = await Waiting(bare: true);
        await using var __ = v;
        await v.HearLocal("小言");
        Assert.False(v.Voice.Waiting);
        Assert.Equal("我在，请说", Assert.Single(v.B.Floater.Hints).Title);
        await v.HearLocal("音量调到二十");
        await Until.True(() => v.B.Volume.Level == 20, "第一句");
        await v.Advance(20);
        await v.HearLocal("音量调到三十");
        await Until.True(() => v.B.Volume.Level == 30, "第二句");
        await v.Advance(25);
        Assert.False(v.Voice.Waiting);
        await v.Advance(7);
        Assert.True(v.Voice.Waiting);
        await v.HearLocal("音量调到四十");
        await v.Advance(1);
        Assert.Equal((30, 2), (v.B.Volume.Level, v.B.Tasks.Count));
    }

    /// <summary>Codex 已登录：叫醒以后和平常一样，听到说话才连接；重新待命后又不上传。</summary>
    [Fact]
    public async Task AwakeUsesTheVoiceServiceAsUsual()
    {
        var (v, _) = await Waiting();
        await using var __ = v;
        await v.HearLocal("小言");
        Assert.Equal((VoiceState.Standby, false, 0), (v.Voice.State, v.Page.LocalOn, v.Page.Connects));
        await v.SayTask("音量调到 30%");
        await Until.True(() => v.B.Volume.Level == 30, "执行");
        Assert.Equal(1, v.Page.Connects);
        await v.Advance(32);
        Assert.Equal((VoiceState.Standby, true, true), (v.Voice.State, v.Voice.Waiting, v.Page.LocalOn));
        await v.HearLocal("音量调到五十");
        await v.Advance(1);
        Assert.Equal((30, 1), (v.B.Volume.Level, v.Page.Connects));
    }

    /// <summary>名字后面是要由模型回答的话：把这一段声音交给语音服务，只处理一次，名字去掉。</summary>
    [Fact]
    public async Task QuestionsAfterTheNameAreHandedOver()
    {
        var (v, ear) = await Waiting(new() { Codex = new() { Turns = [[Step.Say("明天是晴天。")]] } });
        await using var __ = v;
        ear.Results["提问"] = new("小言明天会下雨吗", 0.5, false) { Name = 0.9, Paused = true };
        await v.HearLocal("提问");
        await v.Live();
        Assert.Equal((1, 1), (v.Page.Connects, v.Page.Replays));
        Assert.Empty(v.B.Tasks);
        v.Link.Raise("user_done", "小燕，明天会下雨吗");
        v.Link.Raise("delegate", "明天会下雨吗", "h1");
        await v.Advance(3);
        await Until.True(() => v.B.Tasks.Count == 1, "任务");
        Assert.Equal("明天会下雨吗", v.B.Tasks[0].Text);
        await v.Advance(3);
        Assert.Single(v.B.Tasks);
    }

    /// <summary>名字后面是听写的话：没有把握，或者没有停顿、又不像要求的，都不算叫它。</summary>
    [Theory]
    [InlineData("小言打开计算器", 0.2, true, false)] [InlineData("小言打开计算器", 0.5, false, false)] [InlineData("小言放在哪里", 0.99, false, false)] [InlineData("小言放多了", 0.96, false, false)] [InlineData("小言说他不来", 0.99, true, false)]
    [InlineData("小言明天会下雨吗", 0.28, true, true)] [InlineData("小言当我写一封信", 0.83, false, true)] [InlineData("Kevin what is the weather", 0.7, true, true)] [InlineData("小言", 0.7, true, true)]
    public void CallsNeedAPauseOrARequest(string heard, double sure, bool paused, bool call) => Assert.Equal(call, VoiceController.IsCall(new(heard, 0.5, false) { Name = sure, Paused = paused }, Two, out _));

    [Fact]
    public async Task UnsureNamesDoNotWakeIt()
    {
        var (v, ear) = await Waiting();
        await using var __ = v;
        ear.Results["含糊"] = new("小言打开计算器", 0.5, false) { Name = 0.2, Paused = true };
        ear.Results["同音"] = new("小言放在哪里", 0.5, false) { Name = 0.99 };
        foreach (var s in new[] { "含糊", "同音" }) await v.HearLocal(s);
        await v.Advance(1);
        Assert.True(v.Voice.Waiting);
        Assert.Empty(v.B.Tasks);
        Assert.Equal(0, v.Page.Connects);
    }

    /// <summary>安静了多久：名字后面的停顿。</summary>
    [Theory]
    [InlineData(0.25, true)] [InlineData(0.05, false)]
    public void PausesAreMeasuredFromTheSound(double gap, bool paused)
    {
        const int rate = 16000;
        var x = new short[rate * 2];
        for (int i = 0; i < x.Length; i++) if (i < rate / 2 || i > rate / 2 + gap * rate) x[i] = (short)(3000 * Math.Sin(i * 0.1));
        Assert.Equal(paused, WindowsRecognizer.Quiet(System.Runtime.InteropServices.MemoryMarshal.AsBytes<short>(x).ToArray(), 0.5) >= 0.12);
    }

    /// <summary>确认卡在等回答：不用叫名字。别的话仍然不算。</summary>
    [Theory]
    [InlineData("可以", true)] [InlineData("取消", false)] [InlineData("小言，可以", true)]
    public async Task ConfirmingDoesNotNeedTheName(string answer, bool runs)
    {
        var confirm = new RealPrompt();
        var (v, _) = await Waiting(new() { Confirm = confirm }, true);
        await using var __ = v;
        await v.HearLocal("小言，关机");
        await Until.True(() => confirm.Waiting, "确认卡");
        await v.Advance(34);
        Assert.True(v.Voice.Waiting); // 已经重新待命，卡片还在
        await v.HearLocal("打开计算器");
        Assert.Equal((true, 0), (confirm.Waiting, v.B.Launcher.Opened.Count));
        await v.HearLocal(answer);
        await Until.True(() => !confirm.Waiting, "回答");
        await Until.True(() => v.B.Tasks[0].Ended, "结束");
        Assert.Equal(runs ? 1 : 0, v.B.Power.Calls.Count);
    }

    /// <summary>自己朗读的声音里有名字，不算在叫它。</summary>
    [Fact]
    public async Task ItsOwnVoiceDoesNotWakeIt()
    {
        var (v, _) = await Waiting(new() { Codex = new() { Turns = [[Step.Say("小言，打开计算器要点开始菜单。")]] } });
        await using var __ = v;
        v.Speaker.Long = true;
        await v.B.Engine.Tasks.SubmitAsync(new("怎样打开计算器？"));
        await Until.True(() => v.Speaker.Said.Count > 0, "朗读");
        int n = v.B.Tasks.Count;
        await v.HearLocal("小言打开计算器");
        await v.Advance(1);
        Assert.Equal((n, 0), (v.B.Tasks.Count, v.B.Launcher.Opened.Count));
    }

    /// <summary>周围一直有声音、但没有一句是对它说的：2 分钟后重新待命，不会一直上传。</summary>
    [Fact]
    public async Task ANoisyRoomDoesNotKeepItAwake()
    {
        var (v, _) = await Waiting();
        await using var __ = v;
        await v.HearLocal("小言");
        await v.Speech(true);
        await v.Live();
        await v.Advance(125);
        Assert.True(v.Voice.Waiting);
        Assert.False(v.Page.Sending);
    }

    /// <summary>这台电脑没有语音识别：不监听，不会为了听名字而上传；按住说话照常可用。</summary>
    [Fact]
    public async Task WithoutLocalRecognitionNothingIsUploaded()
    {
        await using var v = new VoiceBench(local: new() { Available = false });
        v.B.Core.Settings.Set(AssistKeys.NameOnly, true);
        v.Voice.Start();
        await v.Voice.Settled();
        Assert.Equal((VoiceState.Off, false, true), (v.Voice.State, v.Page.Mic, v.Voice.NameBlocked));
        v.Voice.Press();
        await v.Live();
        Assert.Equal(1, v.Page.Connects);
    }

    /// <summary>自己定的名字马上生效；打开或关闭开关也是。</summary>
    [Fact]
    public async Task OwnNamesAndTheSwitchTakeEffectAtOnce()
    {
        var (v, _) = await Waiting(bare: true);
        await using var __ = v;
        v.B.Core.Settings.Set(AssistKeys.Names, "阿福");
        await v.HearLocal("小言，音量调到二十");
        Assert.Empty(v.B.Tasks);
        await v.HearLocal("阿福，音量调到二十");
        await Until.True(() => v.B.Volume.Level == 20, "新名字");
        v.B.Core.Settings.Set(AssistKeys.NameOnly, false);
        await v.Voice.Settled();
        Assert.False(v.Voice.Waiting);
        await v.HearLocal("音量调到三十");
        await Until.True(() => v.B.Volume.Level == 30, "不用叫名字");
        // 名字都删掉了：开关不起作用，不会变成怎么说都不响应
        v.B.Core.Settings.Set(AssistKeys.Names, "");
        v.B.Core.Settings.Set(AssistKeys.NameOnly, true);
        await v.Voice.Settled();
        Assert.False(v.Voice.Waiting);
    }

    /// <summary>完整测试用的替身也能测名称唤醒。</summary>
    [Fact]
    public async Task TheStandInHandsOverTheSentence()
    {
        var records = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Say("明天是晴天。")]] } });
        await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
        b.Core.Settings.Set(AssistKeys.NameOnly, true);
        var page = new VoiceStandIn((k, _) => records.Enqueue(k)) { LocalRecognizer = true };
        using var voice = new VoiceController(b.Engine, page, (s, _) => page.Create(s, b.Core.Text, null), new FakeSpeaker(), TimeProvider.System, page);
        voice.Start();
        await Until.True(() => voice.Waiting, "待命");
        await page.HearAsync("明天会下雨吗", true, true);
        await Task.Delay(300);
        Assert.DoesNotContain("upload", records);
        await page.HearAsync("小言，明天会下雨吗", true, true);
        await Until.True(() => b.Tasks.Count == 1, "任务");
        Assert.Equal("明天会下雨吗", b.Tasks[0].Text);
        Assert.Contains("session_start", records);
    }
}

/// <summary>真实的 Windows 识别和朗读：叫名字、不叫名字，中英文都测。</summary>
[Trait("Kind", "Speech")]
public class RealNameTests(ITestOutputHelper output)
{
    private const string Zira = "Microsoft Zira Desktop";

    private async Task Check(string language, string voice, (string Say, string Left)[] calls, string[] others, double least)
    {
        await using var b = new Bench();
        var names = CallName.Parse(CallName.Default);
        using var ear = new WindowsRecognizer(b.Engine.Direct.Phrases, () => language, () => (names, true));
        Assert.True(ear.Available, "这台电脑没有安装 Windows 语音识别");
        async Task<(bool Called, string Left, LocalText Heard)> Hear(string text)
        {
            var r = await ear.HearAsync(Convert.ToBase64String(RealRecognitionTests.Say(voice, text)), ["停止"], default);
            return (VoiceController.IsCall(r, names, out var rest), rest, r);
        }
        int woke = 0, right = 0, wrong = 0;
        foreach (var (say, rest) in calls)
        {
            var x = await Hear(say);
            if (x.Called) woke++;
            if (x.Called && (rest == "*" || Utterance.Plain(x.Left) == Utterance.Plain(rest))) right++;
            else output.WriteLine($"漏：“{say}” → “{x.Heard.Text}” {x.Heard.Confidence:0.00} 名字 {x.Heard.Name:0.00} 停顿 {x.Heard.Paused} {(x.Heard.Listed ? "词表" : "听写")}");
        }
        foreach (var say in others)
        {
            var x = await Hear(say);
            if (!x.Called) continue;
            wrong++;
            output.WriteLine($"误：“{say}” → “{x.Heard.Text}” {x.Heard.Confidence:0.00} 名字 {x.Heard.Name:0.00} 停顿 {x.Heard.Paused} {(x.Heard.Listed ? "词表" : "听写")}");
        }
        output.WriteLine($"{voice} {language}：叫醒 {woke}/{calls.Length}，内容正确 {right}/{calls.Length}，误唤醒 {wrong}/{others.Length}");
        Assert.Equal(0, wrong);
        Assert.True(woke >= calls.Length * least, $"只叫醒 {woke}/{calls.Length}");
    }

    [Theory]
    [InlineData(RealRecognitionTests.Female)] [InlineData(RealRecognitionTests.Male)]
    public Task Chinese(string voice) => Check("zh", voice,
        [("小言", ""), ("小言，打开记事本", "打开记事本"), ("小言，打开计算器", "打开计算器"), ("小言，声音大一点", "声音大一点"), ("小言，关机", "关机"), ("小言，明天会下雨吗", "*"), ("小言，帮我写一封信", "*"), ("小言帮我写一封信", "*"), ("凯文，打开记事本", "打开记事本"), ("凯文，明天会下雨吗", "*")],
        ["打开记事本", "声音大一点", "小燕子飞走了", "小盐放多了", "小心一点", "小时候我住在北京", "他昨天打开记事本就去吃饭了", "明天会下雨吗", "你几点到", "这个菜有点咸", "周末去爬山吧", "消炎药放在哪里", "校园里很安静", "笑一笑", "我们下一站下车", "谢谢", "消炎以后就好了", "小岩石很重", "小眼睛很好看", "开文件给我看看", "开文具店的老板", "开完会再说"], 0.8);

    /// <summary>没有安装英文识别时，英文名字按英文读法听不出来（设置页会说明），这里只检查不会误唤醒。</summary>
    [Fact]
    public Task English() => Check("en", Zira,
        WindowsRecognizer.Hears(true) ? [("Kevin", ""), ("Kevin, open Notepad", "*"), ("Kevin, volume up", "volume up"), ("Kevin, mute", "mute"), ("Kevin, close this window", "close this window"), ("Kevin, what is the weather tomorrow", "*")] : [],
        ["volume up", "heaven knows", "seven people came", "even so, it was fine", "he opened the window yesterday", "what is the weather tomorrow", "can you hear me", "given the time, we should go", "I like coffee in the morning", "the oven is hot", "thank you very much"], 0.8);
}
