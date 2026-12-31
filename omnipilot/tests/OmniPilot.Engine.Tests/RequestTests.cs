using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Direct;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;
using OmniPilot.UI;

namespace OmniPilot.Engine.Tests;

/// <summary>1.1.1 第 16 次编译：对象说在前面的请求、只说“不能操作”的回答、“回复我大意”、写到哪里、按键和鼠标的固定说法。</summary>
public class RequestTests
{
    private static DirectRules Rules(Bench b) => new(new FakeApps("记事本", "计算器"), new FakeFiles(), b.Core.Settings, b.Core.Text, n => b.Desk.All().FirstOrDefault(w => w.Title.Contains(n, StringComparison.OrdinalIgnoreCase)), b.Desk);
    private static string Args(DirectPlan? p) { Assert.NotNull(p); return string.Join(" ", p.Steps.Select(s => s.Tool + JsonSerializer.Serialize(s.Args, CoreJson.Options))); }

    // ---------- 对象说在前面 ----------

    [Theory]
    [InlineData("音量能不能调低一点？")] [InlineData("记事本能关一下吗？")] [InlineData("声音能小一点吗")] [InlineData("音量可以调高一些吗？")] [InlineData("这个窗口能不能最大化")] [InlineData("字体能大一点吗？")]
    [InlineData("记事本可不可以打开一下")] [InlineData("这个文件能不能删除？")] [InlineData("窗口能移到左边吗")] [InlineData("亮度能不能调暗一点")] [InlineData("报告能不能发给张三？")]
    [InlineData("can the volume be turned down?")] [InlineData("Can the volume be a bit lower?")] [InlineData("could Notepad be closed?")] [InlineData("can this window be maximized?")] [InlineData("can the file be deleted?")]
    public void ObjectFirstRequestsAreCommands(string s) => Assert.Equal((Intent.Command, true, false), (IntentRules.Classify(s), IntentRules.AsksOperation(s), IntentRules.AsksReply(s)));

    [Theory]
    [InlineData("Excel能不能打开csv文件？")] [InlineData("微信能不能双开？")] [InlineData("为什么音量不能调低？")] [InlineData("音量怎么调低一点？")] [InlineData("你能做什么？")] [InlineData("微信能不能截图？")] [InlineData("PDF 能不能转换成 Word？")]
    [InlineData("房价能低一点吗？")] [InlineData("他能不能来？")] [InlineData("手机能不能播放无损音乐？")] [InlineData("what can the volume key do?")] [InlineData("can the meeting be moved?")] [InlineData("can Excel open csv files?")]
    public void QuestionsAboutAbilityStayQuestions(string s) => Assert.False(IntentRules.AsksOperation(s));

    /// <summary>语音里说的，有电脑上的对象才算命令；旁人说的仍由模型判断。</summary>
    [Theory]
    [InlineData("音量能不能调低一点", Intent.Command)] [InlineData("记事本能关一下吗", Intent.Command)] [InlineData("报告能不能删掉", Intent.Unsure)] [InlineData("空调声音能小一点吗", Intent.Unsure)]
    public void SpokenRequestsNeedAComputerThing(string s, Intent kind) => Assert.Equal(kind, IntentRules.Classify(s, true));

    [Theory]
    [InlineData("音量能不能调低一点？", "volume{\"action\":\"down\"}")] [InlineData("声音能小一点吗", "volume{\"action\":\"down\"}")] [InlineData("声音能大一点吗？", "volume{\"action\":\"up\"}")] [InlineData("请问音量可以调高一些吗", "volume{\"action\":\"up\"}")] [InlineData("能把音量调低一点吗", "volume{\"action\":\"down\"}")]
    [InlineData("can the volume be turned down?", "volume{\"action\":\"down\"}")] [InlineData("Can you turn down the volume?", "volume{\"action\":\"down\"}")]
    [InlineData("记事本能关一下吗？", "\"action\":\"close\"")] [InlineData("计算器能打开吗", "open_app{\"name\":\"计算器\"}")] [InlineData("Can you open 计算器?", "open_app{\"name\":\"计算器\"}")]
    public async Task ObjectFirstRequestsRunDirectly(string said, string call)
    {
        await using var b = new Bench();
        b.Desk.Add("notepad", "无标题 - 记事本", front: true);
        Assert.Contains(call, Args(Rules(b).Match(said)));
    }

