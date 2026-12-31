using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Interop;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Tools;

namespace OmniPilot.Core.Tests;

/// <summary>三.2：移动（悬停）鼠标。用假的鼠标走完闸门、停止、记录的全部过程，不动真实的鼠标。</summary>
public class MouseMoveTests
{
    private static ActionItem Item(object a) => ActRequest.Parse(JsonSerializer.SerializeToElement(new { observation = 0, actions = new[] { a } }), 0).Actions[0];

    [Theory]
    [InlineData("left", 40, 500)] [InlineData("right", 1880, 500)] [InlineData("top", 700, 40)] [InlineData("bottom", 700, 992)] [InlineData("center", 960, 516)]
    [InlineData("top_left", 40, 40)] [InlineData("top_right", 1880, 40)] [InlineData("bottom_left", 40, 992)] [InlineData("bottom_right", 1880, 992)]
    public void GoesToThePlace(string to, int x, int y) => Assert.Equal(new PixelPoint(x, y), ActTool.Goal(Item(new { type = "move", to }), new(700, 500), Screens.One));

    /// <summary>按现在这块屏幕算；相对移动按缩放放大，可以走到旁边的屏幕，不会走出去。</summary>
    [Fact]
    public void UsesTheScreenTheMouseIsOn()
    {
        var d = Screens.Three;
        Assert.Equal(new PixelPoint(-1880, 700), ActTool.Goal(Item(new { type = "move", to = "left" }), new(-500, 700), d));
        Assert.Equal(new PixelPoint(2640, 100), ActTool.Goal(Item(new { type = "move", to = "left" }), new(4000, 100), d)); // 200%
        Assert.Equal(new PixelPoint(1000, 625), ActTool.Goal(Item(new { type = "move", dy = 100 }), new(1000, 500), d)); // 125%
        Assert.Equal(new PixelPoint(2675, 500), ActTool.Goal(Item(new { type = "move", dx = 100 }), new(2550, 500), d));
        foreach (var (dx, dy) in new[] { (-9000, 0), (9000, 0), (0, -9000), (0, 9000) }) Assert.True(d.OnScreen(ActTool.Goal(Item(new { type = "move", dx, dy }), new(1000, 500), d)));
    }

    private static Task<ToolResult> Move(Bench b, params object[] actions) => b.Call("act", new { observation = 0, actions }, b.Ctx(ActionOrigin.Direct));

    /// <summary>没有问屏幕权限，也没有确认；鼠标平滑移到位置，没有按下任何键；记为已检查。</summary>
    [Fact, Trait("Kind", "Desktop")]
    public async Task MovesWithoutClickingOrAsking()
    {
        Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");
        var dev = new FakeDevice { Position = new(1500, 500) };
        using var b = new Bench(screen: false, device: dev);
        b.NewTask("direct");
        var r = await Move(b, new { type = "move", to = "left" });
        Assert.True(r.Ok, r.Json);
        Assert.InRange(dev.Position.X, 39, 41);
        Assert.InRange(dev.Position.Y, 499, 501);
        Assert.InRange(dev.Batches.Count, 5, 12);
        Assert.All(dev.All, i => Assert.Equal(Native.MOUSEEVENTF_MOVE, i.u.mi.dwFlags & 0x7FFF & ~Native.MOUSEEVENTF_VIRTUALDESK)); // 没有点击
        Assert.Empty(b.Prompt.Asked);
        Assert.Equal(ScreenAccess.NotAsked, b.Core.ScreenAccess);
        Assert.Equal(("act.move", StepState.Verified, "direct"), b.Core.History.Steps(b.Task).Select(s => (s.Tool, s.State, s.Confirm)).Single());
        Assert.Equal(TaskState.Completed, b.Core.History.EndTask(b.Task, TaskState.Completed, ""));

        b.NewTask();
        Assert.True((await Move(b, new { type = "move", dy = 100 }, new { type = "move", dx = 50 })).Ok);
        Assert.InRange(dev.Position.Y, 599, 601);
        Assert.InRange(dev.Position.X, 89, 91);
    }

    /// <summary>软件正在移动时用户动了鼠标：停在用户放的位置，不抢回来，记为停止。</summary>
    [Fact, Trait("Kind", "Desktop")]
    public async Task StopsWhenTheUserMovesTheMouse()
    {
        Assert.True(WindowService.DesktopAvailable(), "需要已解锁的桌面，本测试没有执行");
        var dev = new FakeDevice { Position = new(1800, 500) };
        using var b = new Bench(screen: false, device: dev);
        var run = Move(b, new { type = "move", to = "left" }, new { type = "move", to = "right" });
        Wait.Until(() => dev.Batches.Count >= 2, "没有开始移动");
        dev.Position = new(900, 900);
        var r = await run;
        Assert.Equal(ResultCode.Stopped, r.Code);
        Assert.Equal(StopReason.UserMouse, b.Core.StopControl.LastReason);
        Assert.Equal(new PixelPoint(900, 900), dev.Position);
        Assert.Equal(StepState.Failed, Assert.Single(b.Core.History.Steps(b.Task)).State);
        // 已经停止的任务不能接着移动
        Assert.Equal(ResultCode.Stopped, (await Move(b, new { type = "move", to = "left" })).Code);
        Assert.Equal(new PixelPoint(900, 900), dev.Position);
    }

    [Fact]
    public async Task ViewOnlyDoesNotMove()
    {
        var dev = new FakeDevice { Position = new(500, 500) };
        using var b = new Bench(screen: false, device: dev);
        b.Core.Permission = PermissionMode.ViewOnly;
        Assert.Equal(ResultCode.ViewOnly, (await Move(b, new { type = "move", to = "left" })).Code);
        Assert.Empty(dev.Batches);
    }

    [Theory]
    [InlineData("""{"type":"move"}""")] [InlineData("""{"type":"move","to":"somewhere"}""")] [InlineData("""{"type":"move","x":5}""")]
    public void BadMovesAreRefused(string json) =>
        Assert.Throws<ArgumentException>(() => ActRequest.Parse(JsonDocument.Parse($$"""{"observation":0,"actions":[{{json}}]}""").RootElement, 0));

    [Fact]
    public void HoveringIsNeverRisky()
    {
        var w = new WindowRef(1, 2, 3, "example", "示例", "Window", new(0, 0, 800, 600), false);
        var delete = new UiNode(1, "Button", "删除", null, new(0, 0, 10, 10), true, false, false, "", "", "", "", "k");
        Assert.Equal(RiskVerdict.Normal, RiskRules.Assess(new(new(ActionKind.Move) { Node = 1 }, w, ActionOrigin.Model) { Target = delete }));
    }
}
