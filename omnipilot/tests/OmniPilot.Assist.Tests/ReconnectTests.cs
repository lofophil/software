using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Sources;
using OmniPilot.Mocks;

namespace OmniPilot.Assist.Tests;

/// <summary>Codex 已登录，断网或超时后改用本机识别：过一段时间或下次打开对话时再连接一次。以及先识别、再确定说完。</summary>
public class ReconnectTests
{
    private static async Task<VoiceBench> Ready(bool offline = true)
    {
        var v = new VoiceBench(local: new()) { Refuse = "网络不通", Offline = offline };
        Assert.True((await v.B.Engine.Router.CheckAsync(SourceIds.Codex, default)).Ready);
        return v;
    }

    private static Task Local(VoiceBench v) => Until.True(() => v.Voice is { State: VoiceState.Live, Basic: true }, "本机识别");

    /// <summary>下次打开对话时再连接一次；失败继续用本机识别，只说明过一次；网络恢复后改回去。</summary>
    [Fact]
    public async Task TriesAgainWhenAConversationIsOpened()
    {
        await using var v = await Ready();
        v.B.Core.Settings.Set(AssistKeys.Listen, false);
        for (int n = 1; n <= 3; n++)
        {
            v.Voice.StartConversation();
            await Local(v);
            Assert.Equal((n, n), (v.Page.Connects, v.Page.Kept)); // 每次打开只连接一次，连接时说的话留下来
            Assert.Single(v.Problems);
            await v.HearLocal($"音量调到{n}十".Replace("1", "一").Replace("2", "二").Replace("3", "三"));
            await v.Voice.Settled();
            v.Voice.EndConversation();
            await v.Voice.Settled();
        }
        v.Refuse = null;
        v.Voice.StartConversation();
        await v.Live();
        Assert.Equal((false, 4), (v.Voice.Basic, v.Page.Connects));
        Assert.Null(v.Voice.Limited);
    }

    /// <summary>按住说话也会再连接一次。</summary>
    [Fact]
    public async Task HoldingAlsoTriesAgain()
    {
        await using var v = await Ready();
        v.B.Core.Settings.Set(AssistKeys.Listen, false);
        v.Voice.StartConversation();
        await Local(v);
        v.Voice.EndConversation();
        await v.Voice.Settled();
        v.Refuse = null;
        v.Voice.Press();
        await v.Voice.Settled();
        await v.Live();
        Assert.Equal((false, 2), (v.Voice.Basic, v.Page.Connects));
    }

    /// <summary>监听时：过一段时间在后台检查，能用了就改回去；还不能用时继续由本机识别，不重复提示。</summary>
    [Fact]
    public async Task TriesAgainAfterAWhile()
    {
        await using var v = await Ready();
        v.Voice.Start();
        await Until.True(() => v.Voice.State == VoiceState.Standby, "待命");
        await v.Speech(true);
        await Until.True(() => v.Voice.Basic, "改用本机识别");
        await v.Speech(false);
        int reads = v.B.Codex.Count("rpc account/rateLimits/read");
        await v.Advance(200);
        Assert.Equal(reads, v.B.Codex.Count("rpc account/rateLimits/read")); // 不会一直检查
        await v.Advance(120);
        await Until.True(() => !v.Voice.Basic, "改回语音服务");
        // 检查说能用，实际仍然连不上：再改用本机识别，不再提示
        await v.Speech(true);
        await Until.True(() => v.Voice.Basic, "又改用本机识别");
        await v.Speech(false);
        Assert.Equal((2, 1), (v.Page.Connects, v.Problems.Count));
        v.Refuse = null;
        await v.Advance(400);
        await v.Advance(400);
        await Until.True(() => !v.Voice.Basic, "再次改回");
        await v.SayTask("音量调到 30%");
        Assert.Equal(30, v.B.Volume.Level);
    }