    [Theory]
    [InlineData("你能复制吗")] [InlineData("音量怎么调低一点")] [InlineData("Excel能不能打开csv文件")] [InlineData("报告能不能删除")] [InlineData("记事本关了吗")] [InlineData("为什么声音不能小一点")]
    public async Task OtherQuestionsAreNotRunDirectly(string said)
    {
        await using var b = new Bench();
        b.Desk.Add("notepad", "无标题 - 记事本", front: true);
        Assert.Null(Rules(b).Match(said));
    }

    /// <summary>真的执行：音量变了，没有用模型，也没有多执行。</summary>
    [Fact]
    public async Task TheVolumeReallyChanges()
    {
        await using var b = new Bench();
        var t = await b.Run("音量能不能调低一点？");
        Assert.Equal((TaskState.Completed, true, 0), (t.Status, t.Direct, b.Codex.Turns));
        Assert.InRange(b.Volume.Level, 20, 39);
    }

    /// <summary>问句形式的关机仍然要确认，没有同意就不执行。</summary>
    [Theory]
    [InlineData("能把电脑关掉吗")] [InlineData("电脑能关一下吗")]
    public async Task DangerousRequestsStillAsk(string said)
    {
        await using var b = new Bench();
        b.Prompt.Answer = ConfirmAnswer.Denied;
        await b.Run(said);
        Assert.Empty(b.Power.Calls);
        Assert.Equal(0, b.Codex.Turns);
        Assert.Single(b.Prompt.Asked);
    }

    // ---------- 只说不能操作 ----------

