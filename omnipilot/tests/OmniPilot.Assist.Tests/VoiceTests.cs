using System.Text.Json;
using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Sources;
using OmniPilot.Mocks;

namespace OmniPilot.Assist.Tests;

public class UtteranceTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;

    [Theory]
    [InlineData("打开记事本。", 0.8)]
    [InlineData("open Notepad", 0.8)]
    [InlineData("停", 0.25)]
    [InlineData("stop", 0.25)]
    [InlineData("帮我打开", 2.5)]
    [InlineData("把第二行改成", 2.5)]
    [InlineData("把字体调大，然后", 2.5)]
    [InlineData("open the", 2.5)]
    [InlineData("删除测试文件", 3.6)]
    [InlineData("send the email", 3.6)]
    [InlineData("音量调低……", 3.6)]
    public void WaitsLongerWhenMoreIsLikely(string text, double seconds)
    {
        var u = new Utterance();
        u.Done(text, T0);
        Assert.False(u.IsOver(T0.AddSeconds(seconds - 0.01)));
        Assert.True(u.IsOver(T0.AddSeconds(seconds)));
    }

    [Fact]
    public void JoinsSegments()
    {
        var u = new Utterance();
        u.Delta("删除测", T0);
        u.Delta("试文件", T0);
        Assert.Equal("删除测试文件", u.Text);
        u.Done("删除测试文件……", T0);
        u.Done("……之前先告诉我它有多大", T0.AddSeconds(3));
        Assert.Equal("删除测试文件之前先告诉我它有多大", u.Text);
        var id = u.Id;
        var whole = u.Take();
        Assert.Equal((id, "删除测试文件之前先告诉我它有多大"), (whole.Id, whole.Text));
        Assert.True(u.Empty);
        Assert.NotEqual(id, u.Id);
        u.Done("open", T0);
        u.Done("Notepad", T0);
        Assert.Equal("open Notepad", u.Text);
    }

    /// <summary>有的服务不发送定稿，只有片段。</summary>
    [Fact]
    public void WorksWithoutTheFinalText()
    {
        var u = new Utterance();
        u.Delta("打开记事本", T0);
        Assert.True(u.IsOver(T0.AddSeconds(1)));
        Assert.Equal("打开记事本", u.Take().Text);
    }
}

public class VoiceTests
{
    /// <summary>AT8-02：默认设置下启动就监听，不上传；10 句指令全部执行，20 句其他的话什么都不引起。</summary>
    [Fact]
    public async Task ActsOnCommandsOnly()
    {
        await using var v = new VoiceBench();
        v.Voice.Start();
        await Until.True(() => v.Voice.State == VoiceState.Standby, "待命");
        Assert.Equal(new SensingState(false, null, true, false), v.B.Core.Sensing.State);
        Assert.Equal(0, v.Page.Connects);

        string[] others =
        [
            "他昨天打开记事本就去吃饭了", "我不想打开计算器", "关机这个词用英语怎么说", "你明天几点到", "这部电影真好看", "嗯", "好的好的", "昨天老板把文件删除了", "先别关机", "不用打开浏览器了",
            "我妈说晚上吃饺子", "哈哈哈", "刚才那个会开了两个小时", "谢谢", "周末去爬山吧", "she opened the window yesterday", "I don't want to restart it", "what time is dinner", "the weather is nice", "他说重启就好了",
        ];
        Assert.Equal(20, others.Length);
        foreach (var s in others) await v.Say(s);
        await Task.Delay(200);
        Assert.Empty(v.B.Tasks);
        Assert.Equal(0, v.B.Codex.Turns);
        Assert.Empty(v.B.Launcher.Opened);
        Assert.Empty(v.B.Power.Calls);
        Assert.Empty(v.B.Prompt.Asked);
        Assert.False(v.Page.Audible); // 没有叫它，不出声
        Assert.Empty(v.Voice.Lines);  // 也不显示别人的谈话

        // 直接执行的只用打开软件和音量，它们都是替身；窗口和滚动会作用到这台电脑的真实窗口
        string[] commands = ["打开记事本", "音量调低", "在测试窗口输入你好", "打开计算器", "用浏览器搜索天气", "静音", "open Google Chrome", "帮我翻译这一段", "总结这篇文章", "搜索明天的天气"];
        foreach (var s in commands) Assert.Equal(s, (await v.SayTask(s)).Text);
        Assert.Equal(commands, v.B.Tasks.Select(t => t.Text));
        await Until.True(() => v.B.Launcher.Opened.Count == 5, "打开");
        Assert.Equal(["app:Google Chrome", "app:计算器", "app:记事本"], v.B.Launcher.Opened.Where(x => x.StartsWith("app:")).Order(StringComparer.Ordinal));
        Assert.Equal(3, v.B.Codex.Turns); // 输入、翻译、总结；“搜索明天的天气”直接打开搜索网址，不用模型
        Assert.True(v.B.Volume.Level < 40 && v.B.Volume.Muted);
        Assert.True(v.Page.Audible);
    }

