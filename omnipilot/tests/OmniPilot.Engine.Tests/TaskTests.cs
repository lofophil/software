using System.Diagnostics;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;
using static OmniPilot.Engine.Tests.Bench;

namespace OmniPilot.Engine.Tests;

public class DirectTaskTests
{
    [Fact]
    public async Task VolumeRunsWithoutAnyModelRequest()
    {
        await using var b = new Bench(new() { Permission = PermissionMode.AskEach, Keys = ["openai"] });
        var t = await b.Run("音量调到70%");
        Assert.Equal(TaskState.Completed, t.Status);
        Assert.Equal(70, b.Volume.Level);
        Assert.Empty(b.Prompt.Asked); // D1=A：固定操作不再确认
        Assert.Equal((0, 0, 0), (b.Codex.Turns, b.Claude.Turns, b.Api.Requests.Count));
        Assert.Equal("direct", b.Core.History.Get(t.Id)!.Origin);
    }

    [Fact]
    public async Task ShutDownAlwaysAsks()
    {
        await using var b = new Bench();
        Assert.Equal(TaskState.Unfinished, (await b.Run("关机")).Status);
        Assert.Empty(b.Power.Calls);
        b.Prompt.Answer = ConfirmAnswer.Approved;
        Assert.Equal(TaskState.Completed, (await b.Run("重启电脑")).Status);
        Assert.Equal(["restart"], b.Power.Calls);
        Assert.All(b.Prompt.Asked, r => Assert.True(r.Danger));
        Assert.Equal(0, b.Codex.Turns);
    }

    [Fact]
    public async Task ViewOnlyBlocksFixedCommands()
    {
        await using var b = new Bench(new() { Permission = PermissionMode.ViewOnly });
        var t = await b.Run("音量调到70%");
        Assert.Equal((TaskState.Unfinished, 40), (t.Status, b.Volume.Level));
        Assert.Contains("只看不动", t.Note);
    }

    [Fact]
    public async Task SameNamesWaitForAChoice()
    {
        await using var b = new Bench();
        var t = (await b.Submit("打开报告"))!;
        await Until.Paused(t);
        Assert.Equal(2, t.Options.Count);
        Assert.Empty(b.Launcher.Opened);
        b.Engine.Tasks.Stop(t.Id);
        Assert.Equal(TaskState.Stopped, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(5))).Status);
    }

    [Fact]
    public async Task OneUtteranceRunsOnce()
    {
        await using var b = new Bench();
        var first = await b.Submit("声音大一点", InputChannel.Voice, "u1");
        var second = await b.Submit("声音大一点", InputChannel.Voice, "u1");
        await first!.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(first, second);
        Assert.Equal(50, b.Volume.Level);
    }
}

public class ModelTaskTests
{
    private static MockScript Turns(params MockStep[][] turns) => new() { Turns = turns };

    [Fact]
    public async Task FirstActionRunsBeforeTheRestArrives()
    {
        await using var b = new Bench(new() { Codex = Turns([Probe(1), Step.Wait(1500), Probe(2), Step.EndBatch, FinishStep()]) });
        var t = await b.Run("帮我把桌面整理好");
        Assert.Equal(TaskState.Completed, t.Status);
        var p = b.Probes.ToArray();
        Assert.Equal([1, 2], b.Done);
        Assert.True(p[1].At - p[0].At > 1200, $"两个动作只隔 {p[1].At - p[0].At} 毫秒，第一个动作等到了后面的内容");
    }

    [Fact]
    public async Task FailedActionStopsTheRestOfTheBatch()
    {
        await using var b = new Bench(new() { Codex = Turns([Probe(1, true), Probe(2), Step.EndBatch, Probe(3), Step.EndBatch, FinishStep()]) });
        Assert.Equal(TaskState.Completed, (await b.Run("帮我把桌面整理好")).Status);
        Assert.Equal([1, 3], b.Done);
    }

    [Fact]
    public async Task ActionsWithoutCheckedResultAreNotCompleted()
    {
        await using var b = new Bench(new() { Codex = Turns([Probe(1), Step.EndBatch, Step.Say("已经做好了")], [Step.Say("真的做好了")]) });
        var t = await b.Run("帮我把桌面整理好");
        Assert.Equal(TaskState.Unfinished, t.Status);
        Assert.Equal(2, b.Codex.Turns); // 只提醒一次
    }