    [Theory]
    [InlineData("这个窗口能不能最大化？", "抱歉，我不能操作电脑。")] [InlineData("帮我把字体弄大一点", "我没有办法直接操作你的电脑。")] [InlineData("报告能不能删除？", "目前无法执行这个操作。")] [InlineData("帮我弄得顺眼一点", "很抱歉，我无法直接帮你操作。")]
    [InlineData("Make this look nicer", "Sorry, I can't control your computer.")] [InlineData("can the file be deleted?", "I'm unable to do that directly.")]
    public async Task SayingItCannotIsNotDone(string text, string said)
    {
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Say(said)]] } });
        var t = await b.Run(text);
        Assert.Equal((TaskState.Unfinished, false), (t.Status, t.AnswerOnly));
        Assert.DoesNotContain(b.Core.History.Steps(t.Id), s => s.Risk > Risk.ReadOnly);
    }

    /// <summary>问能力时，“不能”就是回答；能给出别的办法的也是回答。</summary>
    [Theory]
    [InlineData("微信能不能双开？", "目前微信不能打开两个窗口。")] [InlineData("你能操作电脑吗？", "我不能操作电脑。")] [InlineData("为什么 Excel 打不开这个文件？", "文件已经损坏，所以无法打开。")]
    public async Task CannotAsAnAnswerIsDone(string text, string said)
    {
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Say(said)]] } });
        Assert.Equal(TaskState.Completed, (await b.Run(text)).Status);
    }

    [Theory]
    [InlineData("我不能直接操作电脑。", true)] [InlineData("好的，抱歉，我没有办法调节音量。", true)] [InlineData("I'm sorry, but I can't change the volume.", true)]
    [InlineData("我不能操作电脑。你可以按 Fn 和 F2 把音量调低。", false)] [InlineData("这个软件不能打开旧格式的文件。", false)] [InlineData("音量已经是最低了。", false)]
    public void OnlyRefusalsCount(string said, bool only) => Assert.Equal(only, ReplyRules.OnlyUnable(said));

    // ---------- 回复我大意 ----------

    [Theory]
    [InlineData("看看这段英文，并回复我大意")] [InlineData("看一下这封邮件，然后回复我要点")] [InlineData("读一下这段话，再答复我")] [InlineData("看看这篇文章并回复大意")] [InlineData("read this paragraph and reply to me with the gist")] [InlineData("Look at this text and reply with a summary")]
    public async Task ReplyingToMeIsAnAnswer(string text)
    {
        Assert.False(IntentRules.AsksOperation(text));
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Say("这段英文说的是明天下午的会议改到三点。")]] } });
        var t = await b.Run(text);
        Assert.Equal((TaskState.Completed, true), (t.Status, t.HasAnswer));
    }

    [Theory]
    [InlineData("看看这封邮件并回复他")] [InlineData("看看邮件，然后回复我的老板")] [InlineData("看一下消息并回复我们经理")] [InlineData("read the email and reply to Tom")]
    public void ReplyingToOthersIsAnOperation(string text) => Assert.True(IntentRules.AsksOperation(text));

    // ---------- 写到哪里 ----------

    /// <summary>“记录”“记下”写进刚才的记事本；“输入”等写到当前窗口。</summary>
    [Theory]
    [InlineData("输入你好", "act")] [InlineData("键入你好", "act")] [InlineData("type hello there", "act")] [InlineData("输入：你好", "act")]
    [InlineData("记录今天天气不太好", "note")] [InlineData("记下明天开会", "note")] [InlineData("在记事本里输入你好", "note")] [InlineData("in notepad type hello", "note")]
    public async Task TypingGoesToTheCurrentWindow(string said, string tool)
    {
        await using var b = new Bench();
        var pad = b.Desk.Add("notepad", "无标题 - 记事本");
        b.Desk.Last = b.Desk.Add("winword", "合同 - Word", front: true);
        b.Desk.Pad = pad; // 刚才用过的记事本还开着
        var p = Rules(b).Match(said);
        Assert.StartsWith(tool + "{", Args(p));
        if (tool == "act") Assert.Contains("\"type\":\"type\"", Args(p));
    }

    [Theory]
    [InlineData("输入你好")] [InlineData("键入你好")] [InlineData("type hello")]
    public async Task TypingInNotepadIsANote(string said)
    {
        await using var b = new Bench();
        b.Desk.Last = b.Desk.Add("Notepad", "无标题 - Notepad", front: true);
        Assert.StartsWith("note{", Args(Rules(b).Match(said)));
    }

    /// <summary>第 17 次编译：没有写冒号的“输入错了”“记录丢了”是随口说的，不写进当前窗口，也不写进记事本。听到时不当作有把握的命令。</summary>
    [Theory]
    [InlineData("输入错了")] [InlineData("输入不了")] [InlineData("输入完了")] [InlineData("输入好了")] [InlineData("输入太慢了")] [InlineData("输入有问题")] [InlineData("输入一半了")] [InlineData("输入中文有点麻烦")] [InlineData("输入文字")] [InlineData("输入内容")]
    [InlineData("输入名字")] [InlineData("输入数字")] [InlineData("输入中文")] [InlineData("输入错误")] [InlineData("输入不进去")] [InlineData("输入得很慢")] [InlineData("输入有点卡")] [InlineData("输入了一半")] [InlineData("输入一些文字")] [InlineData("输入，错了")] [InlineData("键入错了")] [InlineData("输 入 错 了")]
    [InlineData("记录丢了")] [InlineData("记录都在这里")] [InlineData("记录得很清楚")] [InlineData("记录在案")] [InlineData("记录一下就行")] [InlineData("记下来就好")] [InlineData("记录器坏了")] [InlineData("记录不见了")] [InlineData("记录太多了")] [InlineData("记下来了")] [InlineData("记录没了")] [InlineData("写下来就行")]
    [InlineData("type here")] [InlineData("type something")] [InlineData("type it")] [InlineData("type it again")] [InlineData("Type faster")] [InlineData("type again")] [InlineData("types of food")] [InlineData("typed it wrong")] [InlineData("typewriter")] [InlineData("type 2 diabetes")] [InlineData("write down something")]
    public async Task RemarksAreNotWrittenAnywhere(string said)
    {
        await using var b = new Bench();
        b.Desk.Pad = b.Desk.Add("notepad", "无标题 - 记事本");
        b.Desk.Last = b.Desk.Add("winword", "合同 - Word", front: true);
        Assert.Null(Rules(b).Match(said));
        Assert.NotEqual(Intent.Command, IntentRules.Classify(said, true));
        // 正在用的就是记事本时也一样
        b.Desk.Last = b.Desk.Pad;
        Assert.Null(Rules(b).Match(said));
    }

    /// <summary>打字提出时也不写：交给模型，没有任何输入操作。</summary>
    [Theory]
    [InlineData("输入错了")] [InlineData("记录丢了")] [InlineData("type it again")]
    public async Task TypedRemarksWriteNothing(string said)
    {
        await using var b = new Bench(new() { Codex = new() { Turns = [[Step.Say("需要我帮你做什么？")]] } });
        b.Core.Settings.Set(SettingKeys.Screen, "off");
        b.Desk.Pad = b.Desk.Add("notepad", "无标题 - 记事本");
        b.Desk.Last = b.Desk.Add("winword", "合同 - Word", front: true);
        var t = await b.Run(said);
        Assert.False(t.Direct);
        Assert.DoesNotContain(b.Core.History.Steps(t.Id), s => s.Tool is "act" or "note");
    }

    /// <summary>真的要写的内容照常直接执行；写了冒号的，后面一定是原话。</summary>
    [Theory]
    [InlineData("输入你好", "你好")] [InlineData("输入：错了", "错了")] [InlineData("输入: 文字", "文字")] [InlineData("输入对不起", "对不起")] [InlineData("输入好的", "好的")] [InlineData("输入太阳出来了", "太阳出来了")] [InlineData("输入今天的菜谱", "今天的菜谱")] [InlineData("输入123", "123")]
    [InlineData("type hello", "hello")] [InlineData("type: something", "something")] [InlineData("type good morning", "good morning")]
    [InlineData("记录今天天气不太好", "今天天气不太好")] [InlineData("记录：丢了两把钥匙", "丢了两把钥匙")] [InlineData("记录下午三点开会", "下午三点开会")] [InlineData("记录下周交报告", "下周交报告")] [InlineData("记录好消息", "好消息")] [InlineData("记录本周工作安排", "本周工作安排")] [InlineData("记录会议改到周三", "会议改到周三")] [InlineData("记录下来 买牛奶", "买牛奶")]
    public async Task RealTextIsStillWritten(string said, string text)
    {
        await using var b = new Bench();
        b.Desk.Pad = b.Desk.Add("notepad", "无标题 - 记事本");
        b.Desk.Last = b.Desk.Add("winword", "合同 - Word", front: true);
        Assert.Contains(JsonSerializer.Serialize(new { text }, CoreJson.Options)[1..^1], Args(Rules(b).Match(said)));
    }

    [Theory]
    [InlineData("输入完了按回车", Intent.Command)] [InlineData("输入错了，撤销", Intent.Command)] [InlineData("输入：错了", Intent.Command)] [InlineData("输入你好", Intent.Command)] [InlineData("输入错了", Intent.Unsure)]
    public void RemarksWithSomethingToDoAreCommands(string said, Intent kind) => Assert.Equal(kind, IntentRules.Classify(said, true));

    /// <summary>说了写在哪个框里、要先知道内容、说的是别的事：不直接输入。</summary>
    [Theory]
    [InlineData("输入你好到搜索框")] [InlineData("输入我的邮箱")] [InlineData("输入密码")] [InlineData("输入验证码 1234")] [InlineData("输入成本太高")] [InlineData("输入法设置")] [InlineData("输入这个网页的标题")] [InlineData("type my password")] [InlineData("type of the file")] [InlineData("type hello in the search box")]
    public async Task OtherTypingGoesToTheModel(string said)
    {
        await using var b = new Bench();
        b.Desk.Last = b.Desk.Add("winword", "合同 - Word", front: true);
        Assert.Null(Rules(b).Match(said));
    }

    [Fact]
    public async Task TypesThenPressesEnter()
    {
        await using var b = new Bench();
        b.Desk.Last = b.Desk.Add("chrome", "搜索 - Google Chrome", front: true);
        Assert.Equal("""act{"observation":0,"actions":[{"type":"type","text":"今天的菜谱"},{"type":"keys","keys":"enter"}]}""", Args(Rules(b).Match("输入今天的菜谱然后按回车")));
        Assert.Equal("""act{"observation":0,"actions":[{"type":"type","text":"hello"},{"type":"keys","keys":"enter"}]}""", Args(Rules(b).Match("type hello and press enter")));
    }

    // ---------- 按键 ----------

    [Theory]
    [InlineData("按回车", "enter", 1)] [InlineData("按一下回车键", "enter", 1)] [InlineData("请按下空格", "space", 1)] [InlineData("按两下退格", "backspace", 2)] [InlineData("按退格三次", "backspace", 3)] [InlineData("按Ctrl+S", "ctrl+S", 1)] [InlineData("按 ctrl 加 s", "ctrl+s", 1)] [InlineData("按下箭头", "down", 1)] [InlineData("按F5", "F5", 1)] [InlineData("按退出键", "esc", 1)]
    [InlineData("press enter", "enter", 1)] [InlineData("Press the escape key", "esc", 1)] [InlineData("press ctrl+c", "ctrl+c", 1)] [InlineData("press page down twice", "pagedown", 2)] [InlineData("hit tab three times", "tab", 3)]
    public async Task KeysArePressedDirectly(string said, string keys, int times)
    {
        await using var b = new Bench();
        var a = JsonSerializer.SerializeToElement(Assert.Single(Rules(b).Match(said)!.Steps).Args).GetProperty("actions").EnumerateArray().ToList();
        Assert.Equal(times, a.Count);
        Assert.All(a, x => Assert.Equal(("keys", keys.ToLowerInvariant()), (x.GetProperty("type").GetString(), x.GetProperty("keys").GetString()!.ToLowerInvariant())));
    }

    [Theory]
    [InlineData("按左键")] [InlineData("按确定")] [InlineData("按取消")] [InlineData("按删除")] [InlineData("按时吃饭")] [InlineData("按摩椅")] [InlineData("press the button")] [InlineData("hit the road")] [InlineData("press release")]
    public async Task OtherPressesGoToTheModel(string said)
    {
        await using var b = new Bench();
        Assert.Null(Rules(b).Match(said));
    }

    // ---------- 鼠标 ----------

    [Theory]
    [InlineData("鼠标移到左边", "\"to\":\"left\"")] [InlineData("把鼠标移动到屏幕右边", "\"to\":\"right\"")] [InlineData("鼠标移到中间", "\"to\":\"center\"")] [InlineData("鼠标放到右下角", "\"to\":\"bottom_right\"")] [InlineData("移动鼠标到左上角", "\"to\":\"top_left\"")] [InlineData("鼠标移到最上面", "\"to\":\"top\"")]
    [InlineData("鼠标往下一点", "\"dy\":80")] [InlineData("鼠标往下移一点", "\"dy\":80")] [InlineData("鼠标向左移动", "\"dx\":-150")] [InlineData("鼠标右移50像素", "\"dx\":50")] [InlineData("鼠标往上移两百像素", "\"dy\":-200")] [InlineData("鼠标往右多一点", "\"dx\":300")]
    [InlineData("move the mouse to the left", "\"to\":\"left\"")] [InlineData("Move the mouse to the top right corner", "\"to\":\"top_right\"")] [InlineData("move the mouse to the center of the screen", "\"to\":\"center\"")] [InlineData("move the mouse down a bit", "\"dy\":80")] [InlineData("move the cursor left by 40 pixels", "\"dx\":-40")]
    public async Task TheMouseMovesDirectly(string said, string how)
    {
        await using var b = new Bench();
        var a = Args(Rules(b).Match(said));
        Assert.StartsWith("act{", a);
        Assert.Contains("\"type\":\"move\"", a);
        Assert.Contains(how, a);
        Assert.DoesNotContain("click", a);
    }

    [Theory]
    [InlineData("鼠标坏了")] [InlineData("买个鼠标")] [InlineData("鼠标怎么移动")] [InlineData("鼠标移到确定按钮上")] [InlineData("鼠标点一下左边")] [InlineData("move the mouse over the button")] [InlineData("不要把鼠标移到左边")]
    public async Task OtherWordsAboutTheMouseGoToTheModel(string said)
    {
        await using var b = new Bench();
        Assert.Null(Rules(b).Match(said));
    }

    /// <summary>没有登录时用的本机词表里也有这些说法。</summary>
    [Fact]
    public async Task TheLocalVocabularyHasThem()
    {
        await using var b = new Bench();
        var zh = Rules(b).Phrases(false);
        foreach (var s in new[] { "鼠标移到左边", "鼠标往下一点", "鼠标移到中间", "按回车", "按空格", "音量能不能调低一点", "声音能小一点吗" }) Assert.Contains(s, zh);
        var en = Rules(b).Phrases(true);
        foreach (var s in new[] { "move the mouse to the left side", "move the mouse down a bit", "press enter" }) Assert.Contains(s, en);
    }
}