    /// <summary>第 17 次编译：Word 在前面、记事本也开着时，在电脑旁随口说的“输入错了”“记录丢了”不写进任何窗口，也不交给模型；真的要写时照常直接执行。</summary>
    [Fact]
    public async Task RemarksAboutTypingAreNotWritten()
    {
        await using var v = new VoiceBench();
        v.B.Core.Settings.Set(SettingKeys.Screen, "off"); // 万一当成命令，也不能写进这台电脑真实的窗口
        v.B.Desk.Pad = v.B.Desk.Add("notepad", "无标题 - 记事本");
        v.B.Desk.Last = v.B.Desk.Add("winword", "合同 - Word", front: true);
        v.Voice.Start();
        await Until.True(() => v.Voice.State == VoiceState.Standby, "待命");
        string[] remarks =
        [
            "输入错了", "输入不了", "输入完了", "输入好了", "输入太慢了", "输入有问题", "输入一半了", "输入中文有点麻烦", "输入文字", "输入内容", "记录丢了", "记录都在这里", "记录得很清楚", "记录在案", "记录一下就行", "记下来就好", "记录器打开",
            "type something", "type it again", "type faster", "type here",
        ];
        foreach (var s in remarks) await v.Say(s);
        await Task.Delay(200);
        Assert.Empty(v.B.Tasks);
        Assert.Equal(0, v.B.Codex.Turns);

        foreach (var (say, tool) in new[] { ("输入你好", "act"), ("输入：错了", "act"), ("type hello", "act"), ("记录今天天气不太好", "note") })
        {
            var t = await v.SayTask(say);
            await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(t.Direct, say);
            Assert.Equal(tool, Assert.Single(v.B.Engine.Direct.Match(say)!.Steps).Tool);
        }
        Assert.Equal((4, 0), (v.B.Tasks.Count, v.B.Codex.Turns));
    }

