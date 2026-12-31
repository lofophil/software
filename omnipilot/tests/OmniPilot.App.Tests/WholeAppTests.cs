using System.Collections.Concurrent;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;

namespace OmniPilot.App.Tests;

/// <summary>各模块合在一起才能看出的问题：额度切换、语音是不是命令、数据中不留图片和密钥。</summary>
[Trait("Kind", "Ui")]
public class WholeAppTests
{
    private sealed class Notices : INotifier
    {
        public readonly ConcurrentQueue<Notice> Shown = new();
        public void Show(Notice n) => Shown.Enqueue(n);
    }

    private static async Task<EngineTask?> Submit(Rig r, UserRequest q)
    {
        var t = await Task.Run(() => r.Host.Engine.Tasks.SubmitAsync(q));
        if (t is not null) await t.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        return t;
    }

    private const string PngText = "iVBORw0KGgo";
    /// <summary>1×1 像素的 PNG。</summary>
    private static readonly byte[] Png = Convert.FromBase64String(PngText + "AAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    /// <summary>数据文件夹中的每个文件都不能有密钥或图片，包括数据库、日志和来源的工作文件夹。</summary>
    private static void AssertClean(string data)
    {
        var files = Directory.GetFiles(data, "*", SearchOption.AllDirectories);
        Assert.Contains(files, f => f.EndsWith(".db", StringComparison.OrdinalIgnoreCase));
        foreach (var f in files)
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var m = new MemoryStream();
            s.CopyTo(m);
            ReadOnlySpan<byte> all = m.ToArray();
            var name = Path.GetRelativePath(data, f);
            Assert.True(all.IndexOf(Encoding.UTF8.GetBytes(MemoryVault.Sample)) < 0, "有密钥：" + name);
            Assert.True(all.IndexOf(Png.AsSpan(0, 8)) < 0, "有图片：" + name);
            Assert.True(all.IndexOf(Encoding.UTF8.GetBytes(PngText)) < 0, "有 base64 图片：" + name);
        }
    }

    /// <summary>A12、A13、AT7-03：Codex 额度用完后提示并改用 API 完成；图片和密钥都没有写进数据文件夹。</summary>
    [Fact]
    public Task QuotaRunsOutApiFinishesAndNothingPrivateIsStored() => UiHost.Run(async r =>
    {
        var notices = new Notices();
        r.Core.Notifier.Target = notices;
        r.Host.Start();
        var first = (await Submit(r, new("这张图里有什么") { Images = [Png] }))!;
        Assert.Equal((TaskState.Completed, SourceIds.Codex), (first.Status, first.Source));
        Assert.Contains(r.Codex.Log, l => l.StartsWith("turn ", StringComparison.Ordinal) && l.Contains(PngText)); // 图片确实发给了来源

        var second = (await Submit(r, new("这张图里还有什么") { Images = [Png] }))!;
        Assert.Equal((TaskState.Completed, SourceIds.OpenAi), (second.Status, second.Source));
        Assert.Contains("一棵树", second.Answer);
        Assert.Contains(notices.Shown, n => n.Text.Contains("OpenAI API"));
        Assert.True(r.Host.Engine.Router.State.Backup);
        Assert.Contains(r.Api.Requests, q => q.Body.Contains(PngText) && q.Headers.Values.Any(v => v.Contains(MemoryVault.Sample)));

        // 用户的话和对方的错误信息中带着密钥，也不能写进历史和日志
        r.Api.Enqueue(Step.Fail("authentication_error", 401, "bad key " + MemoryVault.Sample));
        int before = r.Api.Requests.Count;
        var third = await Task.Run(() => r.Host.Engine.Tasks.SubmitAsync(new("再看一次，密钥是 " + MemoryVault.Sample)));
        await Until.True(() => r.Api.Requests.Count > before, "第三次请求");
        await Task.Delay(500);
        Assert.DoesNotContain(MemoryVault.Sample, third!.Note + third.Answer);
        AssertClean(Path.Combine(r.Dir, "data"));
        r.Host.StopAll();
    }, codex: new() { Turns = [[Step.Say("一只猫。")], [Step.Fail("usageLimitExceeded")]] }, keys: ["openai"], api: [[Step.Say("还有一棵树。")]]);