    /// <summary>不是网络问题（被拒绝）、没有安装、没有登录：和以前一样，不自动再连接。</summary>
    [Fact]
    public async Task OtherReasonsStayLocal()
    {
        await using (var v = await Ready(offline: false))
        {
            v.B.Core.Settings.Set(AssistKeys.Listen, false);
            for (int i = 0; i < 2; i++) { v.Voice.StartConversation(); await Local(v); v.Voice.EndConversation(); await v.Voice.Settled(); }
            await v.Advance(700);
            Assert.Equal(1, v.Page.Connects);
        }
        await using var out_ = new VoiceBench(new() { Codex = new() { Login = "none" } }, local: new());
        Assert.False((await out_.B.Engine.Router.CheckAsync(SourceIds.Codex, default)).Ready);
        out_.Voice.StartConversation();
        await Local(out_);
        out_.Voice.EndConversation();
        await out_.Voice.Settled();
        await out_.Advance(400);
        out_.Voice.StartConversation();
        await Local(out_);
        Assert.Equal(0, out_.Page.Connects);
    }

    [Theory]
    [InlineData("error sending request for url", true)] [InlineData("connection timed out", true)] [InlineData("Network is unreachable", true)] [InlineData("usage limit reached", false)] [InlineData("realtime is not enabled for this account", false)]
    public void NetworkReasons(string why, bool network) => Assert.Equal(network, VoiceUnavailableException.IsNetwork(why));

    // ---------- 先识别，再确定说完 ----------

    private static async Task<(VoiceBench V, FakeRecognizer Ear)> Listening(Setup? setup = null)
    {
        var ear = new FakeRecognizer();
        var v = new VoiceBench((setup ?? new()) with { Bare = true }, local: ear);
        await v.B.Engine.Router.CheckAsync(SourceIds.Codex, default);
        v.Voice.Start();
        await Until.True(() => v.Voice.State == VoiceState.Standby, "待命");
        return (v, ear);
    }

    private static async Task Page(VoiceBench v, params PageEvent[] events) { foreach (var e in events) { v.Page.Raise(e); await v.Voice.Settled(); } }

    /// <summary>无害的固定操作：短暂停顿就执行；确定说完时不再执行一次，也不再识别一次。</summary>
    [Fact]
    public async Task HarmlessCommandsRunAfterAShortPause()
    {
        var (v, ear) = await Listening();
        await using var _ = v;
        await v.Speech(true);
        await Page(v, new("early") { Data = "打开计算器" }, new("pause"));
        await Until.True(() => v.B.Launcher.Opened.Count == 1, "已经执行");
        Assert.Equal(1, v.Page.Cuts);
        await Page(v, new("take") { Same = true }, new("speech"));
        await v.Advance(3);
        Assert.Equal((1, 1, 1), (v.B.Launcher.Opened.Count, v.B.Tasks.Count, ear.Heard.Count));
        // 真的再说一遍，仍然执行
        await v.HearLocal("音量调到二十");
        Assert.Equal(2, v.B.Tasks.Count);
    }

    /// <summary>又开口了：先识别的作废，按整句处理。</summary>
    [Fact]
    public async Task ResumingCancelsTheEarlyResult()
    {
        var (v, _) = await Listening();
        await using var __ = v;
        await v.Speech(true);
        await Page(v, new("early") { Data = "打开计算器" }, new("resume"), new("pause"));
        await v.Advance(0.5);
        Assert.Empty(v.B.Tasks);
        await Page(v, new("take") { Data = "打开计算器的方法是什么" }, new("speech"));
        await v.Advance(2);
        Assert.Empty(v.B.Launcher.Opened);
    }

    /// <summary>关机、数字、把握不大的、听写的：不提前执行，等确定说完，用先识别的结果。</summary>
    [Theory]
    [InlineData("关机")] [InlineData("音量调到三十")] [InlineData("关闭窗口")] [InlineData("含糊")] [InlineData("听写")]
    public async Task OtherWordsWaitUntilTheEnd(string take)
    {
        var (v, ear) = await Listening();
        await using var _ = v;
        ear.Results["含糊"] = new("打开计算器", 0.65);
        ear.Results["听写"] = new("打开计算器", 0.95, false);
        await v.Speech(true);
        await Page(v, new("early") { Data = take }, new("pause"));
        await Task.Delay(100);
        await v.Voice.Settled();
        Assert.Empty(v.B.Tasks);
        Assert.Equal(0, v.Page.Cuts);
        await Page(v, new("take") { Same = true }, new("speech"));
        await Until.True(() => v.B.Tasks.Count == 1, "确定说完以后");
        Assert.Single(ear.Heard);
    }