    /// <summary>AT8-02：对方把旁人的闲聊当成要求转过来，模型判断不是命令：不出声，不显示，不提示，不留记录。</summary>
    [Fact]
    public async Task ChatterJudgedByTheModelIsSilent()
    {
        string[] others = ["今天真冷", "这个菜有点咸", "孩子作业写完再说", "那家店周二休息", "下周三交房租", "打开心结的方法", "窗户边上有只猫", "地铁又晚点", "this soup needs salt", "traffic was terrible"];
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [.. others.Select(_ => new[] { Step.Call("ask_user", new { question = "要我做什么？" }), Step.EndBatch, Step.Call("confirm_command", new { is_command = false }) }),
            [Step.Call("confirm_command", new { is_command = true, is_question = true }), Step.EndBatch, Step.Say("可以放在左边。")]] } });
        v.Voice.Start();
        await Until.True(() => v.Voice.State == VoiceState.Standby, "待命");
        for (int i = 0; i < others.Length; i++)
        {
            await v.Say(others[i]);
            v.Link.Raise("delegate", others[i], "h" + i);
            await Until.True(() => v.B.Codex.Turns == i + 1 && v.B.Tasks.Count == 0, "判断：" + others[i]);
            await v.Voice.Settled();
            Assert.False(v.Page.Audible);
        }
        await Task.Delay(200);
        await v.Voice.Settled();
        Assert.Empty(v.Said);
        Assert.Empty(v.Speaker.Said);
        Assert.Empty(v.Voice.Lines);
        Assert.Empty(v.B.Notices.Shown);
        Assert.Empty(v.B.Core.History.Search(""));

        // 确定是对软件说的，才显示和出声
        await v.Say("笔记本放哪边顺手");
        v.Link.Raise("delegate", "笔记本放哪边顺手", "last");
        await Until.True(() => v.Said.Contains("可以放在左边。"), "回答");
        Assert.True(v.Page.Audible);
        Assert.Equal(["you", "me"], v.Voice.Lines.Select(l => l.Who));
    }

    /// <summary>AT4-04：朗读到 1、2、3 秒和刚读完时听到的“确认”都不算；之后用户自己说的有效。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(0)]
    public async Task ItsOwnVoiceCannotConfirm(int seconds)
    {
        var confirm = new RealPrompt();
        await using var v = new VoiceBench(new() { Confirm = confirm, Codex = new() { Turns = [[Step.Call("erase", new { })]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.Say("删除测试文件");
        await Until.True(() => confirm.Waiting, "确认卡");
        await v.Advance(10); // 测试的时间要晚于确认卡出现的真实时间
        v.Page.Raise(new("playing") { On = true });
        await v.Advance(seconds > 0 ? seconds : 4);
        if (seconds == 0) v.Page.Raise(new("playing") { On = false });
        await v.Hear("确认");
        await v.Advance(1);
        if (seconds > 0) v.Page.Raise(new("playing") { On = false });
        await v.Advance(4);
        Assert.True(confirm.Waiting);
        Assert.Equal(0, v.B.Erased);
        Assert.Contains(v.Voice.Lines, l => l is { Who: "note" } && l.Text.Contains("不算确认"));

        await v.Say("确认");
        await Until.True(() => v.B.Erased == 1, "用户自己说的确认");
    }

    /// <summary>声音没有引起“开口”的消息，只收到文字：说话的时间比文字早，仍然不算。</summary>
    [Fact]
    public async Task LateTextOfItsOwnVoiceCannotConfirm()
    {
        var confirm = new RealPrompt();
        await using var v = new VoiceBench(new() { Confirm = confirm, Codex = new() { Turns = [[Step.Call("erase", new { })]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.Say("删除测试文件");
        await Until.True(() => confirm.Waiting, "确认卡");
        await v.Advance(10);
        v.Page.Raise(new("playing") { On = true });
        await v.Advance(3);
        v.Page.Raise(new("playing") { On = false });
        await v.Advance(1.5);
        v.Link.Raise("user_done", "确认");
        await v.Advance(4);
        Assert.Equal((true, 0), (confirm.Waiting, v.B.Erased));
    }

    private static async Task<(VoiceBench, RealPrompt)> Asking(params MockStep[] turn)
    {
        var confirm = new RealPrompt();
        var v = new VoiceBench(new() { Confirm = confirm, Codex = new() { Turns = [turn.Length > 0 ? turn : [Step.Call("erase", new { })]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.Say("删除测试文件");
        await Until.True(() => confirm.Waiting, "确认卡");
        await v.Advance(10); // 测试的时间要晚于确认卡出现的真实时间
        return (v, confirm);
    }

    /// <summary>1.1.1 第 7 条：确认时任何肯定的说法都算同意，中英文都可以。</summary>
    [Theory]
    [InlineData("嗯，那就可以吧")] [InlineData("好的")] [InlineData("没问题")] [InlineData("就这样")] [InlineData("OK")] [InlineData("Yes, go ahead.")] [InlineData("do it")]
    public async Task AnyWayOfAgreeingConfirms(string said)
    {
        var (v, confirm) = await Asking();
        await using var _ = v;
        await v.Say(said);
        await Until.True(() => v.B.Erased == 1, "同意有效");
        Assert.False(confirm.Waiting);
    }

    [Theory]
    [InlineData("不要")] [InlineData("不可以")] [InlineData("先别执行")] [InlineData("不确认")] [InlineData("No, don't.")] [InlineData("cancel")]
    public async Task AnyWayOfRefusingCancels(string said)
    {
        var (v, confirm) = await Asking();
        await using var _ = v;
        await v.Say(said);
        await Until.True(() => !confirm.Waiting, "已取消");
        await v.Advance(2);
        Assert.Equal(0, v.B.Erased);
    }

    /// <summary>带新要求或不明确：不执行，卡片还在，简短再问一次；之后说清楚仍然有效。同一张卡只出声问一次。</summary>
    [Theory]
    [InlineData("可以，不过先备份一下")] [InlineData("确认之后再打开记事本")] [InlineData("yes but rename it first")]
    public async Task UnclearAnswersAreAskedAgain(string said)
    {
        var (v, confirm) = await Asking();
        await using var _ = v;
        int before = v.B.Tasks.Count, spoken = v.Said.Length;
        await v.Say(said);
        Assert.Equal((true, 0, before), (confirm.Waiting, v.B.Erased, v.B.Tasks.Count));
        Assert.True(confirm.Asked >= 1);
        Assert.Equal(spoken + 1, v.Said.Length);
        await v.Say(said);
        Assert.Equal(spoken + 1, v.Said.Length);
        await v.Say("可以");
        await Until.True(() => v.B.Erased == 1, "说清楚以后有效");
    }

    /// <summary>回答过一张卡片的话，它的定稿和转交迟到时，不能回答后来的另一张。</summary>
    [Fact]
    public async Task LateTextOfAnAnswerCannotAnswerTheNextCard()
    {
        var (v, confirm) = await Asking(Step.Call("erase", new { }), Step.Call("erase", new { }));
        await using var _ = v;
        var first = confirm.Card;
        await v.Speech(true);
        await v.Advance(0.5);
        v.Link.Raise("user_delta", "可以");
        await v.Voice.Settled();
        await v.Speech(false);
        await v.Advance(1.5);
        await Until.True(() => v.B.Erased == 1 && confirm.Waiting && confirm.Card != first, "第二张确认卡");
        v.Link.Raise("user_done", "可以。");
        await v.Advance(0.5);
        v.Link.Raise("delegate", "确认删除", "h9");
        await v.Advance(4);
        Assert.Equal((true, 1), (confirm.Waiting, v.B.Erased));
        await v.Say("可以");
        await Until.True(() => v.B.Erased == 2, "重新说的有效");
    }

    /// <summary>用户打断朗读后重新说的“确认”有效。</summary>
    [Fact]
    public async Task ConfirmingAfterAnInterruptionWorks()
    {
        var confirm = new RealPrompt();
        await using var v = new VoiceBench(new() { Confirm = confirm, Codex = new() { Turns = [[Step.Call("erase", new { })]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.Say("删除测试文件");
        await Until.True(() => confirm.Waiting, "确认卡");
        await v.Advance(10);
        v.Page.Raise(new("playing") { On = true });
        await v.Advance(2);
        v.Page.Raise(new("barge")); // 用户开口，页面马上停止播放
        await v.Speech(true);
        v.Page.Raise(new("playing") { On = false });
        await v.Speech(false);
        await v.Advance(0.5);
        await v.Say("确认");
        await Until.True(() => v.B.Erased == 1, "确认有效");
    }

    /// <summary>AT8-02、AT10-03：安静 30 秒后结束，之后没有上传和请求；再说仍然响应。</summary>
    [Fact]
    public async Task EndsAfterSilenceAndListensAgain()
    {
        await using var v = new VoiceBench();
        v.Voice.Start();
        await Until.True(() => v.Voice.State == VoiceState.Standby, "待命"); // 麦克风打开后才会听到声音
        await v.SayTask("音量调到 30%");
        await Until.True(() => v.Said.Length > 0, "说出结果");
        await v.Advance(1);
        var quiet = v.Time.GetUtcNow();
        while (v.Voice.State == VoiceState.Live && v.Time.GetUtcNow() - quiet < TimeSpan.FromSeconds(60)) await v.Advance(0.25);
        // 从最后一次有声音算起；上面已经安静了大约 1 到 5 秒
        Assert.InRange((v.Time.GetUtcNow() - quiet).TotalSeconds, 24, 32);
        Assert.Equal(VoiceState.Standby, v.Voice.State);
        await Until.True(() => v.Links[0].Closed, "连接关闭");
        int turns = v.B.Codex.Turns;
        for (int i = 0; i < 40; i++) { Assert.False(v.Page.Sending); await v.Advance(15); } // 10 分钟
        Assert.Equal((1, turns, 0), (v.Page.Connects, v.B.Codex.Turns, v.B.Api.Requests.Count));
        Assert.False(v.B.Core.Sensing.State.Uploading);
        Assert.True(v.B.Core.Sensing.State.Hearing);

        await v.SayTask("打开计算器");
        await Until.True(() => v.B.Launcher.Opened.Contains("app:计算器"), "打开");
        Assert.Equal(2, v.Page.Connects);
    }

    /// <summary>安静的时间从最后的声音开始计算，误差不超过 2 秒。</summary>
    [Fact]
    public async Task SilenceIsThirtySeconds()
    {
        await using var v = new VoiceBench();
        v.Voice.StartConversation();
        await v.Live();
        await v.Speech(true);
        await v.Speech(false);
        await v.Advance(28);
        Assert.Equal(VoiceState.Live, v.Voice.State);
        await v.Advance(4);
        Assert.NotEqual(VoiceState.Live, v.Voice.State);
    }

    [Fact]
    public async Task ListeningCanBeTurnedOffForGood()
    {
        var dir = Bench.NewDir();
        await using (var v = new VoiceBench(new() { Dir = dir }))
        {
            v.Voice.Start();
            await Until.True(() => v.Page.Mic, "麦克风打开");
            v.B.Core.Settings.Set(AssistKeys.Listen, false);
            await v.Voice.Settled();
            Assert.False(v.Page.Mic);
            Assert.Equal(VoiceState.Off, v.Voice.State);
            await v.Speech(true);
            Assert.Equal(0, v.Page.Connects);
        }
        await using (var v = new VoiceBench(new() { Dir = dir }))
        {
            v.Voice.Start();
            await v.Voice.Settled();
            Assert.Equal((false, VoiceState.Off), (v.Page.Mic, v.Voice.State));
            Assert.False(v.B.Core.Sensing.State.Hearing);
        }
    }

    /// <summary>AT8-01：按住时才上传，松开后立即不上传，说的话仍然处理，用语音和文字回答。</summary>
    [Theory]
    [InlineData("帮我想一个会议标题", "可以叫季度回顾")]
    [InlineData("write a short greeting for me", "Hello, nice to meet you")]
    public async Task HoldToTalk(string say, string answer)
    {
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Say(answer)]] } });
        v.B.Core.Settings.Set(AssistKeys.Listen, false);
        v.Voice.Press();
        await v.Live();
        Assert.True(v.Page.Sending);
        await v.Speech(true);
        await v.Advance(0.5);
        v.Voice.Release();
        await v.Voice.Settled();
        Assert.False(v.Page.Sending);
        Assert.False(v.B.Core.Sensing.State.Uploading);
        v.Link.Raise("user_done", say); // 转写在松开之后才到
        await v.Advance(1.25);
        await Until.True(() => v.Said.Contains(answer), "说出回答");
        Assert.Contains(v.Voice.Lines, l => l is { Who: "you" } && l.Text == say);
        Assert.Contains(v.Voice.Lines, l => l is { Who: "me" } && l.Text == answer);
        Assert.False(v.Page.Sending);
        await v.Advance(40);
        Assert.Equal((VoiceState.Off, false), (v.Voice.State, v.Page.Mic));
    }

    /// <summary>AT8-01：分两段说，中间停 3 秒；没说完时不处理，之后按整句处理，不会先删除。</summary>
    [Fact]
    public async Task WaitsForTheWholeSentence()
    {
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Say("它有 12 KB。要删除吗？")]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.Hear("删除测试文件……");
        await v.Advance(2.75);
        Assert.Empty(v.B.Tasks);
        await v.Hear("……之前先告诉我它有多大");
        await v.Advance(4);
        await Until.True(() => v.B.Tasks.Count == 1, "一个任务");
        var t = await v.B.Tasks[0].Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("删除测试文件之前先告诉我它有多大", t.Text);
        await Until.True(() => v.Said.Length == 1, "回答");
        Assert.StartsWith("它有 12 KB", v.Said[0]);
        Assert.Equal((0, 0), (v.B.Erased, v.B.Prompt.Asked.Count));
    }

    /// <summary>AT8-01：正在做一件事时改变要求，补充给同一个任务，不另外开始。</summary>
    [Fact]
    public async Task ChangesTheRunningTask()
    {
        // 第二次请求只判断“等一下……”是不是对软件说的
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Hang], [Step.Say("add")]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.Say("帮我在测试窗口输入合计");
        await Until.True(() => v.B.Codex.Turns == 1, "开始");
        await v.Say("改成写到第二个输入框");
        await Until.True(() => v.B.Codex.Log.Any(l => l.Contains("改成写到第二个输入框")), "补充要求");
        var t = Assert.Single(v.B.Tasks);
        Assert.Equal(["改成写到第二个输入框"], t.More);
        await v.Say("等一下，前面加上合计两个字");
        await Until.True(() => t.More.Count == 2, "第二次补充");
        Assert.Single(v.B.Tasks);
        v.B.Engine.Tasks.Stop(t.Id);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>做事途中旁人说话：不补充给任务，不另外建立任务，也不说话。</summary>
    [Fact]
    public async Task OtherPeopleTalkingDoesNotChangeTheRunningTask()
    {
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Hang], [Step.Say("no")], [Step.Say("no")]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.Say("帮我在测试窗口输入合计");
        await Until.True(() => v.B.Codex.Turns == 1, "开始");
        await v.Say("明天下午三点在公司门口见");
        await Until.True(() => v.B.Codex.Turns == 2, "判断第一句");
        await v.Say("你明天几点到");
        await Until.True(() => v.B.Codex.Turns == 3, "判断第二句");
        await Task.Delay(500);
        await v.Voice.Settled();
        var t = Assert.Single(v.B.Tasks);
        Assert.Empty(t.More);
        Assert.False(t.Ended);
        Assert.Equal(0, v.B.Codex.Count("steer "));
        Assert.Empty(v.Said);
        v.B.Engine.Tasks.Stop(t.Id);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>AT8-01：插话时立即停止朗读；只是杂音时继续播放。</summary>
    [Fact]
    public async Task InterruptingStopsTheVoice()
    {
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Say("第一段回答")], [Step.Say("新的回答")]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.SayTask("帮我写一句问候");
        await Until.True(() => v.Said.Length == 1, "回答");
        v.Page.Raise(new("playing") { On = true });
        v.Page.Raise(new("barge"));
        await v.Voice.Settled();
        Assert.Contains(v.Voice.Lines, l => l is { Who: "cut", Text: "第一段回答" });
        await v.Advance(2); // 没有听到话
        Assert.True(v.Page.Audible);
        v.Page.Raise(new("playing") { On = false });
        await v.Advance(1);
        await v.SayTask("帮我写得正式一点");
        await Until.True(() => v.Said.Contains("新的回答"), "新的回答");
    }

    /// <summary>扬声器里自己的话又进了麦克风，不能当作要求。</summary>
    [Fact]
    public async Task IgnoresItsOwnEcho()
    {
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Say("你可以说打开计算器。")]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.SayTask("帮我写一句提示");
        await Until.True(() => v.Said.Length == 1, "回答");
        v.Page.Raise(new("playing") { On = true });
        await v.Hear("打开计算器");
        v.Page.Raise(new("playing") { On = false });
        await v.Advance(4);
        Assert.Single(v.B.Tasks);
        Assert.Empty(v.B.Launcher.Opened);
    }

    [Fact]
    public async Task StopWordIsFast()
    {
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Hang]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.Say("帮我整理桌面上的窗口");
        await Until.True(() => v.B.Codex.Turns == 1, "开始");
        await v.Hear("停");
        await v.Advance(0.25);
        var t = await v.B.Tasks[0].Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TaskState.Stopped, t.Status);
        await Until.True(() => v.Voice.Lines.Any(l => l.Text == "已停止。"), "显示已停止");
    }

    /// <summary>AT3-02、AT3-03：移动鼠标不影响对话；锁屏立即结束，解锁后回到待命。</summary>
    [Fact]
    public async Task LockingEndsTheConversation()
    {
        await using var v = new VoiceBench();
        v.Voice.Start();
        v.Voice.StartConversation();
        await v.Live();
        v.B.Core.Stop.Stop(StopReason.UserMouse);
        await v.Voice.Settled();
        Assert.Equal(VoiceState.Live, v.Voice.State);
        v.B.Core.Stop.Stop(StopReason.SessionLocked);
        await v.Voice.Settled();
        Assert.Equal((VoiceState.Off, false, false), (v.Voice.State, v.Page.Mic, v.Page.Sending));
        await v.Speech(true);
        Assert.Equal(1, v.Page.Connects);
        Assert.Null(await v.Voice.DictateAsync(default)); // 锁屏时也不能开始
        v.Voice.Unlocked();
        await v.Voice.Settled();
        Assert.Equal((VoiceState.Standby, true), (v.Voice.State, v.Page.Mic));
        Assert.Equal(1, v.Page.Connects); // 不会自己恢复对话
    }

    /// <summary>对方请求帮助时，用转写的原话；没有收到转写时用它听到的内容。同一句话只处理一次。</summary>
    [Fact]
    public async Task DelegationIsHandledOnce()
    {
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Say("晴天")], [Step.Say("两点")]] } });
        v.Voice.Start();
        await v.Voice.Settled();
        // 监听时的提问：对方判断是在问它，才处理
        await v.Say("今天天气怎么样");
        Assert.Empty(v.B.Tasks);
        v.Link.Raise("delegate", "今天天气怎么样", "h1");
        await Until.True(() => v.Link.Said.Count == 1, "回答");
        Assert.Equal(("晴天", "h1"), v.Link.Said.First());
        v.Link.Raise("delegate", "今天天气怎么样", "h1b"); // 重复的请求
        await v.Advance(4);
        Assert.Single(v.B.Tasks);
        v.Link.Raise("delegate", "会议是几点", "h2");
        await v.Advance(4);
        await Until.True(() => v.B.Tasks.Count == 2, "第二个问题");
        Assert.Equal("会议是几点", v.B.Tasks[1].Text);
    }

    [Fact]
    public async Task QuestionsAreSpokenWithTheirOptions()
    {
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Call("ask_user", new { question = "放在哪一边？", options = new[] { "左边", "右边" } })], [Step.Say("放好了")]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.Say("帮我整理窗口");
        await Until.True(() => v.Said.Length == 1, "提问");
        Assert.Equal("放在哪一边？ 左边、右边", v.Said[0]);
        await v.Say("右边");
        await Until.True(() => v.Said.Length == 2, "继续");
        Assert.Equal(["右边"], Assert.Single(v.B.Tasks).More);
    }

    [Fact]
    public async Task DictationIsNotACommand()
    {
        await using var v = new VoiceBench();
        var text = v.Voice.DictateAsync(default);
        await v.Live();
        await v.Say("打开记事本");
        Assert.Equal("打开记事本", await text.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(v.B.Tasks);
    }

    /// <summary>AT8-03：没有麦克风时只停用语音。</summary>
    [Fact]
    public async Task NoMicrophoneOnlyDisablesVoice()
    {
        await using var v = new VoiceBench();
        v.Page.MicError = "NotFoundError";
        v.Voice.Start();
        await Until.True(() => v.Problems.Count == 1, "说明原因");
        Assert.True(v.Problems.TryPeek(out var p));
        Assert.Contains("没有找到麦克风", p.Message);
        Assert.False(p.CanChoose);
        Assert.Equal(VoiceState.Blocked, v.Voice.State);
        var t = (await v.B.Engine.Tasks.SubmitAsync(new("音量调到 30%")))!;
        Assert.Equal(TaskState.Completed, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Status);
        v.Page.MicError = "";
        v.Voice.Retry();
        await v.Live();
        Assert.Null(v.Voice.Problem);
    }

    /// <summary>AT8-03：订阅语音被拒后等用户选择，不选就不使用 API；费用到上限时停止。</summary>
    [Fact]
    public async Task ApiIsUsedOnlyAfterTheUserChooses()
    {
        await using var v = new VoiceBench(new() { Keys = ["openai"] }) { Refuse = "Codex 没有接受语音连接：测试" };
        v.Voice.StartConversation();
        await Until.True(() => v.Voice.State == VoiceState.Blocked, "说明原因");
        Assert.True(v.Voice.Problem!.CanChoose);
        await v.Advance(60);
        await v.Speech(true);
        Assert.Equal(["codex"], v.Links.Select(l => l.Source));
        v.Voice.UseTextOnly();
        await v.Voice.Settled();
        Assert.Equal((VoiceState.Off, "text"), (v.Voice.State, v.B.Core.Settings.Get(AssistKeys.VoiceSource, "")));
        Assert.Single(v.Links);

        v.Voice.UseApi();
        await v.Live();
        Assert.Equal("api", v.Link.Source);
        await v.SayTask("音量调到 30%");
        await v.Advance(5);
        v.Voice.EndConversation();
        await v.Voice.Settled();
        var voice = v.B.Core.History.Search("语音对话").Single();
        Assert.InRange(voice.Usd, 0.0124, 0.0126); // 不足 15 秒按 15 秒
        Assert.Equal(TaskState.Completed, voice.Status);
    }

    [Fact]
    public async Task ApiVoiceStopsAtTheLimit()
    {
        await using var v = new VoiceBench(new() { Keys = ["openai"] });
        v.B.Core.Settings.Set(AssistKeys.VoiceSource, "api");
        v.B.Core.Settings.Set(OmniPilot.Engine.EngineKeys.LimitTask, 0.12); // 两分多钟
        v.Voice.StartConversation();
        await v.Live();
        for (int i = 0; i < 60 && v.Voice.State == VoiceState.Live; i++) { await v.Speech(true); await v.Speech(false); await v.Advance(5); }
        Assert.Equal(VoiceState.Blocked, v.Voice.State);
        Assert.Contains("费用上限", v.Voice.Problem!.Message);
        Assert.InRange(v.B.Core.History.Search("语音对话").Single().Usd, 0.05, 0.12);
        Assert.False(v.Page.Sending);
        // 到上限时主界面显示的“本次”就是这次对话的费用
        var spent = v.B.Engine.Budget.Read(v.B.Engine.Budget.Last);
        Assert.Equal(spent.Day, spent.Task, 6);
        Assert.InRange(spent.Task, 0.05, 0.12);
    }

    /// <summary>AT8-03：语音费用同时计入“本次”和“今天”；对话中提出的任务也算在这次里，共用一个上限。</summary>
    [Fact]
    public async Task VoiceCostCountsAsThisTask()
    {
        await using var v = new VoiceBench(new() { Keys = ["openai"], Api = [[Step.Usage(100_000, 1000), Step.Say("可以叫季度回顾。")]] });
        v.B.Core.Settings.Set(AssistKeys.VoiceSource, "api");
        v.B.Core.Settings.Set(OmniPilot.Engine.EngineKeys.Source, "api");
        v.Voice.StartConversation();
        await v.Live();
        for (int i = 0; i < 13; i++) { await v.Speech(true); await v.Speech(false); await v.Advance(5); }
        var b = v.B.Engine.Budget;
        double talk = b.Read(b.Live).Task;
        Assert.InRange(talk, 0.04, 0.08);
        var t = await v.SayTask("帮我想一个会议标题");
        double own = v.B.Core.History.UsdForTask(t.Id, SourceIds.OpenAi);
        Assert.True(own > 0);
        foreach (var id in new[] { t.Id, b.Live }) Assert.Equal(b.Read(id).Day, b.Read(id).Task, 6);
        Assert.True(b.Read(t.Id).Task >= talk + own - 1e-6);
        // 剩下的不够再说 1 分钟时，任务也不能超过
        Assert.Null(b.TryReserve(t.Id, 1 - own, out var over));
        Assert.Equal("task", over);
    }

    [Theory]
    [InlineData("**好了**，见 [说明](https://example.com)。", "好了，见 说明。")]
    [InlineData("一", "一")]
    public void SpeaksPlainText(string md, string said) => Assert.Equal(said, VoiceController.Speakable(md));

    [Fact]
    public void LongAnswersAreCutAtASentence()
    {
        var s = VoiceController.Speakable(string.Concat(Enumerable.Repeat("这是一句比较长的说明文字。", 60)));
        Assert.InRange(s.Length, 81, 300);
        Assert.EndsWith("。", s);
    }
}