    /// <summary>说话中的闲聊不会引起操作；明确的固定操作直接执行，不用模型。</summary>
    [Fact]
    public Task SpokenChatterIsIgnoredAndCommandsRun() => UiHost.Run(async r =>
    {
        r.Host.Start();
        int n = 0;
        UserRequest Say(string s) => new(s) { Channel = InputChannel.Voice, UtteranceId = "u" + ++n };
        foreach (var s in new[] { "我不想打开计算器", "他昨天删了文件又后悔了", "嗯，好的", "今天中午的面条真好吃" })
            if (await Submit(r, Say(s)) is { } t) Assert.DoesNotContain(r.Core.History.Steps(t.Id), x => x.Risk > Risk.ReadOnly);
        Assert.Empty(r.Launcher.Opened);
        Assert.Empty(r.Prompt.Asked);

        int before = r.Codex.Turns;
        var open = (await Submit(r, Say("打开记事本")))!;
        Assert.True(open.Direct);
        Assert.Equal(["app:记事本"], r.Launcher.Opened);
        Assert.Equal(before, r.Codex.Turns);
        Assert.Empty(r.Prompt.Asked);
    });

    /// <summary>模型把一句不确定的话当成命令，但没有先确认：操作不会执行。</summary>
    [Fact]
    public Task ModelCannotActOnUnsureSpeech() => UiHost.Run(async r =>
    {
        r.Core.Permission = PermissionMode.Auto;
        r.Host.Start();
        await Submit(r, new("记事本那个事情") { Channel = InputChannel.Voice, UtteranceId = "u1" });
        Assert.Contains(r.Codex.Log, l => l.StartsWith("result open_app", StringComparison.Ordinal) && l.Contains(ResultCode.NotCommand));
        Assert.Empty(r.Launcher.Opened);
    }, codex: new() { Turns = [[Step.Call("open_app", new { name = "记事本" }), Step.EndBatch, Step.Say("需要我打开记事本吗？")]] });

    /// <summary>--no-listen：启动后不打开麦克风。</summary>
    [Fact]
    public Task NoListenKeepsTheMicrophoneOff() => UiHost.Run(async r =>
    {
        r.Host.Start();
        await Until.True(() => r.Codex.Count("start") > 0, "准备好");
        await Task.Delay(1000);
        Assert.False(r.Page.Mic);
        Assert.Equal(VoiceState.Off, r.Host.Assist.Voice.State);
    }, listen: false);

    [Fact]
    public void DataFolderComesFromTheArgumentThenTheVariable()
    {
        var old = Environment.GetEnvironmentVariable(Program.DataVariable);
        try
        {
            Environment.SetEnvironmentVariable(Program.DataVariable, null);
            Assert.Null(Program.DataFolder(["--background"]));
            Environment.SetEnvironmentVariable(Program.DataVariable, @"C:\sample\b\");
            Assert.Equal(@"C:\sample\b", Program.DataFolder([]));
            Assert.Equal(@"C:\sample\a", Program.DataFolder(["--data", @"C:\sample\a"]));
        }
        finally { Environment.SetEnvironmentVariable(Program.DataVariable, old); }
    }

    /// <summary>输入框中的文字和提示文字从同一位置开始。</summary>
    [Fact]
    public Task TypedTextLinesUpWithTheHint() => UiHost.Run(async r =>
    {
        var box = new TextBox { Tag = "提示", Width = 300 };
        var w = new Window { Content = new Grid { Children = { box } }, Width = 320 };
        await UiHost.Layout(w, 320, 60);
        var hint = UiHost.All<TextBlock>(box).Single(t => t.Text == "提示");
        double left = hint.TranslatePoint(new Point(hint.Padding.Left, 0), box).X;
        box.Text = "提示";
        await UiHost.Layout(w, 320, 60);
        Assert.Equal(left, box.GetRectFromCharacterIndex(0).X, 1.0);
        w.Close();
    });
}
