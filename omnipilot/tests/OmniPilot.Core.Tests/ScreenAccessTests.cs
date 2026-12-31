using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Interop;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using OmniPilot.Core.Verify;

namespace OmniPilot.Core.Tests;

/// <summary>三.4：屏幕权限。第一次用到时问一次；允许后普通操作不再逐步确认；关闭后不截图、不读取窗口。这里不读取真实的窗口。</summary>
public class ScreenAccessTests
{
    private static int _looked;
    private static Bench New(Func<ConfirmRequest, ConfirmAnswer>? answer = null, Risk risk = Risk.ReadOnly, bool reads = true)
    {
        var b = new Bench(screen: false);
        _looked = 0;
        if (answer is not null) b.Prompt.Answer = answer;
        b.Core.Tools.Add(new("look", "", default, risk, "test", (_, _, _) => { _looked++; return Task.FromResult(ToolResult.Success()); }) { ReadsScreen = _ => reads });
        return b;
    }

    [Fact]
    public async Task AsksOnceAndRemembersYes()
    {
        using var b = New(_ => ConfirmAnswer.Approved);
        Assert.Equal((ScreenAccess.NotAsked, PermissionMode.AskEach), (b.Core.ScreenAccess, b.Core.Permission));
        // 同时要用几次，也只问一次
        var all = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => b.Call("look", new { })));
        Assert.All(all, r => Assert.True(r.Ok, r.Json));
        var asked = Assert.Single(b.Prompt.Asked);
        Assert.False(asked.Danger);
        Assert.Equal(b.Core.Text["core.screen.brief"], asked.Brief!.Action);
        Assert.Contains("删除、发送、关机", asked.Brief.Detail);
        Assert.Equal((ScreenAccess.Allowed, PermissionMode.Auto), (b.Core.ScreenAccess, b.Core.Permission)); // 普通操作不再逐步确认
    }

    /// <summary>允许后：普通操作不问，删除、发送、关机仍要问，付款和密码仍由用户做。</summary>
    [Fact]
    public async Task DangerousStepsAreStillAsked()
    {
        using var b = New(r => r.Danger ? ConfirmAnswer.Denied : ConfirmAnswer.Approved, Risk.Normal);
        int ran = 0;
        foreach (var (name, risk) in new[] { ("shutdown", Risk.MustConfirm), ("pay", Risk.UserOnly) })
            b.Core.Tools.Add(new(name, "", default, risk, "test", (_, _, _) => { ran++; return Task.FromResult(ToolResult.Success()); }));
        for (int i = 0; i < 3; i++) Assert.True((await b.Call("look", new { })).Ok);
        Assert.Single(b.Prompt.Asked);
        Assert.Equal(ResultCode.Denied, (await b.Call("shutdown", new { })).Code);
        Assert.Equal(2, b.Prompt.Asked.Count);
        Assert.True(b.Prompt.Asked.Last().Danger);
        Assert.Equal(ResultCode.UserOnly, (await b.Call("pay", new { })).Code);
        Assert.Equal(0, ran);
    }

    /// <summary>拒绝后记住，不再问，也不看；重新启动后仍是关闭。打开开关后可以用。</summary>
    [Fact]
    public async Task RemembersNo()
    {
        using var b = New(_ => ConfirmAnswer.Denied);
        foreach (var _ in new int[3])
        {
            var r = await b.Call("look", new { });
            Assert.Equal(ResultCode.ScreenOff, r.Code);
            Assert.Contains("设置—权限", JsonDocument.Parse(r.Json).RootElement.GetProperty("message").GetString());
        }
        Assert.Single(b.Prompt.Asked);
        Assert.Equal(0, _looked);
        Assert.Equal((ScreenAccess.Off, PermissionMode.AskEach), (b.Core.ScreenAccess, b.Core.Permission));
        Assert.Equal("off", new Settings(b.Core.Db).Get(SettingKeys.Screen, ""));
        b.Core.SetScreenAccess(true);
        Assert.True((await b.Call("look", new { })).Ok);
        Assert.Single(b.Prompt.Asked);
    }

    /// <summary>没有回答、停止或没有界面可以问：这一次不看，但不当作拒绝，下次再问。</summary>
    [Fact]
    public async Task NoAnswerIsNotRemembered()
    {
        using var b = New(_ => ConfirmAnswer.TimedOut);
        Assert.Equal(ResultCode.Timeout, (await b.Call("look", new { })).Code);
        Assert.Equal(ScreenAccess.NotAsked, b.Core.ScreenAccess);
        b.Prompt.Reply = (_, _) => Task.FromResult(new ConfirmResult(ConfirmAnswer.Denied, ConfirmBy.None));
        Assert.Equal(ResultCode.Denied, (await b.Call("look", new { })).Code);
        Assert.Equal(ScreenAccess.NotAsked, b.Core.ScreenAccess);
        Assert.Equal(0, _looked);
        // 话没有说完时不弹出询问
        int asked = b.Prompt.Asked.Count;
        Assert.Equal(ResultCode.NotFinishedSpeaking, (await b.Call("look", new { }, b.Ctx() with { UtteranceDone = false })).Code);
        Assert.Equal(asked, b.Prompt.Asked.Count);
    }

    /// <summary>不用看屏幕的操作（打开软件、切换和排列窗口、只移动鼠标）不受影响，也不会引起询问。</summary>
    [Fact]
    public async Task OtherWorkDoesNotNeedIt()
    {
        using var b = New(risk: Risk.Normal, reads: false);
        b.Core.SetScreenAccess(false);
        b.Core.Permission = PermissionMode.Auto;
        Assert.True((await b.Call("look", new { })).Ok);
        Assert.Empty(b.Prompt.Asked);
        var tools = b.Core.Tools.All.ToDictionary(t => t.Name);
        bool Reads(string tool, object args) => tools[tool].ReadsScreen?.Invoke(JsonSerializer.SerializeToElement(args)) == true;
        foreach (var a in new[] { "activate", "minimize", "maximize", "restore", "left", "right" }) Assert.False(Reads("window", new { action = a }), a);
        Assert.False(Reads("window", new { action = "close" }));
        Assert.False(Reads("act", new { observation = 0, actions = new[] { new { type = "move", to = "left" } } }));
        Assert.False(Reads("ask_user", new { question = "?" }));
        Assert.False(Reads("finish", new { success = true, summary = "x", checks = new[] { new { kind = "window_exists", value = "x" } } }));
        Assert.True(Reads("observe", new { }));
        Assert.True(Reads("note", new { text = "x" }));
        Assert.True(Reads("point_at", new { observation = 1, text = "x" }));
        Assert.True(Reads("window", new { action = "list" }));
        Assert.True(Reads("act", new { observation = 0, actions = new object[] { new { type = "move", to = "left" }, new { type = "type", text = "x" } } }));
        Assert.True(Reads("act", new { observation = 5, actions = new[] { new { type = "move", node = 3 } } }));
        Assert.True(Reads("finish", new { success = true, summary = "x", checks = new[] { new { kind = "text_present", value = "x" } } }));
    }

    /// <summary>关闭后，不经过闸门直接读取也读不到：没有控件、没有网址、没有图片，原来看过的内容也不再给出。</summary>
    [Fact]
    public async Task NothingIsReadWhenOff()
    {
        using var b = New();
        foreach (var how in new Action[] { () => { }, () => b.Core.SetScreenAccess(false) })
        {
            how();
            var o = b.Core.Observer;
            var w = new WindowRef(1, 1, 1, "chrome", "示例", "Example", new(0, 0, 200, 100), false);
            var (nodes, _, failed) = await o.ReadNodesAsync(w, default);
            Assert.True(nodes.Count == 0 && failed);
            Assert.Null(await o.UrlAsync(w, default));
            Assert.Null(o.Get(1));
            await Assert.ThrowsAsync<InvalidOperationException>(() => o.GrabMaskedAsync(new(0, 0, 50, 50), default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => o.GrabWindowAsync(w, new(0, 0, 50, 50), default));
        }
        foreach (var (tool, args) in new (string, object)[] { ("observe", new { screenshot = true }), ("window", new { action = "list" }), ("point_at", new { observation = 1, node = 1, text = "x" }) })
            Assert.Equal(ResultCode.ScreenOff, (await b.Call(tool, args)).Code);
        b.Core.Permission = PermissionMode.Auto;
        Assert.Equal(ResultCode.ScreenOff, (await b.Call("act", new { observation = 0, actions = new[] { new { type = "type", text = "x" } } }, b.Ctx(ActionOrigin.Direct))).Code);
        Assert.Equal(ResultCode.ScreenOff, (await b.Call("note", new { text = "x" }, b.Ctx(ActionOrigin.Direct))).Code);
        Assert.Empty(b.Prompt.Asked);
    }

    /// <summary>
    /// 关闭时，因为允许而改成的“自动执行”改回“每步确认”；用户自己选过的不动。“只看不动”一直不变。
    /// </summary>
    [Fact]
    public void KeepsWhatTheUserChose()
    {
        using var b = New();
        var c = b.Core;
        c.SetScreenAccess(true);
        Assert.Equal(PermissionMode.Auto, c.Permission);
        c.SetScreenAccess(false);
        Assert.Equal(PermissionMode.AskEach, c.Permission);
        c.SetScreenAccess(true);
        c.Permission = PermissionMode.Auto; // 用户自己点了“自动执行”
        c.SetScreenAccess(false);
        Assert.Equal(PermissionMode.Auto, c.Permission);
        c.SetScreenAccess(true);
        c.Permission = PermissionMode.AskEach; // 允许之后，用户又选了每步确认
        Assert.Equal((ScreenAccess.Allowed, PermissionMode.AskEach), (c.ScreenAccess, c.Permission));
        c.Permission = PermissionMode.ViewOnly;
        c.SetScreenAccess(false);
        c.SetScreenAccess(true);
        Assert.Equal(PermissionMode.ViewOnly, c.Permission);
    }

    /// <summary>正在操作时关闭，马上停下。</summary>
    [Fact]
    public void TurningItOffStopsTheCurrentWork()
    {
        using var b = New();
        b.Core.SetScreenAccess(true);
        using (b.Core.Stop.BeginOperation())
        {
            Assert.False(b.Core.Stop.ScreenToken.IsCancellationRequested);
            b.Core.SetScreenAccess(false);
            Assert.True(b.Core.Stop.ScreenToken.IsCancellationRequested);
        }
        Assert.True(b.Core.Stop.IsBlocked(b.Task));
    }
}