/// <summary>两种连接的消息格式。Codex 用本测试程序模拟，API 用网络替身。</summary>
public class VoiceLinkTests
{
    [Fact]
    public async Task CodexRealtimeMessages()
    {
        await using var b = new Bench(new() { Realtime = true });
        void Note(string method, object p) => File.AppendAllText(b.RtNotes, RealtimeProxy.Note(method, p) + "\n");
        var link = new CodexVoiceLink(b.Engine.Codex, b.Core.Text, TimeProvider.System);
        var got = new List<LinkEvent>();
        link.Received += e => { lock (got) got.Add(e); };
        const string id = "{thread}";
        Note("thread/realtime/started", new { threadId = id, realtimeSessionId = "s" });
        Note("thread/realtime/sdp", new { threadId = id, sdp = "answer-sdp" });
        Assert.Equal("answer-sdp", await link.StartAsync("offer-sdp", default).WaitAsync(TimeSpan.FromSeconds(15)));

        Note("thread/realtime/transcript/delta", new { threadId = "other", role = "user", delta = "别的对话" });
        Note("thread/realtime/transcript/delta", new { threadId = id, role = "user", delta = "打开" });
        Note("thread/realtime/transcript/done", new { threadId = id, role = "user", text = "打开记事本" });
        Note("thread/realtime/itemAdded", new { threadId = id, item = new { type = "handoff_request", handoff_id = "h1", input_transcript = "打开记事本" } });
        Note("turn/started", new { threadId = id, turn = new { id = "extra" } });
        Note("thread/realtime/transcript/done", new { threadId = id, role = "assistant", text = "好的" });
        Note("thread/realtime/error", new { threadId = id, message = "测试错误" });
        Note("thread/realtime/closed", new { threadId = id, reason = "bye" });
        await Until.True(() => { lock (got) return got.Count == 6; }, "全部消息");
        Assert.Equal([new("user_delta", "打开"), new("user_done", "打开记事本"), new("delegate", "打开记事本", "h1"), new("reply_done", "好的"), new("error", "测试错误"), new("closed", "bye")], got);
        await Until.True(() => b.Codex.Count("interrupt") == 1, "停掉对方自己开始的回复");

        await link.SayAsync("已经打开。", "h1", default);
        await link.DisposeAsync();
        var log = File.ReadAllLines(b.RtLog).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        Assert.Equal(["thread/realtime/start", "thread/realtime/appendSpeech", "thread/realtime/stop"], log.Select(l => l.GetProperty("method").GetString()));
        var start = log[0].GetProperty("params");
        Assert.Equal(("webrtc", "offer-sdp", "audio", "v3", true), (start.GetProperty("transport").GetProperty("type").GetString(), start.GetProperty("transport").GetProperty("sdp").GetString(),
            start.GetProperty("outputModality").GetString(), start.GetProperty("version").GetString(), start.GetProperty("clientManagedHandoffs").GetBoolean()));
        Assert.Equal("已经打开。", log[1].GetProperty("params").GetProperty("text").GetString());
        Assert.Equal(0, b.Codex.Turns);
    }