    /// <summary>确认卡在等回答时不提前判断；停顿期间才出现的卡片，用新的词表再识别一次。</summary>
    [Fact]
    public async Task ConfirmationsAreNeverEarly()
    {
        var confirm = new RealPrompt();
        var (v, ear) = await Listening(new() { Confirm = confirm });
        await using var _ = v;
        await v.HearLocal("关机");
        await Until.True(() => confirm.Waiting, "确认卡");
        await v.Advance(10);
        await v.Speech(true);
        await Page(v, new("early") { Data = "确认" }, new("pause"));
        await Task.Delay(100);
        Assert.Empty(v.B.Power.Calls);
        await Page(v, new("take") { Same = true }, new("speech"));
        await Until.True(() => v.B.Power.Calls.Count == 1, "确认以后");
        Assert.Single(v.B.Power.Calls);
    }

    /// <summary>语音服务已经定稿的无害命令很快执行；危险的和没有定稿的，等待时间不变。</summary>
    [Theory]
    [InlineData("打开计算器。", true, 250)] [InlineData("打开计算器", false, 800)] [InlineData("音量调到三十", true, 800)] [InlineData("音量调到三十", false, 800)] [InlineData("删除报告", true, 3600)] [InlineData("关机", true, 3600)] [InlineData("明天会下雨吗", true, 800)] [InlineData("打开", true, 2500)]
    public async Task FinalizedCommandsAreQuick(string said, bool final, int ms)
    {
        await using var v = new VoiceBench();
        var u = new Utterance { Harmless = s => s.Contains("计算器") || s.Contains("音量") };
        if (final) u.Done(said, DateTimeOffset.UtcNow); else u.Delta(said, DateTimeOffset.UtcNow);
        Assert.Equal(ms, u.Hold().TotalMilliseconds);
    }

    /// <summary>从语音服务听到的命令：定稿后约 0.3 秒就执行，迟到的转交不会再执行一次。</summary>
    [Fact]
    public async Task CloudCommandsRunSoonerAndOnce()
    {
        await using var v = new VoiceBench();
        v.Voice.StartConversation();
        await v.Live();
        await v.Speech(true);
        v.Link.Raise("user_delta", "打开计算器");
        await v.Speech(false);
        v.Link.Raise("user_done", "打开计算器");
        await v.Voice.Settled();
        await v.Advance(0.3);
        await Until.True(() => v.B.Launcher.Opened.Count == 1, "执行");
        v.Link.Raise("delegate", "打开计算器", "h1");
        await v.Advance(5);
        Assert.Equal((1, 1), (v.B.Launcher.Opened.Count, v.B.Tasks.Count));
    }
}

/// <summary>屏幕权限关闭时，翻译选中文字和截图提问都不看屏幕。</summary>
public class ScreenOffTests
{
    [Fact]
    public Task NoCaptureWhenTurnedOff() => UiHost.Run(null, async (b, a) =>
    {
        b.Core.SetScreenAccess(false);
        var shot = await a.Screen.GrabAsync(new(0, 0, 50, 50), default);
        Assert.Null(shot.Value);
        Assert.Equal(b.Core.Text["core.screen.off"], shot.Error);
        if (OmniPilot.Core.Screen.WindowService.DesktopAvailable()) Assert.Null((await a.Screen.ReadSelectionAsync(default)).Value);
        Assert.Empty(b.Prompt.Asked);
    });

    /// <summary>第一次使用时询问一次；不同意就不看，之后不再问。</summary>
    [Fact]
    public Task AsksOnce() => UiHost.Run(new() { Screen = false }, async (b, a) =>
    {
        b.Prompt.Answer = ConfirmAnswer.Denied;
        for (int i = 0; i < 2; i++) Assert.Null((await a.Screen.GrabAsync(new(0, 0, 50, 50), default)).Value);
        Assert.Single(b.Prompt.Asked);
        Assert.Equal(ScreenAccess.Off, b.Core.ScreenAccess);
    });
}
