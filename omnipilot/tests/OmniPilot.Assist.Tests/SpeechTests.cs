using System.Diagnostics;
using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;
using Xunit.Abstractions;

namespace OmniPilot.Assist.Tests;

/// <summary>第 16 条：用语音回答。朗读用替身，不发出真实声音。</summary>
public class SpeechTests(ITestOutputHelper output)
{
    private static VoiceBench Answers(params string[] answers) => new(new() { Codex = new() { Turns = [.. answers.Select(a => new[] { Step.Say(a) })] } });

    /// <summary>用文字提出要求，等它结束，并等语音模块处理完。</summary>
    private static async Task<EngineTask> Ask(VoiceBench v, UserRequest q)
    {
        var t = (await v.B.Engine.Tasks.SubmitAsync(q))!;
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        await Quiet(v);
        return t;
    }
    private static Task<EngineTask> Ask(VoiceBench v, string text) => Ask(v, new UserRequest(text));
    private static async Task Quiet(VoiceBench v) { for (int i = 0; i < 3; i++) { await v.Voice.Settled(); await Task.Delay(20); } }

    /// <summary>没有对话时由 Windows 朗读，每个回答一次，不连接语音服务，也不用 API。</summary>
    [Fact]
    public async Task TypedQuestionsAreReadOnce()
    {
        await using var v = Answers("缓存就是放在**近处**的内容。", "The capital is Canberra.");
        v.Voice.Start();
        await Ask(v, "什么是缓存");
        await Ask(v, "what is the capital of Australia");
        await Quiet(v);
        Assert.Equal(["缓存就是放在近处的内容。", "The capital is Canberra."], v.Speaker.Said);
        Assert.Equal((0, 0), (v.Page.Connects, v.B.Api.Requests.Count));
        Assert.False(v.B.Floater.Speaking);
        Assert.Equal(VoiceState.Standby, v.Voice.State);
    }

    /// <summary>没有麦克风、没有 WebView2、选了“只用文字”时都能朗读。</summary>
    [Theory]
    [InlineData("NotFoundError", "codex")]
    [InlineData("NoWebView2", "codex")]
    [InlineData("", "text")]
    public async Task WorksWithoutVoiceInput(string micError, string source)
    {
        await using var v = Answers("缓存就是放在近处的内容。");
        v.B.Core.Settings.Set(AssistKeys.VoiceSource, source);
        v.Page.MicError = micError;
        v.Voice.Start();
        await Ask(v, "什么是缓存");
        Assert.Equal("缓存就是放在近处的内容。", Assert.Single(v.Speaker.Said));
        Assert.Equal(source, v.B.Core.Settings.Get(AssistKeys.VoiceSource, ""));
        Assert.Equal((micError == "NotFoundError", 0), (v.B.Floater.NoMicrophone, v.Page.Connects));
    }

    /// <summary>单纯的操作只在浮标上显示；操作之外还想知道结果的要读。</summary>
    [Fact]
    public async Task PlainOperationsAreNotRead()
    {
        await using var v = new VoiceBench();
        var t = await Ask(v, "音量调低");
        Assert.True(t.Direct);
        Assert.Empty(v.Speaker.Said);
        foreach (var (text, answer) in new[] { ("打开记事本", false), ("把窗口最大化", false), ("能不能帮我打开计算器？", false), ("打开计算器算 12 乘 3，告诉我是多少", true), ("帮我总结这个网页", true), ("open the report and tell me the total", true) })
            Assert.Equal((text, answer), (text, !IntentRules.AsksOperation(text) || IntentRules.WantsAnswer(text)));
    }