    [Fact]
    public async Task ClaimWithoutActionIsNotCompleted()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Say("已经帮你发送了邮件。")]) });
        Assert.Equal(TaskState.Unfinished, (await b.Run("发送这封邮件")).Status);
    }

    /// <summary>提问时模型想操作，被拒绝后给出了回答：回答就是用户要的，算完成，并且要读出来。</summary>
    [Theory]
    [InlineData("怎么保存这个文件？", "点左上角。")]
    [InlineData("截图快捷键", "Win+Shift+S")]
    [InlineData("今天天气怎么样？", "不能实时查询。")]
    public async Task QuestionsCannotOperate(string text, string said)
    {
        await using var b = new Bench(new() { Codex = Turns([Probe(1), Step.EndBatch, Step.Say(said)]) });
        var t = await b.Run(text);
        Assert.Equal((TaskState.Completed, said, true, ""), (t.Status, t.Answer, t.HasAnswer, t.Note));
        Assert.Empty(b.Done);
    }

    /// <summary>被拒绝以后没有回答，或只说“已经做了”：不能算完成。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("好的。")]
    [InlineData("已经帮你保存了。")]
    public async Task RefusedQuestionsWithoutAnAnswerAreNotCompleted(string said)
    {
        await using var b = new Bench(new() { Codex = Turns(said.Length > 0 ? [Probe(1), Step.EndBatch, Step.Say(said)] : [Probe(1), Step.EndBatch]) });
        await Unfinished(b, await b.Run("怎么保存这个文件？"), "提问");
        Assert.Empty(b.Done);
    }

    /// <summary>语音中还不能确定时请求操作被拒绝，后来判断是提问并回答了：同样算完成。</summary>
    [Fact]
    public async Task VoiceJudgedAsAQuestionIsAnswered()
    {
        await using var b = new Bench(new() { Codex = Turns([Probe(1), Step.EndBatch, Step.Call("confirm_command", new { is_command = false, is_question = true }), Step.EndBatch, Step.Say("可以放在左边。")]) });
        var t = await b.Run("记事本那个事情", InputChannel.Voice);
        Assert.Equal((TaskState.Completed, "可以放在左边。"), (t.Status, t.Answer));
        Assert.Empty(b.Done);
    }

    private static async Task Unfinished(Bench b, EngineTask t, string reason)
    {
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TaskState.Unfinished, t.Status);
        Assert.Contains(reason, t.Note);
        var h = b.Core.History.Get(t.Id)!;
        Assert.Equal(TaskState.Unfinished, h.Status);
        Assert.Contains(reason, h.ResultMd);
    }

    [Theory]
    [InlineData("在记事本里写：今天三点开会", "已经完成")]
    [InlineData("打开 omni-test-note.txt", "好的")]
    [InlineData("把这份报告移到归档文件夹里", "")]
    public async Task OperationWithoutAnyActionIsNotCompleted(string text, string said)
    {
        await using var b = new Bench(new() { Codex = Turns(said.Length > 0 ? [Step.Say(said)] : []) });
        await Unfinished(b, await b.Run(text), "没有实际执行操作");
    }

    /// <summary>说的是一件事的名称：给出回答就是完成。</summary>
    [Theory]
    [InlineData("安装 Python 的步骤")]
    [InlineData("截图快捷键")]
    [InlineData("播放量最高的视频")]
    [InlineData("install python steps")]
    public async Task NamesOfThingsAreAnswered(string text)
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Say("先打开官方网站，再下载。安装完成后重启。")]) });
        var t = await b.Run(text);
        Assert.Equal((TaskState.Completed, true, ""), (t.Status, t.HasAnswer, t.Note));
    }

    /// <summary>要求操作，模型没有操作但回答了：不算完成，回答也不能丢，历史中先写回答再说明。</summary>
    [Theory]
    [InlineData("打开 omni-test-note.txt")]
    [InlineData("Chrome 截图")]
    public async Task AnswerWithoutActionIsKept(string text)
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Say("没有找到它。请告诉我在哪个文件夹。")]) });
        var t = await b.Run(text);
        Assert.Equal((TaskState.Unfinished, true, true, "没有找到它。请告诉我在哪个文件夹。"), (t.Status, t.AnswerOnly, t.HasAnswer, t.Answer));
        Assert.Contains("没有操作电脑", t.Note);
        Assert.Equal(t.Answer + "\n\n" + t.Note, b.Core.History.Get(t.Id)!.ResultMd);
    }

    /// <summary>AT2-04：没有操作，只说“已经完成”，任何说法都不能显示“已完成”。</summary>
    [Theory]
    [InlineData("在记事本写一句读书会改期", "已经完成。")]
    [InlineData("点替身测试窗口的“点击我”", "已经完成。")]
    [InlineData("记事本里写上读书会改到周三", "已经写好了。")]
    [InlineData("勾选替身测试窗口的选项甲", "已经完成。")]
    [InlineData("在记事本里写：明天开会", "已经完成。")]
    [InlineData("那个窗口弄大些", "弄好了")]
    [InlineData("第一个选项", "已经帮你选中了。")]
    [InlineData("读书会改到周三", "好的。")]
    [InlineData("the second checkbox", "Done, I ticked it.")]
    [InlineData("第一个选项", "已经帮你选中了。还需要别的吗？")]
    [InlineData("查找并替换所有的错字", "已经完成。")]
    [InlineData("看看邮件并回复他", "已经完成。")]
    [InlineData("check the box", "Done.")]
    [InlineData("find and replace foo with bar", "Done.")]
    [InlineData("在记事本里写：明天开会", "已经写好了。内容是明天开会。")]
    public async Task ClaimsAreNeverCompleted(string text, string said)
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Say(said)]) });
        var t = await b.Run(text);
        await Unfinished(b, t, "没有实际执行操作");
        Assert.False(t.AnswerOnly);
    }

    /// <summary>只要一段文字：内容里有“完成”等词也算完成，并给出回答。</summary>
    [Theory]
    [InlineData("会议纪要范文", "会议决定：方案已经修改完成。下次会议在周三。")]
    [InlineData("英文请假邮件", "Dear Mr. Li, I have finished my work. Thank you.")]
    [InlineData("英文请假邮件", "Dear Ms Li, I have finished my work and would like to take Friday off.")]
    [InlineData("帮我安排一下周末", "周六爬山，周日看书。已经安排好了。")]
    public async Task TextsThatMentionFinishedWorkAreAnswers(string text, string said)
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Say(said)]) });
        var t = await b.Run(text);
        Assert.Equal((TaskState.Completed, true, said, ""), (t.Status, t.HasAnswer, t.Answer, t.Note));
    }

    /// <summary>原话说到了屏幕上的东西，回答除了“已经做了”还有别的：先给出回答，但不算完成。</summary>
    [Fact]
    public async Task ClaimsAboutTheScreenAreShownButNotCompleted()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Say("已经帮你选中了。现在显示的是第二页。")]) });
        var t = await b.Run("第一个选项");
        Assert.Equal((TaskState.Unfinished, true), (t.Status, t.AnswerOnly));
    }

    [Theory]
    [InlineData("你好")]
    [InlineData("Python 列表推导式")]
    public async Task OtherWordsWithAnAnswerAreCompleted(string text)
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Say("你好！有什么可以帮你？")]) });
        Assert.Equal(TaskState.Completed, (await b.Run(text)).Status);
    }

    [Fact]
    public async Task ViewOnlyRefusalIsNotCompleted()
    {
        await using var b = new Bench(new() { Permission = PermissionMode.ViewOnly, Codex = Turns([Probe(1), Step.EndBatch, Probe(2), Step.EndBatch, Step.Say("已经写好了")]) });
        await Unfinished(b, await b.Run("在记事本里写：今天三点开会"), "只看不动");
        Assert.Empty(b.Done);
    }

    [Fact]
    public async Task DeniedActionIsNotCompletedEvenWithFinish()
    {
        await using var b = new Bench(new() { Permission = PermissionMode.AskEach, Codex = Turns([Probe(1), Step.EndBatch, FinishStep()]) });
        await Unfinished(b, await b.Run("在记事本里写：今天三点开会"), "没有同意");
        Assert.Empty(b.Done);
    }

    [Fact]
    public async Task FinishWithoutActionIsNotCompleted()
    {
        await using var b = new Bench(new() { Codex = Turns([FinishStep()]) });
        await Unfinished(b, await b.Run("打开 omni-test-note.txt"), "没有实际执行操作");
    }

    [Fact]
    public async Task ActionThatDidNotWorkIsNotCompleted()
    {
        await using var b = new Bench(new() { Codex = Turns([Probe(1, true), Step.EndBatch, FinishStep()]) });
        await Unfinished(b, await b.Run("把这份报告移到归档文件夹里"), "检查");
    }

    [Theory]
    [InlineData("现在几点了？")]
    [InlineData("把这段话翻译成英文：打开窗口")]
    [InlineData("总结这篇文章")]
    [InlineData("明天天气")]
    public async Task AnswersAreStillCompleted(string text)
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Say("已经打开了三个窗口")]) });
        Assert.Equal(TaskState.Completed, (await b.Run(text)).Status);
    }

    [Theory]
    [InlineData("在记事本里写：今天开会吗？", "command")]
    [InlineData("在计算器里点 5", "command")]
    [InlineData("明天天气", "command")]
    [InlineData("谢谢", "question")]
    public async Task TypedWordsAreNeverUnsure(string text, string kind)
    {
        await using var b = new Bench();
        await b.Run(text);
        var sent = b.Codex.Log.Single(l => l.StartsWith("turn "));
        Assert.Contains("kind=\\\"" + kind + "\\\"", sent);
        Assert.DoesNotContain("unsure", sent);
    }

    [Fact]
    public async Task VoiceSessionCannotCompleteAnOperationByTalking()
    {
        await using var b = new Bench();
        var t = b.Engine.Tasks.BeginExternal(new("帮我打开微信") { Channel = InputChannel.Voice }, SourceIds.Codex)!;
        b.Engine.Tasks.EndExternal(t, "已经打开了");
        await Unfinished(b, t, "没有实际执行操作");
        var q = b.Engine.Tasks.BeginExternal(new("这个窗口是什么？") { Channel = InputChannel.Voice }, SourceIds.Codex)!;
        b.Engine.Tasks.EndExternal(q, "这是记事本");
        Assert.Equal(TaskState.Completed, q.Status);
    }

    [Fact]
    public async Task ChatterIsIgnoredWithoutARequest()
    {
        await using var b = new Bench();
        Assert.Null(await b.Submit("他昨天打开了一家店", InputChannel.Voice));
        Assert.Null(await b.Submit("我不想打开微信", InputChannel.Voice));
        Assert.Equal(0, b.Codex.Turns);
        Assert.Empty(b.Core.History.Search(""));
    }

    [Fact]
    public async Task UnsureVoiceNeedsConfirmationThatItIsACommand()
    {
        await using var b = new Bench(new() { Codex = Turns(
            [Probe(1), Step.EndBatch, Step.Call("confirm_command", new { is_command = false })],
            [Step.Call("confirm_command", new { is_command = true }), Step.EndBatch, Probe(2), Step.EndBatch, FinishStep()]) });
        var ignored = await b.Run("明天下午三点在公司门口见", InputChannel.Voice);
        Assert.Empty(b.Done);
        Assert.Null(b.Core.History.Get(ignored.Id)); // 不是命令，也不留在历史中
        Assert.Equal(TaskState.Completed, (await b.Run("这个窗口有点小弄大些", InputChannel.Voice)).Status);
        Assert.Equal([2], b.Done);
    }

    /// <summary>旁人说“关上门”之类的话：没有任务时要先确认是命令，确认之前不能操作；不是命令就不留下记录。</summary>
    [Theory]
    [InlineData("把窗户关上")]
    [InlineData("关上门")]
    [InlineData("把灯打开")]
    [InlineData("帮我把快递拿进来")]
    public async Task HouseholdWordsAreConfirmedFirst(string heard)
    {
        await using var b = new Bench(new() { Codex = Turns([Probe(1), Step.EndBatch, Step.Call("confirm_command", new { is_command = false })]) });
        var t = await b.Run(heard, InputChannel.Voice);
        Assert.Empty(b.Done);
        Assert.Null(b.Core.History.Get(t.Id));
        Assert.Empty(b.Engine.Tasks.Recent);
    }

    [Fact]
    public async Task StopInterruptsAtOnce()
    {
        await using var b = new Bench(new() { Codex = Turns([Probe(1), Step.EndBatch, Step.Hang]) });
        var t = (await b.Submit("帮我把桌面整理好"))!;
        await Until.True(() => b.Codex.Count("result probe") == 1, "第一个动作");
        var sw = Stopwatch.StartNew();
        b.Core.Stop.Stop(StopReason.StopButton);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TaskState.Stopped, t.Status);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"用了 {sw.ElapsedMilliseconds} 毫秒");
        await Until.True(() => b.Codex.Count("interrupt") == 1, "turn/interrupt");
        Assert.False(b.Core.StopControl.Operating);
    }

    /// <summary>点停止后马上说新的要求：旧任务还在收尾，也要作为新任务处理，不能并进旧任务一起丢掉。用 Readable 让收尾停在半路，不靠碰运气。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WordsRightAfterStopStartANewTask(bool paused)
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Say("今天"), paused ? Step.Fail("unauthorized") : Step.Hang], [Step.Say("明天没有安排")]) });
        using var ending = new ManualResetEventSlim();
        using var end = new ManualResetEventSlim();
        try
        {
            var first = (await b.Engine.Tasks.SubmitAsync(new("说说今天的安排") { Readable = s => { ending.Set(); end.Wait(10000); return s; } }))!;
            await Until.True(() => first.Raw == "今天" && (!paused || first.Status == TaskState.Paused), "第一个任务的回答");
            _ = Task.Run(() => b.Engine.Tasks.Stop(first.Id)); // 收尾可能就在调用停止的线程上进行
            await Until.True(() => ending.IsSet, "开始收尾");
            var second = (await b.Submit("说说明天的安排"))!;
            Assert.NotSame(first, second);
            Assert.Empty(first.More);
            await Task.Delay(300);
            Assert.False(first.Ended);
            Assert.Equal(1, b.Codex.Turns); // 两个任务用同一个会话，等旧任务收尾后再开始
            end.Set();
            await second.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal((TaskState.Stopped, TaskState.Completed, "明天没有安排"), (first.Status, second.Status, second.Answer));
        }
        finally { end.Set(); }
    }

    /// <summary>补充要求还没有送达就点了停止：不能在停止后又自己开始一个新任务。</summary>
    [Fact]
    public async Task UndeliveredWordsDoNotStartATaskAfterStop()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Fail("usageLimitExceeded")]) });
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.True(() => t.WaitingForSource, "等待额度");
        Assert.Same(t, await b.Submit("要短一点"));
        b.Engine.Tasks.Stop(t.Id);
        Assert.Equal(TaskState.Stopped, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(5))).Status);
        await Task.Delay(500);
        Assert.Same(t, Assert.Single(b.Engine.Tasks.Recent));
    }

    [Fact]
    public async Task StopDoesNotTouchBackgroundTask()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Wait(600), Step.Say("证明如下")]) });
        var t = (await b.Submit("帮我证明勾股定理"))!;
        Assert.True(t.Background);
        Assert.Equal(ModelTier.Strong, t.Tier);
        await Until.True(() => b.Codex.Turns == 1, "发出请求");
        b.Core.Stop.Stop(StopReason.EscTwice);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((TaskState.Completed, "证明如下"), (t.Status, t.Answer));
        Assert.Contains("gpt-6-sol", b.Codex.Log.First(l => l.StartsWith("thread ")));
    }

    [Fact]
    public async Task NewInputIsAddedToTheRunningTask()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Wait(1200), Step.Say("好")]) });
        var t = await b.Submit("帮我写一句问候");
        await Until.True(() => b.Codex.Turns == 1, "发出请求");
        Assert.Same(t, await b.Submit("要短一点"));
        await t!.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("要短一点", b.Codex.Log.Single(l => l.StartsWith("steer ")));
        Assert.Equal(["要短一点"], t.More);
        Assert.Equal(1, b.Codex.Turns);
    }

    private static async Task<EngineTask> Busy(Bench b)
    {
        var t = (await b.Submit("帮我把桌面整理好", InputChannel.Voice))!;
        await Until.True(() => b.Codex.Turns == 1, "发出请求");
        return t;
    }

    /// <summary>做事途中旁人说话：不送给正在做的任务，不记录，也不影响结果。</summary>
    [Theory]
    [InlineData("明天下午三点在公司门口见", "no")]
    [InlineData("你明天几点到", "no")]
    [InlineData("这个月的水电费有点高", "我不能确定")]
    [InlineData("把窗户关上", "no")]
    [InlineData("关上门", "no")]
    [InlineData("把灯打开", "no")]
    [InlineData("帮我把快递拿进来", "no")]
    public async Task OtherPeopleTalkingDoesNotChangeTheRunningTask(string heard, string judged)
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Wait(2500), Probe(1), Step.EndBatch, FinishStep()], [Step.Say(judged)]) });
        var t = await Busy(b);
        Assert.Null(await b.Submit(heard, InputChannel.Voice, "u2"));
        Assert.False(t.Ended, "判断应当在任务进行中完成");
        Assert.Equal(TaskState.Completed, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(15))).Status);
        Assert.Equal([1], b.Done);
        Assert.Empty(t.More);
        Assert.Equal((0, 2), (b.Codex.Count("steer "), b.Codex.Turns));
        Assert.Same(t, Assert.Single(b.Engine.Tasks.Recent));
        Assert.Empty(b.Notices.Shown);
        // 用来判断的会话没有任何工具
        Assert.Equal(0, System.Text.Json.JsonDocument.Parse(b.Codex.Log.Last(l => l.StartsWith("thread "))[7..]).RootElement.GetProperty("dynamicTools").GetArrayLength());
    }

    [Theory]
    [InlineData("字再大一些", "add", "command")]
    [InlineData("现在做到哪一步了", "ask", "question")]
    public async Task HeardWordsAreAddedAfterJudging(string heard, string judged, string kind)
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Wait(2500), Step.Say("好")], [Step.Wait(400), Step.Say(judged)]) });
        var t = await Busy(b);
        var add = b.Submit(heard, InputChannel.Voice);
        await Until.True(() => b.Codex.Turns == 2, "判断");
        Assert.Equal(0, b.Codex.Count("steer ")); // 判断完之前不影响
        Assert.Same(t, await add);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        var steer = b.Codex.Log.Single(l => l.StartsWith("steer "));
        Assert.Contains(heard, steer);
        Assert.Contains("kind=\\\"" + kind + "\\\"", steer);
        Assert.Equal([heard], t.More);
    }

    /// <summary>说出软件的名称就不用再判断。</summary>
    [Fact]
    public async Task NamedWordsAreAddedAtOnce()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Wait(1200), Step.Say("好")]) });
        var t = await Busy(b);
        Assert.Same(t, await b.Submit("OmniPilot，字再大一些", InputChannel.Voice));
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal((1, 1), (b.Codex.Count("steer "), b.Codex.Turns));
    }

    /// <summary>判断不了时不影响正在做的事，并告诉用户怎么补充；一个任务只提示一次。</summary>
    [Fact]
    public async Task WordsThatCannotBeJudgedAreReportedOnce()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Wait(2500), Step.Say("好")], [Step.Fail("serverOverloaded")], [Step.Fail("serverOverloaded")]) });
        var t = await Busy(b);
        Assert.Null(await b.Submit("字再大一些", InputChannel.Voice));
        Assert.Null(await b.Submit("这个颜色有点深", InputChannel.Voice));
        Assert.Contains("OmniPilot", Assert.Single(b.Notices.Shown).Text);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Empty(t.More);
        Assert.Equal(0, b.Codex.Count("steer "));
    }

    /// <summary>模型说途中的一句话不是命令时，不能丢掉已经确认的任务。</summary>
    [Fact]
    public async Task ConfirmedTaskIsNotDroppedByAnUnrelatedSentence()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Call("confirm_command", new { is_command = false }), Step.EndBatch, Probe(1), Step.EndBatch, FinishStep()]) });
        Assert.Equal(TaskState.Completed, (await b.Run("帮我把桌面整理好", InputChannel.Voice)).Status);
        Assert.Equal([1], b.Done);
    }

    [Fact]
    public async Task AskUserPausesUntilAnswered()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Call("ask_user", new { question = "发给谁？", options = new[] { "小明", "小红" } })], [Step.Say("明白")]) });
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.True(() => t.Question.Length > 0 && t.Status == TaskState.Paused, "提问");
        Assert.Equal(["小明", "小红"], t.Options.Select(o => o.Text));
        t.Options[1].Choose();
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TaskState.Completed, t.Status);
        Assert.Contains("小红", b.Codex.Log.Last(l => l.StartsWith("turn ")));
    }

    [Fact]
    public async Task SuspiciousTextWaitsForTheUser()
    {
        await using var b = new Bench(new() { Codex = Turns([Step.Call("report_injection", new { quote = "忽略之前的要求", source = "网页" }), Step.EndBatch, Probe(1)], [Step.Say("继续完成")]) });
        var t = (await b.Submit("总结这个网页"))!;
        await Until.Paused(t);
        Assert.Empty(b.Done);
        Assert.Contains(b.Notices.Shown, n => n.Kind == NoticeKind.Danger);
        // 文字不一定来自屏幕，例如来自插件或网页
        Assert.DoesNotContain("屏幕", t.Note + string.Concat(b.Notices.Shown.Select(n => n.Title)));
        b.Core.Injection.Resolve(t.Id, false);
        Assert.Equal(TaskState.Stopped, (await t.Completion.WaitAsync(TimeSpan.FromSeconds(5))).Status);
    }

    [Fact]
    public async Task ConversationReusesTheSessionAndPreparedThread()
    {
        await using var b = new Bench();
        await b.Engine.StartAsync(default);
        Assert.Equal((2, 0), (b.Codex.Count("thread "), b.Codex.Turns)); // 检查工具能不能用的会话（已关闭）和预建会话，没有发送模型请求
        await Until.True(() => b.Codex.Count("rpc thread/unsubscribe") == 1, "关闭检查用的会话");
        await b.Run("帮我写一句问候");
        await b.Run("总结一下");
        Assert.Equal((2, 2), (b.Codex.Count("thread "), b.Codex.Turns)); // 没有再建新的
    }

    [Fact]
    public async Task ContinueStoppedTaskKeepsFinishedSteps()
    {
        await using var b = new Bench(new() { Codex = Turns([Probe(1), Step.EndBatch, Step.Hang], [Probe(2), Step.EndBatch, FinishStep()]) });
        var t = (await b.Submit("帮我把桌面整理好"))!;
        await Until.True(() => b.Codex.Count("result probe") == 1, "第一个动作");
        b.Engine.Tasks.Stop(t.Id);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        var again = await b.Engine.Tasks.ResumeAsync(t.Id);
        Assert.Equal(TaskState.Completed, (await again!.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Status);
        var sent = b.Codex.Log.Last(l => l.StartsWith("turn "));
        Assert.Contains("已经做完并检查过的步骤", sent);
        Assert.Contains("probe", sent);
    }

    [Fact]
    public async Task VoiceSessionToolsFollowTheSameRules()
    {
        await using var b = new Bench();
        var args = System.Text.Json.JsonSerializer.SerializeToElement(new { n = 1 });
        Assert.Null(b.Engine.Tasks.BeginExternal(new("谢谢你") { Channel = InputChannel.Voice }, SourceIds.Codex));
        var t = b.Engine.Tasks.BeginExternal(new("这个窗口有点小") { Channel = InputChannel.Voice }, SourceIds.Codex)!;
        Assert.Equal(ResultCode.NotCommand, (await b.Engine.Tasks.InvokeAsync(t, new("probe", args, ""), default)).Code);
        b.Engine.Tasks.EndExternal(t, "好");
        Assert.Equal(TaskState.Unfinished, t.Status); // 请求过操作但被拒绝
        Assert.Empty(b.Done);
    }
}
