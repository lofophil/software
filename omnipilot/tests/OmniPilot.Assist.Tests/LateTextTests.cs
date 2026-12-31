using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Mocks;

namespace OmniPilot.Assist.Tests;

/// <summary>1.1.1 第 1 条：一句话已经执行后，它的定稿和转交才到。两者都归原来那句话，不能再执行一次。</summary>
public class LateTextTests
{
    /// <summary>只有声音和片段，停下后 0.8 秒就会执行；定稿和转交由测试决定什么时候到。</summary>
    private static async Task Speak(VoiceBench v, string text)
    {
        await v.Speech(true);
        if (v.Voice.State != VoiceState.Live) await v.Live();
        await v.Advance(0.5);
        foreach (var c in text.Chunk(3)) v.Link.Raise("user_delta", new(c));
        await v.Voice.Settled();
        await v.Speech(false);
    }

    private static async Task<VoiceBench> Listening(Setup? setup = null)
    {
        var v = new VoiceBench(setup);
        v.Voice.Start();
        await Until.True(() => v.Voice.State == VoiceState.Standby, "待命");
        return v;
    }

    public static TheoryData<string, string, string, double, double> Late()
    {
        var all = new TheoryData<string, string, string, double, double>();
        foreach (var (say, final, handoff) in new[] { ("打开我的电脑", "打开我的电脑。", "在文件资源管理器中打开“此电脑”"), ("打开计算器", "打开计算器。", "启动 Windows 计算器应用"), ("打开记事本", "打开记事本。", "Open Notepad") })
            foreach (var final_ in new[] { 0.5, 1, 2, 5 })
                foreach (var handoff_ in new[] { 0.5, 1, 2, 5 }) all.Add(say, final, handoff, final_, handoff_);
        return all;
    }

    [Theory]
    [MemberData(nameof(Late))]
    public async Task OneSentenceRunsOnce(string say, string final, string handoff, double finalAfter, double handoffAfter)
    {
        await using var v = await Listening();
        await Speak(v, say);
        foreach (var (at, kind, text) in new[] { (finalAfter, "user_done", final), (handoffAfter, "delegate", handoff) }.OrderBy(x => x.Item1))
        {
            _at = await To(v, _at, at);
            v.Link.Raise(kind, text, kind == "delegate" ? "h1" : "");
            await v.Voice.Settled();
        }
        await v.Advance(6);
        await Until.True(() => v.B.Launcher.Opened.Count > 0, "打开");
        await Task.Delay(150);
        Assert.Equal(say, Assert.Single(v.B.Tasks).Text.TrimEnd('。'));
        Assert.Single(v.B.Launcher.Opened);
        Assert.Equal(0, v.B.Codex.Turns);
    }

    private double _at;
    private static async Task<double> To(VoiceBench v, double from, double to) { if (to > from) await v.Advance(to - from); return Math.Max(from, to); }

    /// <summary>用户真的再说一遍：有新的开口和片段，照常执行。上一句的定稿和转交这时才到也一样。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SayingItAgainRunsAgain(bool late)
    {
        await using var v = await Listening();
        await Speak(v, "音量调低");
        if (!late) { v.Link.Raise("user_done", "音量调低。"); v.Link.Raise("delegate", "调低音量", "h1"); }
        await v.Advance(3);
        await Until.True(() => v.B.Tasks.Count == 1, "第一次");
        await Speak(v, "音量调低");
        if (late) { v.Link.Raise("user_done", "音量调低。"); v.Link.Raise("delegate", "调低音量", "h1"); }
        await v.Advance(0.5);
        v.Link.Raise("user_done", "音量调低。");
        await v.Advance(2);
        v.Link.Raise("delegate", "调低音量", "h2");
        await v.Advance(4);
        await Until.True(() => v.B.Tasks.Count == 2, "第二次");
        await Task.Delay(150);
        Assert.Equal(["音量调低", "音量调低"], v.B.Tasks.Select(t => t.Text.TrimEnd('。')));
    }
}