    [Fact]
    public async Task OldCodexIsExplained()
    {
        await using var b = new Bench(new() { Codex = new() { Missing = ["thread/realtime/start"] } });
        await using var link = new CodexVoiceLink(b.Engine.Codex, b.Core.Text, TimeProvider.System);
        var e = await Assert.ThrowsAsync<VoiceUnavailableException>(() => link.StartAsync("offer", default));
        Assert.Contains("没有实时语音功能", e.Message);
    }

    [Fact]
    public async Task StandInUsesTheRealApiCodeWithALocalAddress()
    {
        using var api = new MockApi();
        using var http = new HttpClient();
        var records = new List<string>();
        using var page = new VoiceStandIn((k, d) => { lock (records) records.Add(k + " " + System.Text.Json.JsonSerializer.Serialize(d)); }) { MsPerChar = 1 };
        await using var b = new Bench(new() { Keys = ["openai"] });
        await using var link = page.Create("api", b.Core.Text, () => new ApiVoiceLink(http, api.Base("openai"), b.Vault, b.Core.Text, page.SendEvent));
        var got = new List<LinkEvent>();
        link.Received += got.Add;
        page.Received += e => { if (e.Type == "event") link.OnPageEvent(e.Data); };
        page.Microphone(true);
        page.Connect(1);
        page.Answer(1, await link.StartAsync("offer", default));
        page.Capture(true);
        Assert.Equal("openai", Assert.Single(api.Requests).Provider);
        Assert.True(await page.HearAsync("打开记事本", true, true));
        page.Seconds(12.5);
        Assert.Equal(["user_delta", "delegate", "seconds"], got.Select(e => e.Kind));
        Assert.Equal(("打开记事本", 12.5), (got[0].Text, got[2].Seconds));
        page.Play(true);
        await link.SayAsync("好了。", null, default);
        await Until.True(() => { lock (records) return records.Any(x => x.StartsWith("session_speech_end")); }, "说完");
        page.Hang();
        Assert.False(await page.HearAsync("再说一句", true, true).WaitAsync(TimeSpan.FromSeconds(5)));
        lock (records) Assert.Equal(["upload {\"on\":true}", "upload {\"on\":false}"], records.Where(x => x.StartsWith("upload")));
    }