    /// <summary>提问时模型想操作电脑，被拒绝后给出了回答：读出回答，不读“没有完成”。</summary>
    [Fact]
    public async Task AnswersAfterARefusedOperationAreRead()
    {
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Call("act", new { action = "click", x = 5, y = 5 }), Step.EndBatch, Step.Say("按 Ctrl 加 S 就能保存。")]] } });
        v.Voice.Start();
        var t = await Ask(v, "怎么保存这个文件？");
        Assert.Equal(TaskState.Completed, t.Status);
        Assert.Equal("按 Ctrl 加 S 就能保存。", Assert.Single(v.Speaker.Said));
    }

    /// <summary>没有完成的原因和软件要问的问题也读出来；选了以后不再读。</summary>
    [Fact]
    public async Task ReasonsAndQuestionsAreRead()
    {
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Say("已经打开了。")], [Step.Call("ask_user", new { question = "放在哪一边？", options = new[] { "左边", "右边" } })], [Step.Say("好的，放在左边比较好，因为右边有笔记。")]] } });
        var t = await Ask(v, "帮我打开没有这个软件的窗口");
        Assert.Equal(TaskState.Unfinished, t.Status);
        Assert.StartsWith("没有完成：", Assert.Single(v.Speaker.Said));

        v.Speaker.Long = true;
        var q = (await v.B.Engine.Tasks.SubmitAsync(new("记事本放在哪一边比较好")))!;
        await Until.True(() => v.Speaker.Said.Count == 2, "读出问题");
        Assert.Equal("放在哪一边？ 左边、右边", v.Speaker.Said.Last());
        q.Options[0].Choose();
        await Until.True(() => v.Speaker.Stopped == 1, "回答后不再读问题");
        await q.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        await Until.True(() => v.Speaker.Said.Count == 3, "读出结果");
        Assert.StartsWith("好的，放在左边比较好", v.Speaker.Said.Last());
    }

    /// <summary>说的是一件事的名称：读出答案。要求操作而只有回答时，先读回答，再说明没有操作；答案很长也要说明。</summary>
    [Fact]
    public async Task AnswersAreReadEvenWithoutAnAction()
    {
        var steps = string.Concat(Enumerable.Repeat("先打开官方网站，再下载对应的版本。", 30));
        await using var v = Answers("先打开官方网站，再下载。", "没有找到它。请告诉我在哪个文件夹", steps, "已经完成。");
        Assert.Equal(TaskState.Completed, (await Ask(v, "安装 Python 的步骤")).Status);
        Assert.Equal(TaskState.Unfinished, (await Ask(v, "打开没有这个名字的软件")).Status);
        Assert.True((await Ask(v, "打开另一个没有的软件")).AnswerOnly);
        Assert.Equal(TaskState.Unfinished, (await Ask(v, "在记事本里写：明天开会")).Status);
        var said = v.Speaker.Said.ToList();
        Assert.Equal(4, said.Count);
        Assert.Equal("先打开官方网站，再下载。", said[0]);
        Assert.Equal("没有找到它。请告诉我在哪个文件夹。这里只有回答，没有操作电脑。", said[1]);
        Assert.StartsWith("先打开官方网站", said[2]);
        Assert.EndsWith("全文在主界面。这里只有回答，没有操作电脑。", said[2]);
        Assert.StartsWith("没有完成：", said[3]);
    }

    /// <summary>用户自己打开的翻译、解题、检索窗口和任务清单的后台任务不自动朗读；模型从对话转到后台的要读。</summary>
    [Fact]
    public async Task WindowsTheUserUsesAreNotRead()
    {
        await using var v = Answers("译文", "后台的方案");
        await Ask(v, new UserRequest("翻译这句话") { Standalone = true });
        await Ask(v, new UserRequest("写一份方案") { Background = true });
        Assert.Empty(v.Speaker.Said);
    }

    [Fact]
    public async Task DelegatedWorkIsRead()
    {
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[Step.Call("use_strong_model", new { task = "分析两种做法" }), Step.Say("已经在后台分析。")], [Step.Say("第一种更好。")]] } });
        await Ask(v, "比较一下这两种做法");
        await Until.True(() => v.Speaker.Said.Contains("第一种更好。"), "读出后台的结果：" + string.Join(" / ", v.Speaker.Said));
    }

    /// <summary>停止按钮、连按两次 Esc、锁屏、按住说话、新的要求都要在 1 秒内安静；移动鼠标不影响。</summary>
    [Theory]
    [InlineData("button")] [InlineData("esc")] [InlineData("lock")] [InlineData("hold")] [InlineData("talk")] [InlineData("new")]
    public async Task SilentWithinASecond(string how)
    {
        await using var v = Answers("很长的回答。", "新的回答。");
        v.Speaker.Long = true;
        v.Voice.Start();
        await Ask(v, "什么是缓存");
        await Until.True(() => v.B.Floater.Speaking, "开始读");
        v.B.Core.Stop.Stop(StopReason.UserMouse);
        await Quiet(v);
        Assert.Equal(0, v.Speaker.Stopped);

        var sw = Stopwatch.StartNew();
        switch (how)
        {
            case "button": v.B.Core.Stop.Stop(StopReason.StopButton); break;
            case "esc": v.B.Core.Stop.Stop(StopReason.EscTwice); break;
            case "lock": v.B.Core.Stop.Stop(StopReason.SessionLocked); break;
            case "hold": v.Voice.Press(); break;
            case "talk": v.Voice.Toggle(); break;
            default: _ = v.B.Engine.Tasks.SubmitAsync(new("什么是内存")); break;
        }
        await Until.True(() => v.Speaker.Stopped == 1, "安静", 1000);
        output.WriteLine($"{how}：{sw.ElapsedMilliseconds} 毫秒");
        if (how is not "new") { await Until.True(() => !v.B.Floater.Speaking, "浮标"); Assert.Single(v.Speaker.Said); }
        if (how == "lock")
        {
            await Ask(v, "什么是内存");
            Assert.Single(v.Speaker.Said); // 锁屏后完成的结果也不出声
        }
    }

    /// <summary>自己朗读的声音被麦克风听到：不连接，不执行；读完 1 秒以后，用户说话照常响应。</summary>
    [Fact]
    public async Task ItsOwnVoiceIsNotHeardAsACommand()
    {
        await using var v = Answers("请说打开计算器，然后说确认。");
        v.Speaker.Long = true;
        v.Voice.Start();
        await Ask(v, "怎么打开计算器");
        await Until.True(() => v.B.Floater.Speaking, "开始读");
        await v.Speech(true);
        await v.Advance(1);
        await v.Speech(false);
        v.B.Core.Stop.Stop(StopReason.StopButton);
        await v.Voice.Settled();
        await v.Speech(true); // 扬声器的余音
        await v.Speech(false);
        Assert.Equal((0, VoiceState.Standby), (v.Page.Connects, v.Voice.State));
        Assert.Empty(v.B.Launcher.Opened);
        await v.Advance(1.5);
        await v.SayTask("打开计算器");
        await Until.True(() => v.B.Launcher.Opened.Contains("app:计算器"), "用户自己说的有效");
    }

    /// <summary>正在对话时由对话说出来，两边不会重复；接通前的结果等接通后再说；接不通就由 Windows 朗读。</summary>
    [Fact]
    public async Task AConversationSpeaksInstead()
    {
        await using var v = Answers("缓存就是放在近处的内容。");
        v.Voice.StartConversation();
        await v.Live();
        await Ask(v, "什么是缓存");
        await Until.True(() => v.Said.Length == 1, "对话说出来");
        Assert.Equal("缓存就是放在近处的内容。", v.Said[0]);
        Assert.Empty(v.Speaker.Said);
    }

    [Fact]
    public async Task ARefusedConversationFallsBack()
    {
        await using var v = Answers("缓存就是放在近处的内容。");
        v.Refuse = "额度已用完";
        v.Voice.StartConversation();
        await Until.True(() => v.Voice.State == VoiceState.Blocked, "被拒绝");
        await Ask(v, "什么是缓存");
        Assert.Single(v.Speaker.Said);
        Assert.Empty(v.B.Api.Requests); // 不会为了朗读改用 API
    }

    /// <summary>旁人说话引起的连接平时不出声；要读文字要求的结果时出声，读完恢复不出声。</summary>
    [Fact]
    public async Task ABystanderConnectionSpeaksOnlyTheResult()
    {
        await using var v = Answers("缓存就是放在近处的内容。");
        v.Voice.Start();
        await Until.True(() => v.Voice.State == VoiceState.Standby, "待命");
        await v.Speech(true);
        await v.Live();
        await v.Speech(false);
        Assert.False(v.Page.Audible);
        await Ask(v, "什么是缓存");
        await Until.True(() => v.Said.Length == 1 && v.Page.Audible, "说出结果");
        v.Page.Raise(new("playing") { On = true });
        v.Page.Raise(new("playing") { On = false });
        await v.Voice.Settled();
        Assert.False(v.Page.Audible);
    }

    /// <summary>对话结束以后才得到的结果，由 Windows 朗读一次。</summary>
    [Fact]
    public async Task AResultAfterTheConversationIsReadLocally()
    {
        var gate = Step.Wait(1500);
        await using var v = new VoiceBench(new() { Codex = new() { Turns = [[gate, Step.Say("可以叫季度回顾。")]] } });
        v.Voice.StartConversation();
        await v.Live();
        await v.Say("帮我想一个会议标题");
        await Until.True(() => v.B.Tasks.Count == 1, "任务");
        v.Voice.EndConversation();
        await v.B.Tasks[0].Completion.WaitAsync(TimeSpan.FromSeconds(15));
        await Until.True(() => v.Speaker.Said.Count == 1, "朗读");
        await Quiet(v);
        Assert.Equal(["可以叫季度回顾。"], v.Speaker.Said);
        Assert.Empty(v.Said);
    }

    [Fact]
    public async Task CanBeTurnedOff()
    {
        await using var v = Answers("缓存就是放在近处的内容。", "对话中的回答。");
        v.B.Core.Settings.Set(AssistKeys.SpeakAnswers, false);
        await Ask(v, "什么是缓存");
        Assert.Empty(v.Speaker.Said);
        v.Voice.StartConversation();
        await v.Live();
        await v.SayTask("帮我想一个标题"); // 在对话中说的，仍然用对话回答
        await Until.True(() => v.Said.Contains("对话中的回答。"), "对话回答");
    }

    /// <summary>不能朗读时文字照常，只说明一次。</summary>
    [Theory]
    [InlineData(SpeakEnd.NoDevice, "没有找到可用的扬声器")]
    [InlineData(SpeakEnd.NoVoice, "没有安装中文朗读语音")]
    public async Task ExplainsOnceWhenItCannotSpeak(SpeakEnd end, string reason)
    {
        await using var v = Answers("第一个回答。", "第二个回答。");
        v.Speaker.End = end;
        Assert.Equal(TaskState.Completed, (await Ask(v, "什么是缓存")).Status);
        await Until.True(() => v.B.Notices.Shown.Count == 1, "说明");
        Assert.Equal(TaskState.Completed, (await Ask(v, "什么是内存")).Status);
        Assert.Contains(reason, Assert.Single(v.B.Notices.Shown).Text);

    }

    [Theory]
    [InlineData("# 结论\n\n- **第一**，先做\n- 第二，再查 https://example.com/a?b=1", "结论。第一，先做。第二，再查")]
    [InlineData("|名称|数量|\n|---|---|\n|苹果|3|", "名称，数量。 苹果，3。")]
    [InlineData("**通分：**12 是公分母", "通分：12 是公分母")]
    [InlineData("```\nx = 1\n```", "全文在主界面。")]
    public void ReadsWithoutSymbols(string md, string said) => Assert.Equal(said, VoiceController.Speakable(md, "全文在主界面。"));

    [Fact]
    public void LongAnswersSayWhereTheRestIs()
    {
        var s = VoiceController.Speakable(string.Concat(Enumerable.Repeat("这是一句比较长的说明文字。", 60)), "全文在主界面。");
        Assert.InRange(s.Length, 88, 310);
        Assert.EndsWith("。全文在主界面。", s);
    }

    /// <summary>真的使用 Windows 朗读，声音写到内存，不从扬声器出来。这台电脑没有对应语音时要明确返回 NoVoice。</summary>
    [Theory]
    [InlineData("这是一次朗读检查。")]
    [InlineData("This is a speech check.")]
    public async Task WindowsSpeechWritesSound(string text)
    {
        object? memory = null;
        var made = new Thread(() => memory = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpMemoryStream", true)!));
        made.Start();
        made.Join();
        using var s = new WindowsSpeaker(memory!);
        var end = await s.SpeakAsync(text, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        int bytes = ((byte[])((dynamic)memory!).GetData()).Length;
        output.WriteLine($"{text} → {end}，{bytes} 字节");
        if (end == SpeakEnd.Finished) Assert.True(bytes > 1000); else Assert.Equal(SpeakEnd.NoVoice, end);
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        Assert.Equal(SpeakEnd.Stopped, await s.SpeakAsync(text, stopped.Token).WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