/// <summary>AT6-01、AT6-03、AT6-04：切换额度时，正在操作的浮标上要写明现在用的是哪一种。要自己操作的也要说清楚。</summary>
[Trait("Kind", "Ui")]
public class SwitchHintTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 5, 8, 0, 0, TimeSpan.Zero);
    private static MockScript Script(int used, int hours, params MockStep[][] turns) => new() { FiveUsed = used, WeekUsed = 20, FiveResets = Start.AddHours(hours).ToUnixTimeSeconds(), WeekResets = Start.AddDays(3).ToUnixTimeSeconds(), Reached = used >= 100, Turns = turns };

    /// <summary>任务做到一半用完：提示写明 API、重置时间和费用上限；不弹卡片，任务接着做完。</summary>
    [Theory]
    [InlineData("codex", "zh")] [InlineData("codex", "en")] [InlineData("claude", "zh")] [InlineData("claude", "en")]
    public Task RunningOutIsShownWhileWorking(string source, string language)
    {
        var resets = DateTimeOffset.UtcNow.AddHours(2);
        MockStep[] last = source == "codex" ? [Bench.Probe(1), Step.EndBatch, Step.Limits(100, 20), Step.Fail("usageLimitExceeded")] : [Bench.Probe(1), Step.EndBatch, Step.Fail("rate_limit", (int)resets.ToUnixTimeSeconds(), "You've hit your session limit")];
        var script = new MockScript { FiveUsed = 40, WeekUsed = 20, FiveResets = resets.ToUnixTimeSeconds(), WeekResets = resets.AddDays(3).ToUnixTimeSeconds(), Turns = [last] };
        return UiHost.Run(new() { Codex = source == "codex" ? script : null, Claude = source == "claude" ? script : null, Keys = ["openai"], Api = [[Bench.Probe(2)], [Bench.FinishStep()]] }, async (b, ui) =>
        {
            if (source == "claude") b.Core.Settings.Set(EngineKeys.Source, SourceIds.ClaudeCode);
            string? during = null;
            b.OnProbe = async n => { if (n == 2) { await Until.True(() => !b.Floater.Hints.IsEmpty, "切换提示"); during = b.Floater.Work; } };
            var t = await b.Run(language == "zh" ? "帮我把桌面整理好" : "Please arrange the desktop windows");
            await UiHost.Pump();
            Assert.Equal((TaskState.Completed, SourceIds.OpenAi), (t.Status, t.Source));
            Assert.Equal([1, 2], b.Done);
            var hint = Assert.Single(b.Floater.Hints);
            Assert.False(string.IsNullOrEmpty(during)); // 提示出现时任务还在进行
            Assert.Contains("API", hint.Title);
            Assert.Contains(language == "zh" ? "按用量收费" : "billed", hint.Title);
            Assert.Contains(language == "zh" ? "费用上限" : "Cost limits", hint.Text);
            Assert.Contains(resets.ToLocalTime().ToString("HH:mm"), hint.Text);
            Assert.Contains("1", hint.Text);
            Assert.Contains(source == "codex" ? "Codex" : "Claude Code", hint.Text);
            Assert.Empty(ui.Notices);
        }, language: language);
    }

    /// <summary>API 做到一半时额度恢复：切回时也提示，写明现在用 Codex。</summary>
    [Fact]
    public Task SwitchingBackIsShownWhileWorking()
    {
        var time = new ManualTime(Start);
        return UiHost.Run(new() { Time = time, Keys = ["openai"], Codex = Script(100, 3), Api = [[Bench.Probe(1)], [Bench.Probe(2)]] }, async (b, ui) =>
        {
            await b.Engine.Router.CheckAsync(SourceIds.Codex, default);
            await UiHost.Pump();
            Assert.Contains("API", Assert.Single(b.Floater.Hints).Title);
            b.OnProbe = async n =>
            {
                if (n != 1) return;
                b.Codex.Set(Script(0, 8, [Bench.Probe(3), Step.EndBatch, Bench.FinishStep()]));
                time.Advance(TimeSpan.FromHours(4));
                await Until.True(() => b.Floater.Hints.Count == 2, "切回的提示");
            };
            var t = await b.Run("帮我把桌面整理好");
            Assert.Equal((TaskState.Completed, SourceIds.Codex), (t.Status, t.Source));
            Assert.Equal([1, 3], b.Done);
            var back = b.Floater.Hints.Last();
            Assert.Equal("已切回 Codex 额度", back.Title);
            Assert.Contains("不再按用量收费", back.Text);
            Assert.Empty(ui.Notices);
        });
    }

    /// <summary>没有可以改用的 API：提示在等哪一种额度。</summary>
    [Fact]
    public Task WaitingIsShown() => UiHost.Run(new() { Codex = new() { Turns = [[Step.Fail("usageLimitExceeded")]] } }, async (b, ui) =>
    {
        var t = (await b.Submit("帮我写一句问候"))!;
        await Until.True(() => t.WaitingForSource, "等待额度");
        await UiHost.Pump();
        Assert.Equal("Codex 额度用完，等待重置", Assert.Single(b.Floater.Hints).Title);
        Assert.Empty(ui.Notices);
        b.Engine.Tasks.Stop(t.Id);
        await t.Completion.WaitAsync(TimeSpan.FromSeconds(10));
    });

    /// <summary>付款、密码等：浮标写明“请你自己操作”，不只写“没有完成”。前面的步骤成功了也一样。</summary>
    [Theory]
    [InlineData(ResultCode.UserOnly, false, "zh")] [InlineData(ResultCode.UserOnly, true, "zh")] [InlineData(ResultCode.ElevatedWindow, false, "zh")] [InlineData(ResultCode.UserOnly, false, "en")]
    public Task StepsForTheUserSaySo(string code, bool before, string language) => UiHost.Run(new() { Codex = new() { Turns = [[.. before ? new[] { Bench.Probe(1), Step.EndBatch } : [], Step.Call("pay", new { }), Step.EndBatch, Step.Say("这一步需要你来完成。")]] } }, async (b, ui) =>
    {
        b.Core.Tools.Add(new("pay", "测试", JsonDocument.Parse("""{"type":"object"}""").RootElement, Risk.Normal, "test", (_, _, _) => Task.FromResult(ToolResult.Fail(code, "要由用户自己操作"))) { UsesScreen = false });
        var t = await b.Run("点击付款按钮");
        await UiHost.Pump();
        Assert.Equal((TaskState.Unfinished, true), (t.Status, t.ForUser));
        var p = Assert.Single(b.Floater.Problems);
        Assert.StartsWith(language == "zh" ? "请你自己操作" : "Please do this yourself", p.Title);
        Assert.Contains(code == ResultCode.ElevatedWindow ? "管理员" : language == "zh" ? "付款" : "Payments", p.Text);
        Assert.Empty(ui.Notices);
    }, language: language);
}