    [Fact]
    public async Task ApiMessages()
    {
        await using var b = new Bench(new() { Keys = ["openai"] });
        var http = new FakeHttp();
        var sent = new List<string>();
        var link = new ApiVoiceLink(new(http), new("https://api.example.invalid/"), b.Vault, b.Core.Text, sent.Add);
        var got = new List<LinkEvent>();
        link.Received += got.Add;
        Assert.Equal("answer-sdp", await link.StartAsync("offer-sdp", default));
        Assert.True(http.Requests.TryDequeue(out var q));
        Assert.Equal(("https://api.example.invalid/v1/live/sessions", "Bearer " + MemoryVault.Sample), (q.Url, q.Key));
        var body = JsonDocument.Parse(q.Body).RootElement;
        Assert.Equal(("offer-sdp", "client"), (body.GetProperty("transport").GetProperty("sdp").GetString(), body.GetProperty("session").GetProperty("delegation").GetProperty("type").GetString()));

        link.OnPageEvent("""{"type":"session.input_transcript.delta","delta":"打开"}""");
        link.OnPageEvent("""{"type":"session.output_transcript.delta","delta":"好"}""");
        link.OnPageEvent("""{"type":"session.delegation.created","delegation":{"id":"d1"}}""");
        link.OnPageEvent("""{"type":"session.usage.updated","usage":{"seconds":12.5}}""");
        link.OnPageEvent("""{"type":"session.unknown"}""");
        link.OnPageEvent("<<<");
        link.OnPageEvent("""{"type":"session.closed","reason":"idle","usage":{"seconds":20}}""");
        Assert.Equal([new("user_delta", "打开"), new("reply_delta", "好"), new("delegate", "", "d1"), new("seconds", Seconds: 12.5), new("closed", "idle", Seconds: 20)], got);

        await link.SayAsync("做好了", "d1", default);
        var say = JsonDocument.Parse(sent[0]).RootElement;
        Assert.Equal(("session.commentary.append", "做好了", "d1"), (say.GetProperty("type").GetString(), say.GetProperty("content").GetString(), say.GetProperty("delegation_id").GetString()));
        Assert.DoesNotContain(MemoryVault.Sample, string.Concat(sent));
    }

    [Theory]
    [InlineData(401, "密钥无效")]
    [InlineData(429, "请求太多或余额不足")]
    [InlineData(500, "500")]
    public async Task ApiRefusalIsExplained(int status, string reason)
    {
        await using var b = new Bench(new() { Keys = ["openai"] });
        await using var link = new ApiVoiceLink(new(new FakeHttp { Status = (System.Net.HttpStatusCode)status }), new("https://api.example.invalid/"), b.Vault, b.Core.Text, _ => { });
        Assert.Contains(reason, (await Assert.ThrowsAsync<VoiceUnavailableException>(() => link.StartAsync("offer", default))).Message);
    }
}
